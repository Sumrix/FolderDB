using System;
using System.IO;
using FolderDB.Codecs;
using FolderDB.FileStorage;
using FolderDB.Indexing.Scopes;
using FolderDB.Indexing.State;
using FolderDB.Infrastructure.Exceptions;

namespace FolderDB.Indexing.Reconciliation;

internal class IndexDecisionExecutor<TKey, TRecord, TProjection>(RecordStore<TKey, TRecord> recordStore)
    where TKey : notnull
{
    public IndexDecisionExecutionResult Execute(
        IndexMutation mutation,
        string fileName,
        FileFingerprint fingerprint,
        FileReadResult<RecordReadResult<TRecord>> readResult,
        IReadOnlyFileIndexState<TKey, TProjection>? indexedState,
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
                    fingerprint,
                    readResult.Value.SourceSchemaVersion,
                    readResult.Value.Record);
                return result switch
                {
                    IndexOperationResult.Applied => IndexDecisionExecutionResult.Applied,
                    IndexOperationResult.NoChanges =>
                        throw new InvalidOperationException("Upsert operation did not apply successfully."),
                    IndexOperationResult.BlockedByAnotherKey => IndexDecisionExecutionResult.KeyLockMismatch,
                    _ => throw new ArgumentOutOfRangeException(nameof(result), result, null)
                };

            case IndexMutation.UpsertReadError:
                return UpsertError(scope!, fileName, fingerprint, readResult.Error!);

            case IndexMutation.UpsertFormatError:
                return UpsertError(scope!, fileName, fingerprint, CreateFormatError(fileName, indexedState!.SchemaVersion));

            default:
                throw new ArgumentOutOfRangeException(nameof(mutation), mutation, null);
        }
    }

    private static IndexDecisionExecutionResult UpsertError(
        RecordScope<TKey, TRecord, TProjection> scope,
        string fileName,
        FileFingerprint fingerprint,
        FileError error)
    {
        var result = scope.Upsert(fileName, fingerprint, error.ToErrorInfo());
        return result != IndexOperationResult.Applied
            ? throw new InvalidOperationException("Error upsert operation did not apply successfully.")
            : IndexDecisionExecutionResult.Applied;
    }

    private FileError CreateFormatError(string fileName, int? schemaVersion)
    {
        var expectedExtension = recordStore.GetExpectedFileExtension(schemaVersion);
        var exception = new RecordConversionException(
            $"Record format does not match its schema version: file=\"{fileName}\" version={schemaVersion?.ToString() ?? "none"} expectedExtension=\"{expectedExtension ?? "none"}\" actualExtension=\"{Path.GetExtension(fileName)}\".");
        return new FileError(FileErrorReason.Invalid, FileErrorPersistence.Persistent, exception);
    }
}
