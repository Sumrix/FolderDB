namespace FolderDB.Runtime;

/// <summary>
/// Represents the projection type of a collection defined without a projection.
/// </summary>
/// <remarks>
/// A collection gets this type from <see cref="CollectionDefinition{TKey, TRecord}"/>. It carries no data, so
/// the projection index of such a collection holds one entry per record and nothing to read from it.
/// </remarks>
internal readonly record struct NoProjection;
