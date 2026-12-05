using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.Codecs;
using FolderDB.FileStorage;
using FolderDB.Infrastructure.Helpers;
using FolderDB.Infrastructure.Logging;
using FolderDB.Infrastructure.Watching;
using FolderDB.Retry;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FolderDB.Runtime;

// Internal because it is part of FolderStore's implementation.
internal sealed class StoreFactory
{
    private readonly string _rootPath;
    private readonly string _serviceDirectoryPath;
    private readonly StoreOptions _options;
    private readonly ILoggerFactory _loggerFactory;
    private StoreContext _context = null!;

    /// <exception cref="ArgumentNullException"><paramref name="rootPath"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// <see cref="StoreOptions.ServiceDirectory"/> resolves to the store directory.
    /// </exception>
    /// <remarks>
    /// Also exceptions from:
    /// <see cref="Path.GetFullPath(string)"/>.
    /// </remarks>
    private StoreFactory(string rootPath, StoreOptions? options)
    {
        ArgumentNullException.ThrowIfNull(rootPath);

        _options = options ?? new StoreOptions();

        _rootPath = PathHelper.GetFullDirectoryPath(rootPath);
        _serviceDirectoryPath = PathHelper.GetFullDirectoryPath(Path.Combine(_rootPath, _options.ServiceDirectory));
        _loggerFactory = _options.LoggerFactory ?? NullLoggerFactory.Instance;

        if (PathHelper.OSDependedPathComparer.Equals(_serviceDirectoryPath, _rootPath))
        {
            throw new ArgumentException(
                $"Service directory resolves to the store directory:" +
                $" serviceDirectory=\"{_options.ServiceDirectory}\" path=\"{_rootPath}\".",
                nameof(options));
        }
    }

