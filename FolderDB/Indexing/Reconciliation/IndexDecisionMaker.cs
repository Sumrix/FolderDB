using System;
using System.Collections.Generic;
using FolderDB.FileStorage;
using FolderDB.Indexing.State;

namespace FolderDB.Indexing.Reconciliation;

internal class IndexDecisionMaker<TKey, TRecord, TProjection>
{
    private readonly Func<TRecord, TKey> _getKey;
    private readonly IEqualityComparer<TKey> _keyEqualityComparer;

    public IndexDecisionMaker(Func<TRecord, TKey> getKey, IEqualityComparer<TKey> keyEqualityComparer)
    {
        ArgumentNullException.ThrowIfNull(getKey);
        ArgumentNullException.ThrowIfNull(keyEqualityComparer);
        _getKey = getKey;
        _keyEqualityComparer = keyEqualityComparer;
    }

    public FileReconciliationDecision MakePreReadDecision(
        FileFingerprint fileFingerprint,
        IReadOnlyFileIndexState<TKey, TProjection>? indexedState,
        bool validFormat)
    {
        if (!fileFingerprint.Exists)
        {
            return indexedState is null
                ? FileReconciliationDecision.Skip
                : FileReconciliationDecision.Delete;
        }

        if (indexedState is null)
        {
            return FileReconciliationDecision.ReadFile;
        }

        return indexedState.ErrorInfo is null &&
               indexedState.Fingerprint == fileFingerprint
            ? validFormat
                ? FileReconciliationDecision.Skip
                : FileReconciliationDecision.UpsertFormatError
            : FileReconciliationDecision.ReadFile;
    }

    public FileReconciliationDecision MakePostReadDecision(
        FileReadResult<RecordReadResult<TRecord>> readResult,
        IReadOnlyFileIndexState<TKey, TProjection>? indexedState)
    {
        if (!readResult.Fingerprint.Exists)
        {
            return indexedState is null
                ? FileReconciliationDecision.Skip
                : FileReconciliationDecision.Delete;
        }

        if (indexedState is null)
        {
            return readResult.Error is null
                ? FileReconciliationDecision.UpsertRecord
                : FileReconciliationDecision.Skip;
        }

        if (readResult.Error is not null)
        {
            if (indexedState.ErrorInfo is null)
            {
                return FileReconciliationDecision.UpsertReadError;
            }

            var fileError = readResult.Error.ToErrorInfo();
            return indexedState.Fingerprint == readResult.Fingerprint &&
                   indexedState.ErrorInfo == fileError
                ? FileReconciliationDecision.Skip
                : FileReconciliationDecision.UpsertReadError;
        }

        var fileKey = _getKey(readResult.Value.Record);
        if (!_keyEqualityComparer.Equals(fileKey, indexedState.Record.Key))
        {
            return FileReconciliationDecision.DeleteThenUpsertRecord;
        }

        return indexedState.ErrorInfo is not null ||
               indexedState.Fingerprint != readResult.Fingerprint ||
               indexedState.SchemaVersion != readResult.Value.SourceSchemaVersion
            ? FileReconciliationDecision.UpsertRecord
            : FileReconciliationDecision.Skip;
    }
}
