using FolderDB.FileStorage;
using FolderDB.Retry;

namespace FolderDB.Indexing.Reconciliation;

internal class RetryDecisionMaker
{
    public RetryDecision MakeDecision(FileError? latestFileError, bool keyLockMismatch)
    {
        // See docs/index-reconciliation-rulebook.md, Chapter 3: Retry Decision.
        if (keyLockMismatch)
        {
            return RetryDecision.RetryWithMinBackoff;
        }

        return latestFileError?.Persistence == FileErrorPersistence.Transient
            ? RetryDecision.RetryWithBackoff
            : RetryDecision.Complete;
    }
}
