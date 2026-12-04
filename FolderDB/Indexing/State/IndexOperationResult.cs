namespace FolderDB.Indexing.State;

/// <summary>
/// Describes the result of a scoped index mutation.
/// </summary>
internal enum IndexOperationResult
{
    Applied,

    NoChanges,

    BlockedByAnotherKey
}
