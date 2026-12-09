using System;
using FolderDB.FileStorage;
using FolderDB.Indexing.Scopes;
using FolderDB.Indexing.State;

namespace FolderDB.Indexing.Reconciliation;

internal class IndexDecisionExecutor<TKey, TRecord, TProjection>
    where TRecord : class
    where TKey : notnull
{
    public IndexDecisionExecutionResult Execute(
        IndexMutation mutation,
        string fileName,
        FileFingerprint? fingerprint,
        FileError? error,
        RecordReadResult<TRecord>? content,
        RecordScope<TKey, TRecord, TProjection>? scope)
    {
        IndexOperationResult result;
        switch (mutation)
        {
            case IndexMutation.None:
                return IndexDecisionExecutionResult.Applied;

            case IndexMutation.Delete:
                result = scope!.DeleteFile(fileName);
                return result != IndexOperationResult.Applied
                    ? throw new InvalidOperationException("Delete operation did not apply successfully.")
                    : IndexDecisionExecutionResult.Applied;

            case IndexMutation.UpsertRecord:
                result = scope!.Upsert(
                    fileName,
                    fingerprint!.Value,
                    content!.Value.SourceSchemaVersion,
                    content.Value.Record);
                return result switch
                {
                    IndexOperationResult.Applied => IndexDecisionExecutionResult.Applied,
                    IndexOperationResult.NoChanges =>
                        throw new InvalidOperationException("Upsert operation did not apply successfully."),
                    IndexOperationResult.BlockedByAnotherKey => IndexDecisionExecutionResult.KeyLockMismatch,
                    _ => throw new ArgumentOutOfRangeException(nameof(result), result, null)
                };

            case IndexMutation.UpdateError:
                result = scope!.UpdateError(fileName, fingerprint, error!.ToErrorInfo());
                return result != IndexOperationResult.Applied
                    ? throw new InvalidOperationException("Error update operation did not apply successfully.")
                    : IndexDecisionExecutionResult.Applied;

            default:
                throw new ArgumentOutOfRangeException(nameof(mutation), mutation, null);
        }
    }
}
