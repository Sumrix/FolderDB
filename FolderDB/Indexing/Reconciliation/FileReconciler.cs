using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.FileStorage;
using FolderDB.Indexing.Scopes;
using FolderDB.Indexing.State;
using FolderDB.Infrastructure.Helpers;
using FolderDB.Infrastructure.Logging;
using FolderDB.Infrastructure.Primitives;
using FolderDB.Retry;
using FolderDB.Runtime;
using Microsoft.Extensions.Logging;

namespace FolderDB.Indexing.Reconciliation;

internal class FileReconciler<TKey, TRecord, TProjection>(
    CollectionContext<TKey, TRecord, TProjection> context,
    IFileStore fileStore,
    RecordStore<TKey, TRecord> recordStore,
    IndexedRecordWriter<TKey, TRecord, TProjection> writer,
    CollectionIndex<TKey, TRecord, TProjection> index,
    ILogger<FileReconciler<TKey, TRecord, TProjection>> logger)
    where TKey : notnull
    where TRecord : class
{
    private readonly IndexDecisionMaker<TKey, TRecord, TProjection> _indexDecisionMaker =
        new(context.GetKey, context.KeyEqualityComparer);

    private readonly FileUpdateDecisionMaker<TKey, TRecord, TProjection>? _fileUpdateDecisionMaker =
        context.Schema.CurrentSchemaVersion is { } currentSchemaVersion
            ? new(currentSchemaVersion)
            : null;

    private static readonly IndexDecisionExecutor<TKey, TRecord, TProjection> _indexDecisionExecutor = new();

    private readonly FileUpdateDecisionExecutor<TKey, TRecord, TProjection> _fileUpdateDecisionExecutor =
        new(writer);

    private static readonly RetryDecisionMaker _retryDecisionMaker = new();

    public async Task<RetryDecision> ReconcileAsync(string path, CancellationToken cancellationToken)
    {
        using var _ = logger.BeginMethodScope();
        var stopwatch = Stopwatch.StartNew();
        var fileName = Path.GetFileName(path);

        logger.LogDebug("Started: file=\"{File}\"", fileName);

        try
        {
            var outcome = await ReconcileCoreAsync(path, cancellationToken);

            LogOutcome(outcome, fileName, stopwatch.ElapsedMilliseconds);

            return outcome.Retry;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Reconciliation failed, skipped: file=\"{File}\" durationMs={DurationMs}",
                fileName,
                stopwatch.ElapsedMilliseconds);

            return RetryDecision.Complete;
        }
    }

    public async Task<RetryDecision> ContinueAfterReadAsync(
        string path,
        SharedIndexScope<TKey, TRecord, TProjection> sharedIndexScope,
        RecordScope<TKey, TRecord, TProjection> heldScope,
        FileReadResult<RecordReadResult<TRecord>> readResult,
        CancellationToken cancellationToken = default)
    {
        using var _ = logger.BeginMethodScope();
        var stopwatch = Stopwatch.StartNew();
        var fileName = Path.GetFileName(path);

        logger.LogDebug(
            "Started: file=\"{File}\" heldKey={HeldKey}",
            fileName,
            heldScope.Key);

        try
        {
            var outcome = await ContinueAfterReadCoreAsync(path, sharedIndexScope, heldScope, readResult, cancellationToken);

            LogOutcome(outcome, fileName, stopwatch.ElapsedMilliseconds);

            return outcome.Retry;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Reconciliation failed, skipped: file=\"{File}\" durationMs={DurationMs}",
                fileName,
                stopwatch.ElapsedMilliseconds);

            return RetryDecision.Complete;
        }
    }

    private async Task<ReconciliationOutcome> ReconcileCoreAsync(string path, CancellationToken cancellationToken)
    {
        using var sharedIndexScope = await index.EnterSharedScopeAsync(cancellationToken);

        var firstPass = await DecideAsync(path, sharedIndexScope, null, null, cancellationToken);
        if (firstPass.IsComplete)
        {
            return CreateOutcome(firstPass);
        }

        var fileName = Path.GetFileName(path);

        logger.LogTrace(
            "Acquiring locks: file=\"{File}\" indexedKey={IndexedKey} diskKey={DiskKey}",
            fileName,
            firstPass.IndexedKey.ToObject(),
            firstPass.DiskKey.ToObject());

        var lockWaitStart = Stopwatch.GetTimestamp();
        using var scopes = await sharedIndexScope.LockRecordsAsync(firstPass.IndexedKey, firstPass.DiskKey, cancellationToken);

        logger.LogTrace(
            "Locks acquired: file=\"{File}\" indexedKey={IndexedKey} diskKey={DiskKey} waitMs={WaitMs}",
            fileName,
            firstPass.IndexedKey.ToObject(),
            firstPass.DiskKey.ToObject(),
            Math.Round(Stopwatch.GetElapsedTime(lockWaitStart).TotalMilliseconds, 3));

        var secondPass = await DecideAsync(path, sharedIndexScope, scopes.First, firstPass.ReadCache, cancellationToken);
        return await ExecutePassAsync(
            path,
            secondPass,
            scopes.First,
            scopes.Second,
            executeFileUpdateDecision: true,
            cancellationToken);
    }

    private Task<ReconciliationOutcome> ContinueAfterReadCoreAsync(
        string path,
        SharedIndexScope<TKey, TRecord, TProjection> sharedIndexScope,
        RecordScope<TKey, TRecord, TProjection> heldScope,
        FileReadResult<RecordReadResult<TRecord>> readResult,
        CancellationToken cancellationToken = default)
    {
        var fileName = Path.GetFileName(path);
        var indexedState = sharedIndexScope.Files.GetValueOrDefault(fileName);

        LogObservedState(readResult.Fingerprint, indexedState, fileName);

        var indexDecision = _indexDecisionMaker.MakePostReadDecision(readResult, indexedState);
        var fileUpdateIntent = _fileUpdateDecisionMaker?.MakePostReadIntent(readResult);
        var pass = CreateReadPass(indexDecision, fileUpdateIntent, readResult, indexedState);

        return ExecutePassAsync(
            path,
            pass,
            heldScope,
            null,
            executeFileUpdateDecision: false,
            cancellationToken);
    }

    private async Task<ReconciliationOutcome> ExecutePassAsync(
        string path,
        DecisionPass pass,
        RecordScope<TKey, TRecord, TProjection>? firstScope,
        RecordScope<TKey, TRecord, TProjection>? secondScope,
        bool executeFileUpdateDecision,
        CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(path);

        if (pass.IsComplete)
        {
            return CreateOutcome(pass);
        }

        if (pass.IndexDecision.RequiresRead)
        {
            throw new InvalidOperationException("A read decision cannot reach execution.");
        }

        if (pass.FileUpdateIntent == FileUpdateIntent.ReadFile)
        {
            throw new InvalidOperationException("A file update read intent cannot reach execution.");
        }

        var indexedKeyScope = GetScope(firstScope, secondScope, pass.IndexedKey);
        var diskKeyScope = GetScope(firstScope, secondScope, pass.DiskKey);

        // Execute the indexed key part of the index reconciliation decision
        var indexedKeyPart = pass.IndexDecision.IndexedKeyPart;
        if (indexedKeyPart != IndexMutation.None && indexedKeyScope is null)
        {
            return CreateOutcome(pass, keyLockMismatch: true);
        }

        _indexDecisionExecutor.Execute(
            indexedKeyPart,
            fileName,
            pass.Fingerprint,
            pass.Error,
            pass.Content,
            indexedKeyScope);

        // Execute the disk key part of the index reconciliation decision and the FileUpdateIntent
        var diskKeyPart = pass.IndexDecision.DiskKeyPart;
        var diskKeyLockRequired =
            diskKeyPart != IndexMutation.None ||
            pass.FileUpdateIntent == FileUpdateIntent.UpdateIfCurrentFile;
        if (diskKeyLockRequired && diskKeyScope is null)
        {
            return CreateOutcome(pass, keyLockMismatch: true);
        }

        var diskKeyResult = _indexDecisionExecutor.Execute(
            diskKeyPart,
            fileName,
            pass.Fingerprint,
            pass.Error,
            pass.Content,
            diskKeyScope);
        if (diskKeyResult == IndexDecisionExecutionResult.KeyLockMismatch)
        {
            return CreateOutcome(pass, keyLockMismatch: true);
        }

        // Resolve FileUpdateIntent against the recalculated current file and update the file
        if (pass.FileUpdateIntent is null or FileUpdateIntent.DoNothing)
        {
            return CreateOutcome(pass);
        }

        var currentFile = diskKeyScope!.TryGetState(out var recordState) &&
                          PathHelper.OSDependedPathComparer.Equals(recordState.CurrentFile.FileName, fileName);
        var fileUpdateDecision = _fileUpdateDecisionMaker!.MakeDecision(pass.FileUpdateIntent.Value, currentFile);
        if (fileUpdateDecision == FileUpdateDecision.DoNothing)
        {
            return CreateOutcome(pass, fileUpdate: fileUpdateDecision);
        }

        if (!executeFileUpdateDecision)
        {
            return new(pass, RetryDecision.RetryWithMinBackoff, fileUpdateDecision);
        }

        // UpdateIfCurrentFile comes only from the post-read intent of a successful read.
        var content = pass.Content!.Value;
        var writeResult = await _fileUpdateDecisionExecutor.ExecuteAsync(
            fileUpdateDecision,
            content.Record,
            diskKeyScope,
            cancellationToken);

        if (writeResult.IsSuccess)
        {
            logger.LogDebug(
                "File updated: file=\"{File}\" newFile=\"{NewFile}\" sourceSchemaVersion={SourceSchemaVersion} targetSchemaVersion={TargetSchemaVersion}",
                fileName,
                writeResult.FileName,
                content.SourceSchemaVersion,
                content.TargetSchemaVersion);
        }
        else
        {
            logger.LogWarning(
                "File update failed: file=\"{File}\" newFile=\"{NewFile}\" errorReason={ErrorReason} errorPersistence={ErrorPersistence}",
                fileName,
                writeResult.FileName,
                writeResult.Error.Reason,
                writeResult.Error.Persistence);
        }

        return CreateOutcome(pass, fileUpdate: fileUpdateDecision, writeError: writeResult.Error);
    }

    private async Task<DecisionPass> DecideAsync(
        string path,
        SharedIndexScope<TKey, TRecord, TProjection> sharedIndexScope,
        RecordScope<TKey, TRecord, TProjection>? heldScope,
        FileReadResult<RecordReadResult<TRecord>>? readCache,
        CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(path);
        var fingerprintResult = fileStore.GetFileFingerprint(path);

        IReadOnlyRecordIndexState<TKey, TProjection>? indexedRecord = null;
        var indexedFile = heldScope is not null
            ? heldScope.GetFileState(fileName, out indexedRecord)
            : sharedIndexScope.Files.GetValueOrDefault(fileName);

        LogObservedState(fingerprintResult.Fingerprint, indexedFile, fileName);

        var indexDecision = _indexDecisionMaker.MakePreReadDecision(fingerprintResult, indexedFile);
        var fileUpdateIntent = _fileUpdateDecisionMaker?.MakePreReadIntent(fileName, fingerprintResult, indexedFile, indexedRecord);

        if (!indexDecision.RequiresRead && fileUpdateIntent != FileUpdateIntent.ReadFile)
        {
            return new(
                indexDecision,
                fileUpdateIntent,
                fingerprintResult.Fingerprint,
                fingerprintResult.Error,
                null,
                GetDiskKey(readCache?.Value),
                indexedFile);
        }

        var readResult = await ReadFile(path, readCache, fingerprintResult.Fingerprint, fileName, cancellationToken);

        indexDecision = _indexDecisionMaker.MakePostReadDecision(readResult, indexedFile);
        fileUpdateIntent = _fileUpdateDecisionMaker?.MakePostReadIntent(readResult);

        return CreateReadPass(indexDecision, fileUpdateIntent, readResult, indexedFile);
    }

    private DecisionPass CreateReadPass(
        FileReconciliationDecision indexDecision,
        FileUpdateIntent? fileUpdateIntent,
        FileReadResult<RecordReadResult<TRecord>> readResult,
        FileIndexState<TKey, TProjection>? indexedState)
    {
        RecordReadResult<TRecord>? content = readResult.IsSuccess ? readResult.Value : null;
        return new(
            indexDecision,
            fileUpdateIntent,
            readResult.Fingerprint,
            readResult.Error,
            content,
            GetDiskKey(content),
            indexedState);
    }

    private Option<TKey> GetDiskKey(RecordReadResult<TRecord>? content)
    {
        return content is { } value
            ? Option<TKey>.Some(context.GetKey(value.Record))
            : Option<TKey>.None;
    }

    private async Task<FileReadResult<RecordReadResult<TRecord>>> ReadFile(
        string path,
        FileReadResult<RecordReadResult<TRecord>>? readCache,
        FileFingerprint? fingerprint,
        string fileName,
        CancellationToken cancellationToken)
    {
        if (readCache is not null &&
            fingerprint is not null &&
            readCache.Value.Fingerprint == fingerprint)
        {
            return readCache.Value;
        }

        var readResult = await recordStore.ReadAsync(path, cancellationToken);

        LogReadResult(readResult, fileName);

        return readResult;
    }

    private void LogObservedState(
        FileFingerprint? fingerprint,
        FileIndexState<TKey, TProjection>? indexedState,
        string fileName)
    {
        logger.LogTrace(
            "Observed: file=\"{File}\" fingerprint=\"{Fingerprint}\" indexedKey={IndexedKey} indexedFingerprint=\"{IndexedFingerprint}\" indexedStatus={IndexedStatus} indexedSchemaVersion={IndexedSchemaVersion} indexedErrorReason={IndexedErrorReason}",
            fileName,
            fingerprint,
            indexedState is not null ? indexedState.RecordKey : null,
            indexedState?.Fingerprint,
            indexedState?.Status,
            indexedState?.SchemaVersion,
            indexedState?.ErrorInfo?.Reason);
    }

    private void LogReadResult(FileReadResult<RecordReadResult<TRecord>> readResult, string fileName)
    {
        logger.LogTrace(
            "File read: file=\"{File}\" fingerprint=\"{Fingerprint}\" diskKey={DiskKey} sourceSchemaVersion={SourceSchemaVersion} targetSchemaVersion={TargetSchemaVersion} errorReason={ErrorReason} errorPersistence={ErrorPersistence}",
            fileName,
            readResult.Fingerprint,
            readResult.IsSuccess ? context.GetKey(readResult.Value.Record) : null,
            readResult.IsSuccess ? readResult.Value.SourceSchemaVersion : null,
            readResult.IsSuccess ? readResult.Value.TargetSchemaVersion : null,
            readResult.Error?.Reason,
            readResult.Error?.Persistence);
    }

    private static ReconciliationOutcome CreateOutcome(
        DecisionPass pass,
        bool keyLockMismatch = false,
        FileUpdateDecision? fileUpdate = null,
        FileError? writeError = null)
    {
        return new(
            pass,
            _retryDecisionMaker.MakeDecision(writeError ?? pass.Error, keyLockMismatch),
            fileUpdate,
            keyLockMismatch);
    }

    private void LogOutcome(ReconciliationOutcome outcome, string fileName, long durationMs)
    {
        logger.LogDebug(
            "Finished: file=\"{File}\" indexedKey={IndexedKey} diskKey={DiskKey} fingerprint=\"{Fingerprint}\" indexReconciliation={Decision} fileUpdate={FileUpdate} retry={RetryDecision} keyLockMismatch={KeyLockMismatch} durationMs={DurationMs}",
            fileName,
            outcome.IndexedKey.ToObject(),
            outcome.DiskKey.ToObject(),
            outcome.Fingerprint,
            outcome.Decision,
            outcome.FileUpdate ?? FileUpdateDecision.DoNothing,
            outcome.Retry,
            outcome.KeyLockMismatch,
            durationMs);
    }

    private RecordScope<TKey, TRecord, TProjection>? GetScope(
        RecordScope<TKey, TRecord, TProjection>? firstScope,
        RecordScope<TKey, TRecord, TProjection>? secondScope,
        Option<TKey> key)
    {
        if (key.IsNone)
        {
            return null;
        }

        if (firstScope != null && context.KeyEqualityComparer.Equals(firstScope.Key, key.Value))
        {
            return firstScope;
        }

        return secondScope != null && context.KeyEqualityComparer.Equals(secondScope.Key, key.Value)
            ? secondScope
            : null;
    }

    // The result of DecideAsync: the decisions it made and the state of the file and the index they were made on.
    private record DecisionPass(
        FileReconciliationDecision IndexDecision,
        FileUpdateIntent? FileUpdateIntent,
        FileFingerprint? Fingerprint,
        FileError? Error,
        RecordReadResult<TRecord>? Content,
        Option<TKey> DiskKey,
        FileIndexState<TKey, TProjection>? IndexedState)
    {
        public FileReadResult<RecordReadResult<TRecord>>? ReadCache => Content is { } content
            ? new FileReadResult<RecordReadResult<TRecord>>(content, Fingerprint)
            : null;

        public Option<TKey> IndexedKey { get; } = IndexedState is not null
            ? Option<TKey>.Some(IndexedState.RecordKey)
            : Option<TKey>.None;

        public bool IsComplete =>
            IndexDecision == FileReconciliationDecision.Skip &&
            FileUpdateIntent is null or FolderDB.Indexing.Reconciliation.FileUpdateIntent.DoNothing;
    }

    private class ReconciliationOutcome(
        DecisionPass pass,
        RetryDecision retryDecision,
        FileUpdateDecision? fileUpdate = null,
        bool keyLockMismatch = false)
    {
        public RetryDecision Retry => retryDecision;
        public Option<TKey> IndexedKey => pass.IndexedKey;
        public Option<TKey> DiskKey => pass.DiskKey;
        public FileFingerprint? Fingerprint => pass.Fingerprint;
        public FileReconciliationDecision Decision => pass.IndexDecision;
        public FileUpdateDecision? FileUpdate => fileUpdate;
        public bool KeyLockMismatch => keyLockMismatch;
    }
}
