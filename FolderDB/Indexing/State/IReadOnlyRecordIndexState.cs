using System.Collections.Generic;

namespace FolderDB.Indexing.State;

/// <summary>
/// Exposes read-only information about an indexed record.
/// </summary>
/// <remarks>
/// This is a live view of the record, not a snapshot. Use it only under Key lock.
/// </remarks>
internal interface IReadOnlyRecordIndexState<TKey, TProjection>
{
    TKey Key { get; }

    FileIndexState<TKey, TProjection> CurrentFile { get; }

    IReadOnlyDictionary<string, FileIndexState<TKey, TProjection>> Files { get; }
}
