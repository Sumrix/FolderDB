using System;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization.Metadata;
using FolderDB.Codecs;
using FolderDB.Indexing.Persistence;

namespace FolderDB;

/// <summary>
/// Defines a collection to be opened with <see cref="FolderStore"/>.
/// </summary>
/// <typeparam name="TKey">The type of the record id.</typeparam>
/// <typeparam name="TRecord">The record type stored in the collection.</typeparam>
public class CollectionDefinition<TKey, TRecord> : CollectionDefinition<TKey, TRecord, NoProjection>
    where TRecord : class, IRecord<TKey>
    where TKey : notnull
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionDefinition{TKey, TRecord}"/> class
    /// for records that do not use schema versions, with the default format.
    /// </summary>
    /// <exception cref="InvalidOperationException">Reflection-based serialization is disabled.</exception>
    [RequiresUnreferencedCode("Uses reflection-based resolver via populateMissingResolver.")]
    [RequiresDynamicCode("May require runtime code generation for reflection-based serialization.")]
    [SetsRequiredMembers]
    public CollectionDefinition()
        : base(
            RecordSchema.WithoutVersioning<TRecord>(),
            (JsonTypeInfo<TKey>)IndexJsonOptions.Reflection.GetTypeInfo(typeof(TKey)),
            IndexDtoJsonContext.Default.NoProjection)
    {
        Projection = static _ => default;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionDefinition{TKey, TRecord}"/> class
    /// with the specified schema and JSON contract metadata.
    /// </summary>
    /// <param name="schema">The schema of the records.</param>
    /// <param name="keyTypeInfo">The JSON contract metadata used to store record ids in the index file.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="schema"/> or <paramref name="keyTypeInfo"/> is <see langword="null"/>.
    /// </exception>
    [SetsRequiredMembers]
    public CollectionDefinition(RecordSchema<TRecord> schema, JsonTypeInfo<TKey> keyTypeInfo)
        : base(schema, keyTypeInfo, IndexDtoJsonContext.Default.NoProjection)
    {
        Projection = static _ => default;
    }
}
