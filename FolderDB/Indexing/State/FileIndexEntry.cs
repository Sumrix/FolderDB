namespace FolderDB.Indexing.State;

// A cell of the file index: lets a mutation replace one immutable state with another
// without an operation on the index dictionaries.
internal class FileIndexEntry<TKey, TProjection>
{
    public required FileIndexState<TKey, TProjection> State { get; set; }
}
