using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.FileStorage;
using FolderDB.Indexing.Persistence;
using FolderDB.Indexing.State;
using FolderDB.Infrastructure.Collections;
using FolderDB.Infrastructure.Concurrency;
using FolderDB.Infrastructure.Logging;
using FolderDB.Runtime;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Nito.AsyncEx;

namespace FolderDB.Indexing;

// Every index mutation goes through this class, under the exclusive lock of the key it changes, so the
// methods need no defensive copies or re-reads of their own state.
internal class RecordScopedIndexEngine<TKey, TRecord, TProjection> : IAsyncDisposable
    where TRecord : class
    where TKey : notnull
{
    private readonly CollectionContext<TKey, TRecord, TProjection> _context;
    private readonly ILogger<RecordScopedIndexEngine<TKey, TRecord, TProjection>> _logger;
    private readonly AutoSaver _autoSaver;
    private readonly CollectionIndexState<TKey, TProjection> _indexState;

    public IReadOnlyDictionary<TKey, IReadOnlyRecordIndexState<TKey, TProjection>> Records { get; }
    public IReadOnlyDictionary<string, IReadOnlyFileIndexState<TKey, TProjection>> Files { get; }
    public AsyncReaderWriterLock Barrier { get; } = new();
    public StripedAsyncLock<TKey> KeyLocks { get; }
    public bool IsLoaded { get; }

    private RecordScopedIndexEngine(
        string indexPath,
        CollectionIndexState<TKey, TProjection>? state,
        JsonCollectionIndexPersistence<TKey, TProjection> persistence,
        CollectionContext<TKey, TRecord, TProjection> context,
        TimeSpan savingInterval,
        ILogger<RecordScopedIndexEngine<TKey, TRecord, TProjection>> logger,
        ILoggerFactory loggerFactory)
    {
        _indexState = state ?? new CollectionIndexState<TKey, TProjection>(context.KeyEqualityComparer);
        _context = context;
        _logger = logger;
        IsLoaded = state is not null;

        KeyLocks = new StripedAsyncLock<TKey>(128, context.KeyEqualityComparer);
        Records = new CovariantReadOnlyDictionary<TKey, RecordIndexState<TKey, TProjection>, IReadOnlyRecordIndexState<TKey, TProjection>>(_indexState.Records);
        Files = new ProjectedReadOnlyDictionary<string, FileIndexEntry<TKey, TProjection>, IReadOnlyFileIndexState<TKey, TProjection>>(
            _indexState.Files, static entry => entry.State);
        
        _autoSaver = new AutoSaver(
            indexPath,
            savingInterval,
            cancellationToken =>
            {
                using (Barrier.WriterLock(cancellationToken))
                {
                    return persistence.SerializeToBytes(_indexState);
                }
            },
            loggerFactory.CreateLogger<AutoSaver>());
    }

    public static async Task<RecordScopedIndexEngine<TKey, TRecord, TProjection>> LoadAsync(
        string indexFilePath,
        CollectionContext<TKey, TRecord, TProjection> context,
        JsonCollectionIndexPersistence<TKey, TProjection> persistence,
        TimeSpan? savingInterval = null,
        ILoggerFactory? loggerFactory = null,
        CancellationToken cancellationToken = default)
    {
        loggerFactory ??= NullLoggerFactory.Instance;
        var engineLogger = loggerFactory.CreateLogger<RecordScopedIndexEngine<TKey, TRecord, TProjection>>();

        using var _ = engineLogger.BeginMethodScope();

        savingInterval ??= TimeSpan.FromSeconds(10);

        var loadedState = await persistence.LoadIfExistsAsync(indexFilePath, cancellationToken);

        var engine = new RecordScopedIndexEngine<TKey, TRecord, TProjection>(
            indexFilePath,
            loadedState,
            persistence,
            context,
            savingInterval.Value,
            engineLogger,
            loggerFactory);

        if (!engine.IsLoaded)
        {
            // An index without records must be saved too, otherwise the next start has no index again.
            engine._autoSaver.MarkDirty();
        }

        return engine;
    }

    public void StartAutoSave()
    {
        _autoSaver.Start();
    }

    public Task FlushAsync(CancellationToken cancellationToken = default)
    {
        return _autoSaver.FlushAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _autoSaver.DisposeAsync();
    }
    
    public IndexOperationResult Upsert(
        TKey key,
        string fileName,
        FileFingerprint fingerprint,
        int? schemaVersion,
        TRecord record)
    {
        return Upsert(key, fileName, fingerprint, schemaVersion, record, null);
    }

    public IndexOperationResult Upsert(TKey key, string fileName, FileFingerprint fingerprint, FileErrorInfo errorInfo)
    {
        return Upsert(key, fileName, fingerprint, null, null, errorInfo);
    }

    private IndexOperationResult Upsert(
        TKey key,
        string fileName,
        FileFingerprint fingerprint,
        int? schemaVersion,
        TRecord? record,
        FileErrorInfo? errorInfo)
    {
        using var _ = _logger.BeginMethodScope();

        var recordState = GetOrCreateRecord(key, out var recordIsNew);
        if (!recordIsNew && recordState.Files.TryGetValue(fileName, out var ownedFile))
        {
            return UpdateExistingFile(key, fileName, fingerprint, schemaVersion, record, errorInfo, ownedFile);
        }

        var newFile = new FileIndexEntry<TKey, TProjection>
        {
            State = CreateFileState(recordState, fileName, fingerprint, schemaVersion, record, errorInfo)
        };
        var file = _indexState.Files.GetOrAdd(fileName, newFile);
        var fileState = file.State;
        if (ReferenceEquals(fileState.Record, recordState))
        {
            recordState.Files[fileName] = file;
            recordState.RecalculateCurrent();
            if (recordIsNew)
            {
                _indexState.Records[recordState.Key] = recordState;
            }

            _logger.LogDebug("Added: file=\"{File}\" key={Key} status={Status} indexedRecords={IndexedRecords}",
                fileName, key, fileState.Status, _indexState.Records.Count);
            _autoSaver.MarkDirty();

            return IndexOperationResult.Applied;
        }

        if (_context.KeyEqualityComparer.Equals(fileState.Record.Key, key))
        {
            throw new InvalidOperationException(
                $"Index invariant violation, same key has different record states: key={key} file=\"{fileName}\"");
        }

        _logger.LogTrace("Upsert failed, file already exists with different key: key={Key} file=\"{File}\" existingKey={ExistingKey}",
            key, fileName, fileState.Record.Key);
        return IndexOperationResult.BlockedByAnotherKey;
    }

    public bool TryReserveFileName(TKey key, string fileName)
    {
        using var _ = _logger.BeginMethodScope();

        var recordState = GetOrCreateRecord(key, out var recordIsNew);
        var file = new FileIndexEntry<TKey, TProjection>
        {
            State = new FileIndexState<TKey, TProjection>
            {
                Record = recordState,
                FileName = fileName,
                Status = FileIndexStatus.Reserved,
                ErrorInfo = null,
                Projection = default,
                Fingerprint = default,
                SchemaVersion = null
            }
        };

        if (!_indexState.Files.TryAdd(fileName, file))
        {
            return false;
        }

        recordState.Files[fileName] = file;
        recordState.RecalculateCurrent();
        if (recordIsNew)
        {
            _indexState.Records[recordState.Key] = recordState;
        }

        _logger.LogDebug("Reserved file name: key={Key} file=\"{File}\" indexedRecords={IndexedRecords}", key, fileName, _indexState.Records.Count);
        _autoSaver.MarkDirty();
        return true;
    }

    public bool CommitReservedFileName(TKey key, string fileName, FileFingerprint fingerprint, TRecord record)
    {
        using var _ = _logger.BeginMethodScope();

        if (_indexState.Files.TryGetValue(fileName, out var file) &&
            file.State is var fileState &&
            _context.KeyEqualityComparer.Equals(fileState.Record.Key, key) &&
            fileState.Status == FileIndexStatus.Reserved)
        {
            var projection = _context.CreateProjection(record);
            file.State = fileState with
            {
                Status = FileIndexStatus.Committed,
                ErrorInfo = null,
                Projection = projection,
                Fingerprint = fingerprint,
                // A successfully written reserved file has the codec's current physical schema version.
                SchemaVersion = _context.Schema.CurrentSchemaVersion
            };
            fileState.Record.RecalculateCurrent();
            _indexState.Records[key] = fileState.Record;

            _logger.LogDebug("Committed reserved file: key={Key} file=\"{File}\"", key, fileName);
            _autoSaver.MarkDirty();
            return true;
        }
        else
        {
            _logger.LogWarning("Commit failed, file is not reserved by key: key={Key} file=\"{File}\"", key, fileName);
            return false;
        }
    }

    public bool Delete(TKey key)
    {
        using var __ = _logger.BeginMethodScope();

        if (!_indexState.Records.Remove(key, out var record))
        {
            return false;
        }

        foreach (var fileName in record.Files.Keys)
        {
            _indexState.Files.Remove(fileName, out _);
        }

        _logger.LogDebug("Deleted: key={Key} indexedRecords={IndexedRecords}", key, _indexState.Records.Count);
        _autoSaver.MarkDirty();

        return true;

    }

    public IndexOperationResult DeleteFile(TKey key, string fileName)
    {
        using var __ = _logger.BeginMethodScope();

        if (!_indexState.Files.TryGetValue(fileName, out var file))
        {
            return IndexOperationResult.NoChanges;
        }

        var record = file.State.Record;
        if (!_context.KeyEqualityComparer.Equals(record.Key, key))
        {
            _logger.LogTrace(
                "Delete file blocked by another key: key={Key} file=\"{File}\" existingKey={ExistingKey}",
                key,
                fileName,
                record.Key);
            return IndexOperationResult.BlockedByAnotherKey;
        }

        if (!_indexState.Files.TryRemove(new(fileName, file)))
        {
            return IndexOperationResult.NoChanges;
        }

        record.Files.Remove(fileName);
        if (record.Files.Count > 0)
        {
            record.RecalculateCurrent();
        }
        else
        {
            _indexState.Records.Remove(record.Key, out _);
        }

        _logger.LogDebug("Deleted: key={Key} file=\"{File}\" indexedRecords={IndexedRecords}", key, fileName, _indexState.Records.Count);
        _autoSaver.MarkDirty();

        return IndexOperationResult.Applied;
    }

    public void Clear()
    {
        using var _ = _logger.BeginMethodScope();

        _indexState.Records.Clear();
        _indexState.Files.Clear();
        _logger.LogDebug("Index cleared");

        _autoSaver.MarkDirty();
    }

    private RecordIndexState<TKey, TProjection> GetOrCreateRecord(TKey key, out bool isNew)
    {
        if (_indexState.Records.TryGetValue(key, out var record))
        {
            isNew = false;
            return record;
        }

        isNew = true;
        return new RecordIndexState<TKey, TProjection> { Key = key };
    }

    private FileIndexState<TKey, TProjection> CreateFileState(
        RecordIndexState<TKey, TProjection> recordState,
        string fileName,
        FileFingerprint fingerprint,
        int? schemaVersion,
        TRecord? record,
        FileErrorInfo? errorInfo)
    {
        return record != null
            ? new FileIndexState<TKey, TProjection>
            {
                Record = recordState,
                FileName = fileName,
                Status = FileIndexStatus.Committed,
                Projection = _context.CreateProjection(record),
                Fingerprint = fingerprint,
                SchemaVersion = schemaVersion
            }
            : new FileIndexState<TKey, TProjection>
            {
                Record = recordState,
                FileName = fileName,
                Status = FileIndexStatus.Committed,
                ErrorInfo = errorInfo,
                Projection = default,
                Fingerprint = fingerprint,
                SchemaVersion = null
            };
    }

    private IndexOperationResult UpdateExistingFile(
        TKey key,
        string fileName,
        FileFingerprint fingerprint,
        int? schemaVersion,
        TRecord? record,
        FileErrorInfo? errorInfo,
        FileIndexEntry<TKey, TProjection> file)
    {
        var fileState = file.State;
        var projection = fileState.Projection;
        var newSchemaVersion = fileState.SchemaVersion;
        var updated = false;

        if (fileState.Fingerprint != fingerprint)
        {
            // Refresh projection only after successfully processing a changed file.
            // Error states keep the previous projection until a valid file version is read.
            if (record != null)
            {
                projection = _context.CreateProjection(record);
            }

            updated = true;
        }

        if (record != null && fileState.SchemaVersion != schemaVersion)
        {
            newSchemaVersion = schemaVersion;
            updated = true;
        }

        if (fileState.Status != FileIndexStatus.Committed)
        {
            updated = true;
        }

        if (fileState.ErrorInfo != errorInfo)
        {
            updated = true;
        }

        if (updated)
        {
            file.State = fileState with
            {
                Status = FileIndexStatus.Committed,
                ErrorInfo = errorInfo,
                Projection = projection,
                Fingerprint = fingerprint,
                SchemaVersion = newSchemaVersion
            };
            fileState.Record.RecalculateCurrent();
            _logger.LogDebug("Updated fingerprint: file=\"{File}\" key={Key} fingerprint=\"{Fingerprint}\" status={Status}",
                fileName, key, fingerprint, FileIndexStatus.Committed);
            _autoSaver.MarkDirty();

            return IndexOperationResult.Applied;
        }
        else
        {
            _logger.LogTrace("Upsert skipped, same file already exists: key={Key} file=\"{File}\"", key, fileName);
            return IndexOperationResult.NoChanges;
        }
    }
}
