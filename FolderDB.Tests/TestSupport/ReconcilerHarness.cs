using System;
using System.IO;
using System.Threading.Tasks;
using FolderDB.Codecs;
using FolderDB.FileStorage;
using FolderDB.Indexing;
using FolderDB.Indexing.Reconciliation;
using FolderDB.Runtime;
using Microsoft.Extensions.Logging.Abstractions;

namespace FolderDB.Tests.TestSupport;

internal sealed class ReconcilerHarness : IAsyncDisposable
{
    private readonly string _rootPath;
    private readonly string _collectionPath;
    private readonly InlineRetryScheduler _retryScheduler;
    private readonly FileReconciler<string, TestRecord, string> _fileReconciler;
    private readonly DirectoryReconciler<string, TestRecord, string> _directoryReconciler;

    private ReconcilerHarness(
        string rootPath,
        string collectionPath,
        InlineRetryScheduler retryScheduler,
        CollectionIndex<string, TestRecord, string> index,
        FileReconciler<string, TestRecord, string> fileReconciler,
        DirectoryReconciler<string, TestRecord, string> directoryReconciler)
    {
        _rootPath = rootPath;
        _collectionPath = collectionPath;
        _retryScheduler = retryScheduler;
        _fileReconciler = fileReconciler;
        _directoryReconciler = directoryReconciler;
        CollectionPath = collectionPath;
        RetryScheduler = retryScheduler;
        Index = index;
    }

    public string CollectionPath { get; }

    public CollectionIndex<string, TestRecord, string> Index { get; }

    public InlineRetryScheduler RetryScheduler { get; }

    public void RequestFileReconcile(string path)
    {
        _retryScheduler.Enqueue(path, _fileReconciler.ReconcileAsync);
    }

    public void RequestDirectoryReconcile()
    {
        _retryScheduler.Enqueue(_collectionPath,
            (_, cancellationToken) => _directoryReconciler.ReconcileAsync(cancellationToken));
    }

    public static async Task<ReconcilerHarness> CreateAsync(IFileStore? fileStore = null)
    {
        var recordSchema = RecordSchema
            .StartWith<LegacyTestRecord>(0)
            .UpgradeTo(1, legacy => new TestRecord(legacy.Id, $"migrated-{legacy.LegacyValue}"))
            .Build();
        var rootPath = Directory.CreateTempSubdirectory().FullName;
        var collectionPath = Path.Combine(rootPath, "collection");
        var indexPath = Path.Combine(rootPath, "index-state.json");
        Directory.CreateDirectory(collectionPath);
        var collection = TestCollectionContext.Create<string, TestRecord, string>(
            static record => record.Id,
            static value => value.Value,
            static record => [record.Id],
            StringComparer.Ordinal,
            StringComparer.Ordinal,
            recordSchema,
            TestsJsonContext.Default.String,
            TestsJsonContext.Default.String);

        var indexEngine = await RecordScopedIndexEngine<string, TestRecord, string>.StartAsync(
            indexPath,
            collection,
            TestCollectionContext.CreateJsonIndexPersistence(
                TestsJsonContext.Default.String,
                TestsJsonContext.Default.String,
                StringComparer.Ordinal),
            autoSaveEnabled: false);
        var index = new CollectionIndex<string, TestRecord, string>(indexEngine, collection);

        var effectiveFileStore = fileStore ?? new FileStore();
        var resolvedSchema = new ResolvedRecordSchema<TestRecord>(recordSchema, TestCollectionContext.Codecs);
        var store = new RecordStore<string, TestRecord>(resolvedSchema, effectiveFileStore);
        var retryScheduler = new InlineRetryScheduler();
        var fileReconciler = new FileReconciler<string, TestRecord, string>(
            collection,
            effectiveFileStore,
            store,
            TestCollectionContext.CreateWriter(collectionPath, collection, store),
            index,
            NullLogger<FileReconciler<string, TestRecord, string>>.Instance);
        var directoryReconciler = new DirectoryReconciler<string, TestRecord, string>(
            collectionPath,
            resolvedSchema,
            index,
            fileReconciler,
            (path, minBackoff) => retryScheduler.Enqueue(path, fileReconciler.ReconcileAsync, minBackoff),
            NullLogger<DirectoryReconciler<string, TestRecord, string>>.Instance);

        return new ReconcilerHarness(
            rootPath,
            collectionPath,
            retryScheduler,
            index,
            fileReconciler,
            directoryReconciler);
    }

    public Task<string> WriteRecordAsync(string fileName, TestRecord record)
        => TestFiles.WriteAsync(Path.Combine(CollectionPath, fileName), record, schemaVersion: 1);

    public Task<string> WriteLegacyRecordAsync(string fileName, LegacyTestRecord record)
        => TestFiles.WriteAsync(Path.Combine(CollectionPath, fileName), record, schemaVersion: 0);

    public async ValueTask DisposeAsync()
    {
        RetryScheduler.Dispose();
        await Index.DisposeAsync();
        try
        {
            Directory.Delete(_rootPath, recursive: true);
        }
        catch
        {
        }
    }
}

internal sealed record LegacyTestRecord(string Id, string LegacyValue);
