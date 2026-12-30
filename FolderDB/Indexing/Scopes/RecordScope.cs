using System;
using System.Diagnostics.CodeAnalysis;
using FolderDB.FileStorage;
using FolderDB.Indexing.State;

namespace FolderDB.Indexing.Scopes;

internal class RecordScope<TKey, TRecord, TProjection>(
    RecordScopedIndexEngine<TKey, TRecord, TProjection> engine,
    IDisposable keyLock,
    TKey key) : IDisposable
    where TRecord : class
    where TKey : notnull
{
    public TKey Key { get; } = key;

    public bool TryGetState([MaybeNullWhen(false)] out IReadOnlyRecordIndexState<TKey, TProjection> entry)
    {
        return engine.TryGetRecord(Key, out entry);
    }

    public FileIndexState<TKey, TProjection>? GetFileState(
        string fileName,
        out IReadOnlyRecordIndexState<TKey, TProjection>? record)
    {
        return engine.GetFile(Key, fileName, out record);
    }

    public bool TryReserveFileName(string fileName)
    {
        return engine.TryReserveFileName(Key, fileName);
    }

    public bool CommitReservedFileName(string fileName, FileFingerprint fingerprint, TRecord record)
    {
        return engine.CommitReservedFileName(Key, fileName, fingerprint, record);
    }

    public IndexOperationResult Upsert(
        string fileName,
        FileFingerprint fingerprint,
        int? schemaVersion,
        TRecord record)
    {
        return engine.Upsert(Key, fileName, fingerprint, schemaVersion, record);
    }

    public IndexOperationResult UpdateError(string fileName, FileFingerprint? fingerprint, FileErrorInfo errorInfo)
    {
        return engine.UpdateError(Key, fileName, fingerprint, errorInfo);
    }

    public bool Delete()
    {
        return engine.Delete(Key);
    }

    public IndexOperationResult DeleteFile(string fileName)
    {
        return engine.DeleteFile(Key, fileName);
    }

    public void Dispose()
    {
        keyLock.Dispose();
    }
}
