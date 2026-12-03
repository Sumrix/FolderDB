namespace FolderDB.Indexing.State;

/// <summary>
/// Describes the result of a scoped index mutation.
/// </summary>
public enum IndexOperationResult
{
    Applied,

    NoChanges,

    BlockedByAnotherKey
}
