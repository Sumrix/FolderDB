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
        FileFingerprintResult fingerprintResult,
        IReadOnlyFileIndexState<TKey, TProjection>? indexedState)
    {
        if (!fingerprintResult.IsSuccess)
        {
            return indexedState is null ||
                   indexedState.ErrorInfo == fingerprintResult.Error.ToErrorInfo()
                ? FileReconciliationDecision.Skip
                : FileReconciliationDecision.UpdateError;
        }

        var fileFingerprint = fingerprintResult.Fingerprint.Value;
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
            ? FileReconciliationDecision.Skip
            : FileReconciliationDecision.ReadFile;
    }

    public FileReconciliationDecision MakePostReadDecision(
        FileReadResult<RecordReadResult<TRecord>> readResult,
        IReadOnlyFileIndexState<TKey, TProjection>? indexedState)
    {
        // ReadFile returns no fingerprint only together with its error.
        if (readResult.Fingerprint is not { } fileFingerprint)
        {
            return indexedState is null ||
                   indexedState.ErrorInfo == readResult.Error!.ToErrorInfo()
                ? FileReconciliationDecision.Skip
                : FileReconciliationDecision.UpdateError;
        }

        if (!fileFingerprint.Exists)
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
                return FileReconciliationDecision.UpdateError;
            }

            var fileError = readResult.Error.ToErrorInfo();
            return indexedState.Fingerprint == fileFingerprint &&
                   indexedState.ErrorInfo == fileError
                ? FileReconciliationDecision.Skip
                : FileReconciliationDecision.UpdateError;
        }

        var fileKey = _getKey(readResult.Value.Record);
        if (!_keyEqualityComparer.Equals(fileKey, indexedState.Record.Key))
        {
            return FileReconciliationDecision.DeleteThenUpsertRecord;
        }

        return indexedState.ErrorInfo is not null ||
               indexedState.Fingerprint != fileFingerprint ||
               indexedState.SchemaVersion != readResult.Value.SourceSchemaVersion
            ? FileReconciliationDecision.UpsertRecord
            : FileReconciliationDecision.Skip;
    }
}
