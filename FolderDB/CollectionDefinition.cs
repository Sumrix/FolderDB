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
/// Defines a collection to be opened with <see cref="FolderStore"/>.
/// </summary>
/// <typeparam name="TKey">The type of the record key.</typeparam>
/// <typeparam name="TRecord">The record type stored in the collection.</typeparam>
public class CollectionDefinition<TKey, TRecord> : ICollectionDefinition
    where TRecord : class
    where TKey : notnull
{
    private string? _name;
    private RecordSchema<TRecord> _schema;
    private Func<TRecord, TKey> _key = null!;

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
    /// Gets or sets the delegate that returns the key of a record.
    /// </summary>
    /// <returns>The delegate that returns the key of a record.</returns>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    public required Func<TRecord, TKey> Key
    {
        get => _key;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _key = value;
        }
    }

    /// <summary>
    /// Gets or sets the comparer that orders record keys.
    /// </summary>
    /// <returns>The comparer that orders record keys.</returns>
    public IComparer<TKey>? KeyComparer { get; set; }

    /// <summary>
    /// Gets or sets the comparer that decides whether two record keys are the same.
    /// </summary>
    /// <returns>The comparer that decides whether two record keys are the same.</returns>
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
    /// Gets the JSON contract metadata used to store record keys in the index file.
    /// </summary>
    /// <returns>The JSON contract metadata of the record key type.</returns>
    public JsonTypeInfo<TKey> KeyTypeInfo { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionDefinition{TKey, TRecord}"/> class
    /// for records that do not use schema versions, with the default format.
    /// </summary>
    /// <exception cref="InvalidOperationException">Reflection-based serialization is disabled.</exception>
    [RequiresUnreferencedCode("Uses reflection-based resolver via populateMissingResolver.")]
    [RequiresDynamicCode("May require runtime code generation for reflection-based serialization.")]
    public CollectionDefinition()
        : this(
            RecordSchema.WithoutVersioning<TRecord>(),
            (JsonTypeInfo<TKey>)IndexJsonOptions.Reflection.GetTypeInfo(typeof(TKey)))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionDefinition{TKey, TRecord}"/> class
    /// with the specified schema and JSON contract metadata.
    /// </summary>
    /// <param name="schema">The schema of the records.</param>
    /// <param name="keyTypeInfo">The JSON contract metadata used to store record keys in the index file.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="schema"/> or <paramref name="keyTypeInfo"/> is <see langword="null"/>.
    /// </exception>
    public CollectionDefinition(RecordSchema<TRecord> schema, JsonTypeInfo<TKey> keyTypeInfo)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(keyTypeInfo);

        _schema = schema;
        KeyTypeInfo = keyTypeInfo;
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
        return await CollectionEngine<TKey, TRecord, NoProjection>.StartAsync(
            collectionPath,
            indexFilePath,
            CreateContext(static _ => default(NoProjection), IndexDtoJsonContext.Default.NoProjection, null),
            storeContext,
            cancellationToken);
    }

    // Virtual because only the definition knows the projection type its engine is started with.
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <see cref="StoreOptions.ServiceDirectory"/> resolves to the store directory or to the directory
    /// of the collection.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A schema version of the definition has a format whose codec is not in <see cref="StoreOptions.Codecs"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    /// <remarks>
    /// Also exceptions from:
    /// <see cref="Path.GetFullPath(string)"/>,
    /// <see cref="Directory.CreateDirectory(string)"/>,
    /// <see cref="PathWatcher(string, NotifyFilters, IEnumerable{string}, ILogger{PathWatcher})"/>,
    /// <see cref="PathWatcher.EnableRaisingEvents"/>,
    /// <see cref="Directory.GetFiles(string, string, SearchOption)"/>.
    /// </remarks>
    internal virtual async Task<IFolderRecordCollection<TKey, TRecord>> OpenCollectionAsync(
        string path,
        StoreOptions? options,
        CancellationToken cancellationToken)
    {
        return await StoreFactory.OpenCollectionAsync<TKey, TRecord, NoProjection>(path, this, options, cancellationToken);
    }

    private protected CollectionContext<TKey, TRecord, TProjection> CreateContext<TProjection>(
        Func<TRecord, TProjection> projection,
        JsonTypeInfo<TProjection> projectionTypeInfo,
        int? projectionVersion)
    {
        var key = Key;

        return new CollectionContext<TKey, TRecord, TProjection>
        {
            Name = Name ?? typeof(TRecord).Name,
            GetKey = key,
            KeyComparer = KeyComparer ?? Comparer<TKey>.Default,
            KeyEqualityComparer = KeyEqualityComparer ?? EqualityComparer<TKey>.Default,
            FileNameGenerator = FileNames ?? (record => DefaultFileNaming(key(record))),
            CreateProjection = projection,
            Schema = Schema,
            KeyTypeInfo = KeyTypeInfo,
            ProjectionTypeInfo = projectionTypeInfo,
            ProjectionVersion = projectionVersion
        };
    }

    private static IEnumerable<string> DefaultFileNaming(TKey key)
    {
        var fileName = key.ToString();
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new InvalidOperationException(
                $"Generated file name for record with key '{key}' is null or whitespace.");
        }

        yield return fileName;
    }
}
