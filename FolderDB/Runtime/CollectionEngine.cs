using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.Codecs;
using FolderDB.FileStorage;
using FolderDB.Indexing;
using FolderDB.Indexing.Persistence;
using FolderDB.Indexing.Reconciliation;
using FolderDB.Indexing.State;
using FolderDB.Infrastructure.Collections;
using FolderDB.Infrastructure.Helpers;
using FolderDB.Infrastructure.Logging;
using FolderDB.Infrastructure.Watching;
using FolderDB.Retry;
using Microsoft.Extensions.Logging;

namespace FolderDB.Runtime;

internal class CollectionEngine<TKey, TRecord, TProjection> :
    ICollectionEngine,
    IIndexedRecordCollection<TKey, TRecord, TProjection>
    where TRecord : class
    where TKey : notnull
{
    private readonly string _collectionPath;
    private readonly IRetryScheduler<string> _retryScheduler;
    private readonly CollectionIndex<TKey, TRecord, TProjection> _index;
    private readonly FileReconciler<TKey, TRecord, TProjection> _fileReconciler;
    private readonly DirectoryReconciler<TKey, TRecord, TProjection> _directoryReconciler;
    private readonly StoreOperationProcessor<TKey, TRecord, TProjection> _processor;
    private readonly PathWatcher _watcher;
    private readonly IReadOnlyDictionary<TKey, IndexedFile<TProjection>> _indexedFiles;
    private readonly IReadOnlyDictionary<TKey, TProjection> _projections;

    private int _disposed;

    public IReadOnlyDictionary<TKey, TProjection> Projections => _projections;
    public IReadOnlyDictionary<TKey, IndexedFile<TProjection>> Files => _indexedFiles;

    private CollectionEngine(
        string collectionPath,
        IRetryScheduler<string> retryScheduler,
        CollectionIndex<TKey, TRecord, TProjection> index,
        FileReconciler<TKey, TRecord, TProjection> fileReconciler,
        DirectoryReconciler<TKey, TRecord, TProjection> directoryReconciler,
        StoreOperationProcessor<TKey, TRecord, TProjection> processor,
        PathWatcher watcher)
    {
        _collectionPath = collectionPath;
        _retryScheduler = retryScheduler;
        _index = index;
        _fileReconciler = fileReconciler;
        _directoryReconciler = directoryReconciler;
        _processor = processor;
        _watcher = watcher;
        _indexedFiles = new MappedDictionaryView<TKey, IReadOnlyRecordIndexState<TKey, TProjection>, IndexedFile<TProjection>>(
            _index.Records, TryCreateIndexedFile);
        _projections = new MappedDictionaryView<TKey, IReadOnlyRecordIndexState<TKey, TProjection>, TProjection>(
            _index.Records, TryCreateProjection);
    }

    /// <exception cref="ArgumentNullException">
    /// <paramref name="collectionContext"/> or <paramref name="storeContext"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// No registered codec handles the format of one of the schema versions.
    /// </exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    /// <remarks>
    /// Also exceptions from:
    /// <see cref="Directory.CreateDirectory(string)"/>,
    /// <see cref="PathWatcher(string, NotifyFilters, IEnumerable{string}, ILogger{PathWatcher})"/>,
    /// <see cref="PathWatcher.EnableRaisingEvents"/>,
    /// <see cref="Directory.GetFiles(string, string, SearchOption)"/>.
    /// </remarks>
    internal static async Task<CollectionEngine<TKey, TRecord, TProjection>> StartAsync(
        string collectionPath,
        string indexFilePath,
        CollectionContext<TKey, TRecord, TProjection> collectionContext,
        StoreContext storeContext,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collectionContext);
        ArgumentNullException.ThrowIfNull(storeContext);

        var storage = storeContext.FileStore;
        var retryScheduler = storeContext.RetryScheduler;
        var loggerFactory = storeContext.LoggerFactory.CreateCollectionScopedLoggerFactory(collectionContext.Name);

        var log = loggerFactory.CreateLogger<CollectionEngine<TKey, TRecord, TProjection>>();
        using var _ = log.BeginMethodScope();

        Directory.CreateDirectory(collectionPath);

        var schema = new ResolvedRecordSchema<TRecord>(collectionContext.Schema, storeContext.Codecs);
        var rawStore = new RecordStore<TKey, TRecord>(schema, storage);
        var operationStore = new RecordStore<TKey, TRecord>(
            schema,
            new RetryFileStore(
                storage,
                storeContext.ReadRetryDelays,
                storeContext.WriteRetryDelays,
                loggerFactory));
        var rawWriter = new IndexedRecordWriter<TKey, TRecord, TProjection>(
            collectionPath,
            collectionContext,
            rawStore,
            loggerFactory.CreateLogger<IndexedRecordWriter<TKey, TRecord, TProjection>>());
        var operationWriter = new IndexedRecordWriter<TKey, TRecord, TProjection>(
            collectionPath,
            collectionContext,
            operationStore,
            loggerFactory.CreateLogger<IndexedRecordWriter<TKey, TRecord, TProjection>>());
        var index = await CreateIndexAsync(indexFilePath, collectionContext, rawStore, storeContext, loggerFactory, cancellationToken);

        var fileReconciler = new FileReconciler<TKey, TRecord, TProjection>(
            collectionContext,
            storage,
            rawStore,
            rawWriter,
            index,
            loggerFactory.CreateLogger<FileReconciler<TKey, TRecord, TProjection>>());
        var directoryReconciler = new DirectoryReconciler<TKey, TRecord, TProjection>(
            collectionPath,
            schema,
            index,
            fileReconciler,
            (path, minBackoff) => retryScheduler.Enqueue(path, fileReconciler.ReconcileAsync, minBackoff),
            loggerFactory.CreateLogger<DirectoryReconciler<TKey, TRecord, TProjection>>());

        var processor = new StoreOperationProcessor<TKey, TRecord, TProjection>(
            collectionPath,
            collectionContext,
            index,
            operationStore,
            operationWriter,
            fileReconciler,
            (path, minBackoff) => retryScheduler.Enqueue(path, fileReconciler.ReconcileAsync, minBackoff),
            loggerFactory.CreateLogger<StoreOperationProcessor<TKey, TRecord, TProjection>>());

        var watcher = new PathWatcher(
            collectionPath,
            NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            schema.FileExtensions,
            loggerFactory.CreateLogger<PathWatcher>());
        var collectionEngine = new CollectionEngine<TKey, TRecord, TProjection>(
            collectionPath,
            retryScheduler,
            index,
            fileReconciler,
            directoryReconciler,
            processor,
            watcher);
        watcher.Changed += (_, path) => collectionEngine.RequestFileReconcile(path);
        watcher.Error += (_, _) => collectionEngine.RequestDirectoryReconcile();
        watcher.EnableRaisingEvents = true;

        try
        {
            if (index.IsLoaded)
            {
                // The index is loaded, so we can reconcile the directory in the background.
                collectionEngine.RequestDirectoryReconcile();
            }
            else
            {
                // The index is not loaded and records stay unknown until the first rescan completes,
                // so we need to reconcile the directory synchronously before we can start the engine.
                await directoryReconciler.ReconcileAsync(cancellationToken);
            }

            // Started after the rescan, so that an interrupted one does not leave a partial index on disk.
            index.StartAutoSave();
            return collectionEngine;
        }
        catch
        {
            await collectionEngine.DisposeAsync();
            throw;
        }
    }

    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    private static async Task<CollectionIndex<TKey, TRecord, TProjection>> CreateIndexAsync(
        string indexFilePath,
        CollectionContext<TKey, TRecord, TProjection> collectionContext,
        RecordStore<TKey, TRecord> recordStore,
        StoreContext storeContext,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var persistence = new JsonCollectionIndexPersistence<TKey, TProjection>(
            collectionContext.KeyTypeInfo,
            collectionContext.ProjectionTypeInfo,
            collectionContext.KeyEqualityComparer,
            collectionContext.ProjectionVersion,
            recordStore.IsInSchemaVersionFormat,
            loggerFactory.CreateLogger<JsonCollectionIndexPersistence<TKey, TProjection>>());

        var engine = await RecordScopedIndexEngine<TKey, TRecord, TProjection>.LoadAsync(
            indexFilePath,
            collectionContext,
            persistence,
            storeContext.IndexAutoSaveInterval,
            loggerFactory,
            cancellationToken);

        return new CollectionIndex<TKey, TRecord, TProjection>(engine, collectionContext);
    }

    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileOperationException">
    /// The record file could not be read.
    ///
    /// -or-
    ///
    /// Its content could not be decoded.
    /// </exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public Task<TRecord?> GetAsync(TKey key, CancellationToken cancellationToken = default) => _processor.GetAsync(key, cancellationToken);

    /// <exception cref="ArgumentNullException">
    /// <paramref name="record"/> is <see langword="null"/>.
    ///
    /// -or-
    ///
    /// The key of the provided <paramref name="record"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="FileNameGenerationException">
    /// The configured <see cref="CollectionDefinition{TKey, TRecord}.FileNames"/> threw.
    ///
    /// -or-
    ///
    /// The generator produced a candidate that is <see langword="null"/>, empty, or consists only of white-space characters,
    /// too long, or contains one or more of the invalid characters defined in <see cref="Path.GetInvalidFileNameChars"/>.
    ///
    /// -or-
    ///
    /// The generator ran out of candidates.
    ///
    /// -or-
    ///
    /// The generator repeated a candidate.
    /// </exception>
    /// <exception cref="FileOperationException">
    /// The record could not be encoded.
    ///
    /// -or-
    ///
    /// The record file could not be written.
    /// </exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public Task UpsertAsync(TRecord record, CancellationToken cancellationToken = default) => _processor.UpsertAsync(record, cancellationToken);

    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileOperationException">The record file could not be deleted.</exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public Task DeleteAsync(TKey key, CancellationToken cancellationToken = default) => _processor.DeleteAsync(key, cancellationToken);

    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public Task<ReadResult<TRecord>> TryGetAsync(TKey key, CancellationToken cancellationToken = default) => _processor.TryGetAsync(key, cancellationToken);

    /// <exception cref="ArgumentNullException">
    /// <paramref name="record"/> is <see langword="null"/>.
    ///
    /// -or-
    ///
    /// The key of the provided <paramref name="record"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="FileNameGenerationException">
    /// The configured <see cref="CollectionDefinition{TKey, TRecord}.FileNames"/> threw.
    ///
    /// -or-
    ///
    /// The generator produced a candidate that is <see langword="null"/>, empty, or consists only of white-space characters,
    /// too long, or contains one or more of the invalid characters defined in <see cref="Path.GetInvalidFileNameChars"/>.
    ///
    /// -or-
    ///
    /// The generator ran out of candidates.
    ///
    /// -or-
    ///
    /// The generator repeated a candidate.
    /// </exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public Task<OperationResult> TryUpsertAsync(TRecord record, CancellationToken cancellationToken = default) => _processor.TryUpsertAsync(record, cancellationToken);

    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public Task<OperationResult> TryDeleteAsync(TKey key, CancellationToken cancellationToken = default) => _processor.TryDeleteAsync(key, cancellationToken);

    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public Task FlushAsync(CancellationToken cancellationToken = default) => _index.FlushAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        DisposeHelper.SafeDispose(_watcher);
        await DisposeHelper.SafeDispose(_index);
    }

    public void RequestDirectoryReconcile()
    {
        _retryScheduler.Enqueue(_collectionPath, ReconcileDirectoryAsync);
    }

    private void RequestFileReconcile(string path)
    {
        _retryScheduler.Enqueue(path, ReconcileFileAsync);
    }

    private Task<RetryDecision> ReconcileFileAsync(string path, CancellationToken cancellationToken)
    {
        return _fileReconciler.ReconcileAsync(path, cancellationToken);
    }

    private Task<RetryDecision> ReconcileDirectoryAsync(string _, CancellationToken cancellationToken)
    {
        return _directoryReconciler.ReconcileAsync(cancellationToken);
    }

    private static bool TryCreateProjection(
        IReadOnlyRecordIndexState<TKey, TProjection> record,
        [MaybeNullWhen(false)] out TProjection projection)
    {
        var fileState = record.CurrentFile;
        if (fileState.Status == FileIndexStatus.Committed && fileState.ErrorInfo is null)
        {
            projection = fileState.Projection!;
            return true;
        }

        projection = default;
        return false;
    }

    private static bool TryCreateIndexedFile(
        IReadOnlyRecordIndexState<TKey, TProjection> record,
        [MaybeNullWhen(false)] out IndexedFile<TProjection> file)
    {
        var fileState = record.CurrentFile;
        if (fileState.Status != FileIndexStatus.Reserved)
        {
            file = new(fileState.Projection, fileState.ErrorInfo, fileState.FileName);
            return true;
        }

        file = default;
        return false;
    }
}
