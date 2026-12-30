namespace FolderDB.Indexing.State;

// Links a file to its record, so that one dictionary lookup by file name finds both.
// The record is live, so a link never leaves the index engine.
internal class RecordFileLink<TKey, TProjection>
{
    public required FileIndexState<TKey, TProjection> File { get; set; }

    // Can be accessed only under File.RecordKey lock.
    public RecordIndexState<TKey, TProjection> Record { get; set; } = null!;
}
