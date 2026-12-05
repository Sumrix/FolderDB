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
/// <typeparam name="TKey">The type of the record key.</typeparam>
/// <typeparam name="TRecord">The record type stored in the collection.</typeparam>
/// <typeparam name="TProjection">The type of the indexed projection of a record.</typeparam>
public class CollectionDefinition<TKey, TRecord, TProjection> : CollectionDefinition<TKey, TRecord>, ICollectionDefinition
    where TProjection : notnull
    where TRecord : class
    where TKey : notnull
{
    private Func<TRecord, TProjection> _projection = null!;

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
    /// Gets the JSON contract metadata used to store projections in the index file.
    /// </summary>
    /// <returns>The JSON contract metadata of the projection type.</returns>
    public JsonTypeInfo<TProjection> ProjectionTypeInfo { get; }

    /// <summary>
    /// Gets or sets the version of <see cref="Projection"/>. You usually do not need to set it: change it only
    /// when you change the projection without changing the schema version.
    /// </summary>
    /// <remarks>
    /// When this value differs from the one saved in the index, all projections are recalculated from the record files.
    /// </remarks>
    /// <returns>The version of the projection. The default is 0.</returns>
    public int ProjectionVersion { get; set; }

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
    /// <param name="keyTypeInfo">The JSON contract metadata used to store record keys in the index file.</param>
    /// <param name="projectionTypeInfo">The JSON contract metadata used to store projections in the index file.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="schema"/>, <paramref name="keyTypeInfo"/>, or <paramref name="projectionTypeInfo"/>
    /// is <see langword="null"/>.
    /// </exception>
    public CollectionDefinition(
        RecordSchema<TRecord> schema,
        JsonTypeInfo<TKey> keyTypeInfo,
        JsonTypeInfo<TProjection> projectionTypeInfo)
        : base(schema, keyTypeInfo)
    {
        ArgumentNullException.ThrowIfNull(projectionTypeInfo);

        ProjectionTypeInfo = projectionTypeInfo;
    }

    /// <exception cref="ArgumentNullException"><paramref name="storeContext"/> is null.</exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    /// <remarks>
    /// Also exceptions from:
    /// <see cref="Directory.CreateDirectory(string)"/>,
    /// <see cref="PathWatcher(string, NotifyFilters, IEnumerable{string}, ILogger{PathWatcher})"/>,
    /// <see cref="PathWatcher.EnableRaisingEvents"/>,
    /// <see cref="Directory.GetFiles(string, string, SearchOption)"/>.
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
            CreateContext(),
            storeContext,
            cancellationToken);
    }

    /// <inheritdoc/>
    internal override async Task<IFolderRecordCollection<TKey, TRecord>> OpenCollectionAsync(
        string path,
        StoreOptions? options,
        CancellationToken cancellationToken)
    {
        return await StoreFactory.OpenCollectionAsync<TKey, TRecord, TProjection>(path, this, options, cancellationToken);
    }

    internal CollectionContext<TKey, TRecord, TProjection> CreateContext()
    {
        return CreateContext(Projection, ProjectionTypeInfo, ProjectionVersion);
    }
}
