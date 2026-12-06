using System.Collections.Generic;

namespace FolderDB.Indexing.State;

/// <summary>
/// Exposes read-only information about an indexed record.
/// </summary>
internal interface IReadOnlyRecordIndexState<TKey, TProjection>
{
    TKey Key { get; }

    IReadOnlyFileIndexState<TKey, TProjection> CurrentFile { get; }

    IReadOnlyDictionary<string, IReadOnlyFileIndexState<TKey, TProjection>> Files { get; }
}
