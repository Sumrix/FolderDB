using System;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.Encoding;
using FolderDB.FileStorage;
using FolderDB.Indexing.Scopes;
using FolderDB.Runtime;

namespace FolderDB.Indexing.Reconciliation;

internal class FileUpdateDecisionExecutor<TKey, TRecord, TProjection>(
    IndexedRecordWriter<TKey, TRecord, TProjection> writer)
    where TKey : notnull
    where TRecord : class, IRecord<TKey>
{
    public async Task<OperationResult> ExecuteAsync(
        FileUpdateDecision decision,
        FileReadResult<RecordReadResult<TRecord>> readResult,
        RecordScope<TKey, TRecord, TProjection> fileRecordScope,
        CancellationToken cancellationToken)
    {
        if (decision == FileUpdateDecision.DoNothing)
        {
            return OperationResult.Success;
        }

        if (decision != FileUpdateDecision.UpdateFile)
        {
            throw new ArgumentOutOfRangeException(nameof(decision), decision, null);
        }

        return await writer.UpsertAsync(fileRecordScope, readResult.Value.Record, cancellationToken);
    }
}
