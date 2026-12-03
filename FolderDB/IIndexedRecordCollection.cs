using System.Collections.Generic;

namespace FolderDB;

/// <summary>
/// Represents a collection-like API with a projection index over file-backed records.
/// </summary>
/// <typeparam name="TKey">The type of the record key.</typeparam>
/// <typeparam name="TRecord">The record type stored in the collection.</typeparam>
/// <typeparam name="TProjection">The projection type the collection was defined with.</typeparam>
public interface IIndexedRecordCollection<TKey, TRecord, TProjection> : IRecordCollection<TKey, TRecord>
    where TRecord : class
{
    /// <summary>
    /// Gets the projection of each record.
    /// </summary>
    /// <returns>A dictionary of projections.</returns>
    /// <remarks>
    /// Contains the records in <see cref="Files"/> that carry no
    /// <see cref="IndexedFile{TProjection}.ErrorInfo"/>.
    /// </remarks>
    IReadOnlyDictionary<TKey, TProjection> Projections { get; }

    /// <summary>
    /// Gets the indexed state of the file currently associated with each record.
    /// </summary>
    /// <returns>A dictionary of indexed files.</returns>
    /// <remarks>
    /// Exactly one file is associated with each key. When several files on disk carry the same key,
    /// a file that reads successfully is preferred to one with a file error, then the file written
    /// last, and then the first file in lexicographic order. A file that has never been read
    /// successfully is not indexed at all.
    /// </remarks>
    IReadOnlyDictionary<TKey, IndexedFile<TProjection>> Files { get; }
}
