using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.FileStorage;
using FolderDB.Indexing;
using FolderDB.Indexing.Reconciliation;
using FolderDB.Infrastructure.Exceptions;
using FolderDB.Infrastructure.Logging;
using FolderDB.Retry;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FolderDB.Runtime;

internal class StoreOperationProcessor<TKey, TRecord, TProjection>(
    string collectionPath,
    CollectionContext<TKey, TRecord, TProjection> context,
    CollectionIndex<TKey, TRecord, TProjection> index,
    RecordStore<TKey, TRecord> store,
    IndexedRecordWriter<TKey, TRecord, TProjection> writer,
    FileReconciler<TKey, TRecord, TProjection> fileReconciler,
    Action<string, bool> requestFileReconcile,
    ILogger<StoreOperationProcessor<TKey, TRecord, TProjection>>? logger)
    where TRecord : class, IRecord<TKey>
    where TKey : notnull
{
    private readonly ILogger<StoreOperationProcessor<TKey, TRecord, TProjection>> _logger =
        logger ?? NullLogger<StoreOperationProcessor<TKey, TRecord, TProjection>>.Instance;

    /// <exception cref="ArgumentNullException"><paramref name="id"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileOperationException">
    /// The record file could not be read.
    ///
    /// -or-
    ///
    /// Its content could not be decoded.
    /// </exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public async Task<TRecord?> GetAsync(TKey id, CancellationToken cancellationToken = default)
    {
        var result = await TryGetAsync(id, cancellationToken);
        ThrowIfFailed(result);

        return result.Record;
    }

    /// <exception cref="ArgumentNullException">
    /// <paramref name="record"/> is <see langword="null"/>.
    ///
    /// -or-
    ///
    /// The <see cref="IRecord{TKey}.Id"/> of the provided <paramref name="record"/> is
    /// <see langword="null"/>.
    /// </exception>
    /// <exception cref="FileNameGenerationException">
    /// The configured <see cref="CollectionDefinition{TKey, TRecord, TProjection}.FileNames"/> threw.
    ///
    /// -or-
    ///
    /// The generator produced a candidate that is <see langword="null"/>, empty, or consists only of white-space characters,
    /// too long, or contains one or more of the invalid characters defined in <see cref="Path.GetInvalidFileNameChars"/>.
    ///
    /// -or-
    ///
    /// The generator ran out of candidates.
    ///
    /// -or-
    ///
    /// The generator repeated a candidate.
    /// </exception>
    /// <exception cref="FileOperationException">
    /// The record could not be encoded.
    ///
    /// -or-
    ///
    /// The record file could not be written.
    /// </exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public async Task UpsertAsync(TRecord record, CancellationToken cancellationToken = default)
    {
        var result = await TryUpsertAsync(record, cancellationToken);
        ThrowIfFailed(result);
    }

    /// <exception cref="ArgumentNullException"><paramref name="id"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileOperationException">The record file could not be deleted.</exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public async Task DeleteAsync(TKey id, CancellationToken cancellationToken = default)
    {
        var result = await TryDeleteAsync(id, cancellationToken);
        ThrowIfFailed(result);
    }

    /// <exception cref="ArgumentNullException"><paramref name="id"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public async Task<ReadResult<TRecord>> TryGetAsync(TKey id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(id);

        using var _ = _logger.BeginMethodScope();
        using var sharedIndexScope = await index.EnterSharedScopeAsync(cancellationToken);
        using var recordScope = await sharedIndexScope.LockRecordAsync(id, cancellationToken);

        if (!recordScope.TryGetState(out var recordState))
        {
            _logger.LogTrace("Get miss in index: id={Id}", id);
            return new ReadResult<TRecord>(null);
        }

        var fileName = recordState.CurrentFileName;
        var filePath = Path.Combine(collectionPath, fileName);
        var readResult = await store.ReadAsync(filePath, cancellationToken);

        var retryDecision = await fileReconciler.ContinueAfterReadAsync(
            filePath,
            sharedIndexScope,
            recordScope,
            readResult,
            cancellationToken);
        if (retryDecision != RetryDecision.Complete)
        {
            requestFileReconcile(filePath, retryDecision == RetryDecision.RetryWithMinBackoff);
        }

        if (readResult.Error != null)
        {
            return new ReadResult<TRecord>(null, readResult.Error, fileName);
        }

        if (!readResult.Fingerprint.Exists)
        {
            return new ReadResult<TRecord>(null, null, fileName);
        }

        var record = readResult.Value.Record;
        if (!context.KeyEqualityComparer.Equals(record.Id, id))
        {
            _logger.LogDebug(
                "Get found file assigned to another id: expectedId={ExpectedId} actualId={ActualId} file=\"{File}\" retryDecision={RetryDecision}",
                id,
                record.Id,
                fileName,
                retryDecision);
            return new ReadResult<TRecord>(null, null, fileName);
        }

        _logger.LogTrace("Get hit: id={Id} file=\"{File}\"", id, fileName);
        return new ReadResult<TRecord>(record, null, fileName);
    }

    /// <exception cref="ArgumentNullException">
    /// <paramref name="record"/> is <see langword="null"/>.
    ///
    /// -or-
    ///
    /// The <see cref="IRecord{TKey}.Id"/> of the provided <paramref name="record"/> is
    /// <see langword="null"/>.
    /// </exception>
    /// <exception cref="FileNameGenerationException">
    /// The configured <see cref="CollectionDefinition{TKey, TRecord, TProjection}.FileNames"/> threw.
    ///
    /// -or-
    ///
    /// The generator produced a candidate that is <see langword="null"/>, empty, or consists only of white-space characters,
    /// too long, or contains one or more of the invalid characters defined in <see cref="Path.GetInvalidFileNameChars"/>.
    ///
    /// -or-
    ///
    /// The generator ran out of candidates.
    ///
    /// -or-
    ///
    /// The generator repeated a candidate.
    /// </exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public async Task<OperationResult> TryUpsertAsync(TRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(record.Id);

        using var _ = _logger.BeginMethodScope();
        using var sharedIndexScope = await index.EnterSharedScopeAsync(cancellationToken);
        using var recordScope = await sharedIndexScope.LockRecordAsync(record.Id, cancellationToken);

        return await writer.UpsertAsync(recordScope, record, cancellationToken);
    }

    /// <exception cref="ArgumentNullException"><paramref name="id"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public async Task<OperationResult> TryDeleteAsync(TKey id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(id);

        using var _ = _logger.BeginMethodScope();
        using var sharedIndexScope = await index.EnterSharedScopeAsync(cancellationToken);
        using var recordScope = await sharedIndexScope.LockRecordAsync(id, cancellationToken);

        return await writer.DeleteAsync(recordScope, cancellationToken);
    }

    /// <exception cref="FileOperationException">The operation failed with a file error.</exception>
    private static void ThrowIfFailed(OperationResult result)
    {
        if (!result.IsSuccess)
        {
            throw new FileOperationException(
                $"File operation failed: reason={result.Error.Reason} persistence={result.Error.Persistence} file=\"{result.FileName}\"",
                result.Error.Reason,
                result.Error.Persistence,
                result.Error.Exception);
        }
    }
}
