using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.Codecs;
using FolderDB.Indexing.Persistence;
using FolderDB.Infrastructure.Watching;
using FolderDB.Runtime;
using Microsoft.Extensions.Logging;

namespace FolderDB;

/// <summary>
/// Defines an indexed collection to be opened with <see cref="FolderStore"/>.
/// </summary>
/// <typeparam name="TKey">The type of the record id.</typeparam>
/// <typeparam name="TRecord">The record type stored in the collection.</typeparam>
/// <typeparam name="TProjection">The type of the indexed projection of a record.</typeparam>
public class CollectionDefinition<TKey, TRecord, TProjection> : ICollectionDefinition
    where TRecord : class, IRecord<TKey>
    where TKey : notnull
{
    private string? _name;
    private RecordSchema<TRecord> _schema;
    private Func<TRecord, TProjection> _projection = null!;

    /// <inheritdoc/>
    /// <exception cref="ArgumentException">The value is empty.</exception>
    public string? Name
    {
        get => _name;
        set
        {
            if (value is not null)
            {
                ArgumentException.ThrowIfNullOrEmpty(value);
            }

            _name = value;
        }
    }

    /// <inheritdoc/>
    public Type RecordType => typeof(TRecord);

    /// <summary>
    /// Gets or sets the comparer that orders record ids.
    /// </summary>
    /// <returns>The comparer that orders record ids.</returns>
    public IComparer<TKey>? KeyComparer { get; set; }

    /// <summary>
    /// Gets or sets the comparer that decides whether two record ids are the same.
    /// </summary>
    /// <returns>The comparer that decides whether two record ids are the same.</returns>
    public IEqualityComparer<TKey>? KeyEqualityComparer { get; set; }

    /// <summary>
    /// Gets or sets the generator that proposes file names for a record, in the order they are tried.
    /// </summary>
    /// <returns>The generator that proposes file names for a record.</returns>
    /// <remarks>
    /// <para>
    /// A candidate is a file name without an extension, which the collection appends. It must not be
    /// <see langword="null"/>, empty, or consist only of white-space characters, must not be too
    /// long for a file name, and must not contain any of the characters returned by
    /// <see cref="Path.GetInvalidFileNameChars"/>.
    /// </para>
    /// <para>
    /// Candidates are enumerated lazily. The next one is taken when a name is already taken by
    /// another record; running out of candidates fails the operation. A repeated candidate fails
    /// the operation.
    /// </para>
    /// </remarks>
    public Func<TRecord, IEnumerable<string>>? FileNames { get; set; }

    /// <summary>
    /// Gets or sets the schema that describes the upgrades between versions of the collection's records,
    /// and the format of each version.
    /// </summary>
    /// <returns>The schema of the records.</returns>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    public RecordSchema<TRecord> Schema
    {
        get => _schema;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _schema = value;
        }
    }

    /// <summary>
    /// Gets or sets the delegate that produces the indexed projection of a record.
    /// </summary>
    /// <returns>The delegate that produces the indexed projection of a record.</returns>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    public required Func<TRecord, TProjection> Projection
    {
        get => _projection;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _projection = value;
        }
    }

    /// <summary>
    /// Gets the JSON contract metadata used to store record ids in the index file.
    /// </summary>
    /// <returns>The JSON contract metadata of the record id type.</returns>
    public JsonTypeInfo<TKey> KeyTypeInfo { get; }

    /// <summary>
    /// Gets the JSON contract metadata used to store projections in the index file.
    /// </summary>
    /// <returns>The JSON contract metadata of the projection type.</returns>
    public JsonTypeInfo<TProjection> ProjectionTypeInfo { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionDefinition{TKey, TRecord, TProjection}"/> class
    /// for records that do not use schema versions, with the default format.
    /// </summary>
    /// <exception cref="InvalidOperationException">Reflection-based serialization is disabled.</exception>
    [RequiresUnreferencedCode("Uses reflection-based resolver via populateMissingResolver.")]
    [RequiresDynamicCode("May require runtime code generation for reflection-based serialization.")]
    public CollectionDefinition()
        : this(
            RecordSchema.WithoutVersioning<TRecord>(),
            (JsonTypeInfo<TKey>)IndexJsonOptions.Reflection.GetTypeInfo(typeof(TKey)),
            (JsonTypeInfo<TProjection>)IndexJsonOptions.Reflection.GetTypeInfo(typeof(TProjection)))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionDefinition{TKey, TRecord, TProjection}"/> class
    /// with the specified schema and JSON contract metadata.
    /// </summary>
    /// <param name="schema">The schema of the records.</param>
    /// <param name="keyTypeInfo">The JSON contract metadata used to store record ids in the index file.</param>
    /// <param name="projectionTypeInfo">The JSON contract metadata used to store projections in the index file.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="schema"/>, <paramref name="keyTypeInfo"/>, or <paramref name="projectionTypeInfo"/>
    /// is <see langword="null"/>.
    /// </exception>
    public CollectionDefinition(
        RecordSchema<TRecord> schema,
        JsonTypeInfo<TKey> keyTypeInfo,
        JsonTypeInfo<TProjection> projectionTypeInfo)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(keyTypeInfo);
        ArgumentNullException.ThrowIfNull(projectionTypeInfo);

        _schema = schema;
        KeyTypeInfo = keyTypeInfo;
        ProjectionTypeInfo = projectionTypeInfo;
    }

    /// <exception cref="ArgumentNullException"><paramref name="storeContext"/> is null.</exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    /// <remarks>
    /// Also exceptions from:
    /// <see cref="Directory.CreateDirectory(string)"/>,
    /// <see cref="PathWatcher(string, NotifyFilters, IEnumerable{string}, ILogger{PathWatcher})"/>,
    /// <see cref="PathWatcher.EnableRaisingEvents"/>.
    /// </remarks>
    async Task<ICollectionEngine> ICollectionDefinition.StartEngineAsync(
        string collectionPath,
        string indexFilePath,
        StoreContext storeContext,
        CancellationToken cancellationToken)
    {
        return await CollectionEngine<TKey, TRecord, TProjection>.StartAsync(
            collectionPath,
            indexFilePath,
            this,
            storeContext,
            cancellationToken);
    }
}
