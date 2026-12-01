using System;
using System.Collections.Generic;
using FolderDB.Encoding;
using FolderDB.FileStorage;
using FolderDB.Indexing.State;

namespace FolderDB.Indexing.Reconciliation;

internal class IndexDecisionMaker<TKey, TRecord, TProjection>
    where TRecord : IRecord<TKey>
{
    private readonly IEqualityComparer<TKey> _keyEqualityComparer;

    public IndexDecisionMaker(IEqualityComparer<TKey> keyEqualityComparer)
    {
        ArgumentNullException.ThrowIfNull(keyEqualityComparer);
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

        var fileId = readResult.Value.Record.Id;
        if (!_keyEqualityComparer.Equals(fileId, indexedState.Record.Id))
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