    /// <exception cref="ArgumentNullException">
    /// <paramref name="path"/> or <paramref name="collectionDefinitions"/> is <see langword="null"/>.
    ///
    /// -or-
    ///
    /// <paramref name="collectionDefinitions"/> contains a <see langword="null"/> definition.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="collectionDefinitions"/> contains two definitions that collide by name or by
    /// record type.
    ///
    /// -or-
    ///
    /// <see cref="StoreOptions.ServiceDirectory"/> resolves to the store directory or to the directory
    /// of a collection.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A definition in <paramref name="collectionDefinitions"/> returned no collection engine.
    ///
    /// -or-
    ///
    /// A schema version of a definition has a format whose codec is not in <see cref="StoreOptions.Codecs"/>.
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
    public static async Task<FolderStore> OpenStoreAsync(
        string path,
        IReadOnlyList<ICollectionDefinition> collectionDefinitions,
        StoreOptions? options,
        CancellationToken cancellationToken)
    {
        // Validation
        ArgumentNullException.ThrowIfNull(collectionDefinitions);
        var factory = new StoreFactory(path, options);

        var enginesByType = new Dictionary<Type, ICollectionEngine>(collectionDefinitions.Count);
        var enginesByDirectoryName = new Dictionary<string, ICollectionEngine>(
            collectionDefinitions.Count, PathHelper.OSDependedPathComparer);
        var directoryNames = new string[collectionDefinitions.Count];

        for (var i = 0; i < collectionDefinitions.Count; i++)
        {
            var collectionDefinition = collectionDefinitions[i];
            if (collectionDefinition is null)
            {
                throw new ArgumentNullException(
                    nameof(collectionDefinitions),
                    $"The collection definition at index {i} is null.");
            }

            var directoryName = GetCollectionDirectoryName(collectionDefinition);

            if (!enginesByType.TryAdd(collectionDefinition.RecordType, NullEngine.Instance))
            {
                throw new ArgumentException(
                    $"Multiple collections with the same record type detected: '{collectionDefinition.RecordType.FullName}'.",
                    nameof(collectionDefinitions));
            }
            if (!enginesByDirectoryName.TryAdd(directoryName, NullEngine.Instance))
            {
                throw new ArgumentException(
                    $"Directory name collision detected after sanitizing collection names: '{directoryName}'.",
                    nameof(collectionDefinitions));
            }

            factory.ThrowIfServiceDirectoryCollides(directoryName, nameof(options));

            directoryNames[i] = directoryName;
        }

        // Construction
        factory.CreateContext();
        var logger = factory._loggerFactory.CreateLogger<StoreFactory>();

        using var _ = logger.BeginMethodScope();

        logger.LogTrace("Opening: path=\"{RootPath}\"", factory._rootPath);
        PathWatcher? rootPathWatcher = null;

        try
        {
            factory.CreateDirectories();

            for (var i = 0; i < collectionDefinitions.Count; i++)
            {
                var collectionDefinition = collectionDefinitions[i];
                var directoryName = directoryNames[i];

                var collectionEngine = await factory.StartEngineAsync(
                    collectionDefinition,
                    Path.Combine(factory._rootPath, directoryName),
                    factory.GetIndexFilePath(directoryName),
                    cancellationToken);

                enginesByType[collectionDefinition.RecordType] = collectionEngine;
                enginesByDirectoryName[directoryName] = collectionEngine;
            }

            // Only collection directories matter here. Watching LastWrite would report a collection
            // directory every time a file inside it changes and rescan the whole collection.
            rootPathWatcher = new PathWatcher(
                factory._rootPath,
                NotifyFilters.DirectoryName,
                logger: factory._loggerFactory.CreateLogger<PathWatcher>());

            var store = new FolderStore(
                factory._rootPath,
                factory._context,
                enginesByType,
                enginesByDirectoryName,
                rootPathWatcher);

            logger.LogDebug("Opened: path=\"{RootPath}\"", factory._rootPath);

            return store;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to open: path=\"{RootPath}\"", factory._rootPath);

            DisposeHelper.SafeDispose(rootPathWatcher);
            foreach (var collectionEngine in enginesByType.Values)
                await DisposeHelper.SafeDispose(collectionEngine);
            factory._context.Dispose();

            throw;
        }
    }

    /// <exception cref="ArgumentNullException">
    /// <paramref name="path"/> or <paramref name="definition"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <see cref="StoreOptions.ServiceDirectory"/> resolves to the store directory or to the directory
    /// of the collection.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A schema version of <paramref name="definition"/> has a format whose codec is not in
    /// <see cref="StoreOptions.Codecs"/>.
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
    public static async Task<FolderIndexedRecordCollection<TKey, TRecord, TProjection>> OpenCollectionAsync<TKey, TRecord, TProjection>(
        string path,
        CollectionDefinition<TKey, TRecord> definition,
        StoreOptions? options,
        CancellationToken cancellationToken)
        where TRecord : class
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(definition);

        var directoryName = GetCollectionDirectoryName(definition);

        var factory = new StoreFactory(path, options);
        factory.ThrowIfServiceDirectoryCollides(directoryName, nameof(options));
        factory.CreateContext();
        
        var logger = factory._loggerFactory.CreateLogger<StoreFactory>();

        using var _ = logger.BeginMethodScope();

        logger.LogTrace("Opening: path=\"{RootPath}\"", factory._rootPath);

        CollectionEngine<TKey, TRecord, TProjection>? collectionEngine = null;

        try
        {
            factory.CreateDirectories();

            var collectionPath = Path.Combine(factory._rootPath, directoryName);

            collectionEngine = (CollectionEngine<TKey, TRecord, TProjection>)await factory.StartEngineAsync(
                definition,
                collectionPath,
                factory.GetIndexFilePath(directoryName),
                cancellationToken);

            var collection = new FolderIndexedRecordCollection<TKey, TRecord, TProjection>(
                factory._rootPath,
                factory._context,
                collectionEngine);

            logger.LogDebug("Opened: path=\"{RootPath}\"", factory._rootPath);

            return collection;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to open: path=\"{RootPath}\"", factory._rootPath);

            await DisposeHelper.SafeDispose(collectionEngine);
            factory._context.Dispose();

            throw;
        }
    }

    private static string GetCollectionDirectoryName(ICollectionDefinition collectionDefinition)
    {
        var name = collectionDefinition.Name ?? collectionDefinition.RecordType.Name;

        return PathHelper.SanitizeFileName(name);
    }

    /// <exception cref="ArgumentException">
    /// The service directory resolves to the store directory or to the directory of a collection.
    /// </exception>
    /// <remarks>
    /// Also exceptions from:
    /// <see cref="Path.GetFullPath(string)"/>.
    /// </remarks>
    private void ThrowIfServiceDirectoryCollides(
        string collectionDirectoryName,
        string paramName)
    {
        var collectionPath = PathHelper.GetFullDirectoryPath(Path.Combine(_rootPath, collectionDirectoryName));
        if (PathHelper.OSDependedPathComparer.Equals(_serviceDirectoryPath, collectionPath))
        {
            throw new ArgumentException(
                $"Service directory resolves to a collection directory: serviceDirectory=\"{_serviceDirectoryPath}\" " +
                $"collectionDirectory=\"{collectionDirectoryName}\" path=\"{collectionPath}\".",
                paramName);
        }
    }

    /// <remarks>
    /// Also exceptions from:
    /// <see cref="Directory.CreateDirectory(string)"/>.
    /// </remarks>
    private void CreateDirectories()
    {
        Directory.CreateDirectory(_rootPath);
        Directory.CreateDirectory(_serviceDirectoryPath);
    }

    private string GetIndexFilePath(string directoryName)
    {
        return Path.Combine(_serviceDirectoryPath, $"{directoryName}.index.json");
    }

    /// <exception cref="InvalidOperationException">The definition returned no engine.</exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    /// <remarks>
    /// Also exceptions from:
    /// <see cref="Directory.CreateDirectory(string)"/>,
    /// <see cref="PathWatcher(string, NotifyFilters, IEnumerable{string}, ILogger{PathWatcher})"/>,
    /// <see cref="PathWatcher.EnableRaisingEvents"/>,
    /// <see cref="Directory.GetFiles(string, string, SearchOption)"/>.
    /// </remarks>
    private async Task<ICollectionEngine> StartEngineAsync(
        ICollectionDefinition collectionDefinition,
        string collectionPath,
        string indexFilePath,
        CancellationToken cancellationToken)
    {
        var collectionEngine = await collectionDefinition.StartEngineAsync(
            collectionPath,
            indexFilePath,
            _context,
            cancellationToken);

        if (collectionEngine is null)
        {
            throw new InvalidOperationException(
                $"The definition of collection '{collectionDefinition.Name}' returned no collection engine.");
        }

        return collectionEngine;
    }

    private void CreateContext()
    {
        _context = new StoreContext
        {
            LoggerFactory = _loggerFactory,
            FileStore = _options.FileStore ?? new FileStore(_loggerFactory.CreateLogger<FileStore>()),
            RetryScheduler = new TimeBucketQueueManager(_options.ReconciliationRetryDelays, _loggerFactory),
            ReadRetryDelays = _options.OperationRetryDelays.Read,
            WriteRetryDelays = _options.OperationRetryDelays.Write,
            IndexAutoSaveInterval = _options.IndexAutoSaveInterval,
            Codecs = new RecordCodecRegistry(_options.Codecs)
        };
    }

    private sealed class NullEngine : ICollectionEngine
    {
        public static readonly NullEngine Instance = new();

        public void RequestDirectoryReconcile() { }
        public Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
