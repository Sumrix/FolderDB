using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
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

// Every index mutation goes through this class, under the exclusive lock of the key it changes.
//
// A file belongs to only one record, and its name stays taken in Links while the file is in the record. So:
// - Add: first to Links, then to Records. The key lock does not protect the file name from other keys,
//   so the name goes to whoever adds it to Links first.
// - Delete: first from Records, then from Links. Otherwise another key could take the name while the file
//   is still in the old record.
// - Update: in any order, because the file name and the key do not change. To move a file to another key,
//   delete it and add it again.
//
// README.md in this folder describes what each access level can see and why. For it to hold:
// - The state of a file is replaced only as a whole.
// - A record gets into the index only with its CurrentFile already selected.
internal class RecordScopedIndexEngine<TKey, TRecord, TProjection> : IAsyncDisposable
    where TRecord : class
    where TKey : notnull
{
    private readonly CollectionContext<TKey, TRecord, TProjection> _context;
    private readonly ILogger<RecordScopedIndexEngine<TKey, TRecord, TProjection>> _logger;
    private readonly AutoSaver _autoSaver;
    private readonly CollectionIndexState<TKey, TProjection> _indexState;

    public IReadOnlyDictionary<TKey, FileIndexState<TKey, TProjection>> CurrentFiles { get; }
    public IReadOnlyDictionary<string, FileIndexState<TKey, TProjection>> Files { get; }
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
        CurrentFiles = new ProjectedReadOnlyDictionary<TKey, RecordIndexState<TKey, TProjection>, FileIndexState<TKey, TProjection>>(
            _indexState.Records, static record => record.CurrentFile);
        Files = new ProjectedReadOnlyDictionary<string, RecordFileLink<TKey, TProjection>, FileIndexState<TKey, TProjection>>(
            _indexState.Links, static link => link.File);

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

    public bool TryGetRecord(
        TKey lockedKey,
        [MaybeNullWhen(false)] out IReadOnlyRecordIndexState<TKey, TProjection> record)
    {
        if (_indexState.Records.TryGetValue(lockedKey, out var recordState))
        {
            record = recordState;
            return true;
        }

        record = null;
        return false;
    }

    public FileIndexState<TKey, TProjection>? GetFile(
        TKey lockedKey,
        string fileName,
        out IReadOnlyRecordIndexState<TKey, TProjection>? record)
    {
        record = null;
        if (!_indexState.Links.TryGetValue(fileName, out var link))
        {
            return null;
        }

        var file = link.File;
        if (_context.KeyEqualityComparer.Equals(file.RecordKey, lockedKey))
        {
            record = link.Record;
        }

        return file;
    }

    public IndexOperationResult Upsert(
        TKey key,
        string fileName,
        FileFingerprint fingerprint,
        int? schemaVersion,
        TRecord record)
    {
        using var _ = _logger.BeginMethodScope();

        // GetOrAdd would not be more efficient: internally it also does a lookup first and then a separate add.
        if (_indexState.Links.TryGetValue(fileName, out var link))
        {
            if (_context.KeyEqualityComparer.Equals(link.File.RecordKey, key))
            {
                var file = CreateFileState();
                return UpdateExistingFile(link, file);
            }
            else
            {
                _logger.LogTrace("Upsert failed, file already exists with different key: key={Key} file=\"{File}\" existingKey={ExistingKey}",
                    key, fileName, link.File.RecordKey);
                return IndexOperationResult.BlockedByAnotherKey;
            }
        }
        else
        {
            var file = CreateFileState();
            link = new RecordFileLink<TKey, TProjection> { File = file };
            if (_indexState.Links.TryAdd(fileName, link))
            {
                AttachToRecord(link);

                _logger.LogDebug("Added: file=\"{File}\" key={Key} status={Status} indexedRecords={IndexedRecords}",
                    fileName, key, file.Status, _indexState.Records.Count);
                _autoSaver.MarkDirty();
                return IndexOperationResult.Applied;
            }
            else
            {
                // The lock of this key is held, so only another key could have taken the file name.
                _logger.LogTrace("Upsert failed, file name was just taken by another key: key={Key} file=\"{File}\"", key, fileName);
                return IndexOperationResult.BlockedByAnotherKey;
            }
        }

        FileIndexState<TKey, TProjection> CreateFileState()
            => new()
            {
                RecordKey = key,
                FileName = fileName,
                Status = FileIndexStatus.Committed,
                Projection = _context.CreateProjection(record),
                Fingerprint = fingerprint,
                SchemaVersion = schemaVersion
            };
    }

    /// <exception cref="InvalidOperationException">The key does not own an indexed state for the file.</exception>
    public IndexOperationResult UpdateError(TKey key, string fileName, FileFingerprint? fingerprint, FileErrorInfo errorInfo)
    {
        using var _ = _logger.BeginMethodScope();

        if (_indexState.Links.TryGetValue(fileName, out var link) &&
            _context.KeyEqualityComparer.Equals(link.File.RecordKey, key))
        {
            // The projection and the schema version are kept from the last successful read.
            return UpdateExistingFile(link, link.File with
            {
                Status = FileIndexStatus.Committed,
                ErrorInfo = errorInfo,
                Fingerprint = fingerprint ?? link.File.Fingerprint
            });
        }
        else
        {
            throw new InvalidOperationException(
                    $"Error update requires a file state owned by the key: key={key} file=\"{fileName}\"");
        }
    }

    public bool TryReserveFileName(TKey key, string fileName)
    {
        using var _ = _logger.BeginMethodScope();

        var link = new RecordFileLink<TKey, TProjection>
        {
            File = new FileIndexState<TKey, TProjection>
            {
                RecordKey = key,
                FileName = fileName,
                Status = FileIndexStatus.Reserved,
                ErrorInfo = null,
                Projection = default,
                Fingerprint = default,
                SchemaVersion = null
            }
        };

        if (_indexState.Links.TryAdd(fileName, link))
        {
            AttachToRecord(link);

            _logger.LogDebug("Reserved file name: key={Key} file=\"{File}\" indexedRecords={IndexedRecords}", key, fileName, _indexState.Records.Count);
            _autoSaver.MarkDirty();
            return true;
        }
        else
        {
            return false;
        }
    }

    public bool CommitReservedFileName(TKey key, string fileName, FileFingerprint fingerprint, TRecord record)
    {
        using var _ = _logger.BeginMethodScope();

        if (_indexState.Links.TryGetValue(fileName, out var link) &&
            _context.KeyEqualityComparer.Equals(link.File.RecordKey, key) &&
            link.File.Status == FileIndexStatus.Reserved)
        {
            var projection = _context.CreateProjection(record);
            link.File = link.File with
            {
                Status = FileIndexStatus.Committed,
                ErrorInfo = null,
                Projection = projection,
                Fingerprint = fingerprint,
                // A successfully written reserved file has the codec's current physical schema version.
                SchemaVersion = _context.Schema.CurrentSchemaVersion
            };
            link.Record.SetFile(link.File);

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
            _indexState.Links.Remove(fileName, out _);
        }

        _logger.LogDebug("Deleted: key={Key} indexedRecords={IndexedRecords}", key, _indexState.Records.Count);
        _autoSaver.MarkDirty();

        return true;

    }

    public IndexOperationResult DeleteFile(TKey key, string fileName)
    {
        using var __ = _logger.BeginMethodScope();

        if (!_indexState.Links.TryGetValue(fileName, out var link))
        {
            return IndexOperationResult.NoChanges;
        }

        var existingKey = link.File.RecordKey;
        if (!_context.KeyEqualityComparer.Equals(existingKey, key))
        {
            _logger.LogTrace(
                "Delete file blocked by another key: key={Key} file=\"{File}\" existingKey={ExistingKey}",
                key,
                fileName,
                existingKey);
            return IndexOperationResult.BlockedByAnotherKey;
        }

        var record = link.Record;
        record.RemoveFile(fileName);
        if (record.Files.Count == 0)
        {
            _indexState.Records.Remove(key, out _);
        }

        _indexState.Links.Remove(fileName, out _);

        _logger.LogDebug("Deleted: key={Key} file=\"{File}\" indexedRecords={IndexedRecords}", key, fileName, _indexState.Records.Count);
        _autoSaver.MarkDirty();

        return IndexOperationResult.Applied;
    }

    public void Clear()
    {
        using var _ = _logger.BeginMethodScope();

        _indexState.Records.Clear();
        _indexState.Links.Clear();
        _logger.LogDebug("Index cleared");

        _autoSaver.MarkDirty();
    }

    private void AttachToRecord(RecordFileLink<TKey, TProjection> link)
    {
        var file = link.File;

        // GetOrAdd would not be more efficient: internally it also does a lookup first and then a separate add.
        if (_indexState.Records.TryGetValue(file.RecordKey, out var record))
        {
            record.SetFile(file);
        }
        else
        {
            // A record gets into the index with its file, because its CurrentFile can be read without a key lock.
            record = new RecordIndexState<TKey, TProjection> { Key = file.RecordKey };
            record.SetFile(file);
            _indexState.Records[file.RecordKey] = record;
        }

        link.Record = record;
    }

    private IndexOperationResult UpdateExistingFile(
        RecordFileLink<TKey, TProjection> link,
        FileIndexState<TKey, TProjection> file)
    {
        var existingFile = link.File;
        if (existingFile.Status == file.Status &&
            existingFile.ErrorInfo == file.ErrorInfo &&
            existingFile.Fingerprint == file.Fingerprint &&
            existingFile.SchemaVersion == file.SchemaVersion)
        {
            _logger.LogTrace("Update skipped, file state is the same: key={Key} file=\"{File}\"", file.RecordKey, file.FileName);
            return IndexOperationResult.NoChanges;
        }

        link.File = file;
        link.Record.SetFile(file);

        _logger.LogDebug("Updated: file=\"{File}\" key={Key} fingerprint=\"{Fingerprint}\" status={Status}",
            file.FileName, file.RecordKey, file.Fingerprint, file.Status);
        _autoSaver.MarkDirty();

        return IndexOperationResult.Applied;
    }
}
