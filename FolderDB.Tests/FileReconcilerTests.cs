using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using FolderDB.Codecs;
using FolderDB.FileStorage;
using FolderDB.Indexing;
using FolderDB.Indexing.Reconciliation;
using FolderDB.Indexing.State;
using FolderDB.Retry;
using FolderDB.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace FolderDB.Tests;

// Decision makers and executors intentionally have no duplicate unit tests. They are direct,
// elementary translations of the decision tables in docs/index-reconciliation-rulebook.md;
// reproducing those tables as test expectations would create a second implementation of the
// same rules. These tests focus on the non-obvious orchestration behavior of FileReconciler.
public class FileReconcilerTests
{
    [Fact]
    public async Task ReconcileAsync_NewReadableFile_AddsItToIndex()
    {
        await using var harness = await Harness.CreateUnversionedAsync();
        var path = await harness.WriteAsync("record.json", new TestRecord("id-1", "value"));

        var result = await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.Complete);
        harness.Index.CurrentFiles["id-1"].FileName.Should().Be("record.json");
        harness.Index.CurrentFiles["id-1"].SchemaVersion.Should().BeNull();
    }

    [Fact]
    public async Task ReconcileAsync_WithoutVersioning_DoesNotRunFileUpdateLogic()
    {
        var scriptedStore = new ScriptedFileStore(new FileStore());
        await using var harness = await Harness.CreateUnversionedAsync(scriptedStore);
        var path = await harness.WriteAsync("record.json", new TestRecord("id-1", "first"));
        scriptedStore.EnqueueWriteResult(
            path,
            () => throw new InvalidOperationException(
                "File update logic must not write an unversioned file."));

        await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ReconcileAsync_UnexpectedException_CompletesWithoutRetry()
    {
        var scriptedStore = new ScriptedFileStore(new FileStore());
        await using var harness = await Harness.CreateUnversionedAsync(scriptedStore);
        var path = await harness.WriteAsync("record.json", new TestRecord("id-1", "value"));
        scriptedStore.EnqueueFingerprintResult(
            path,
            () => throw new InvalidOperationException("Unexpected reconciliation failure."));

        var result = await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.Complete);
        harness.Index.CurrentFiles.Should().NotContainKey("id-1");
    }

    [Theory]
    [InlineData("id-1", "id-2")]
    [InlineData("id-2", "id-1")]
    public async Task ReconcileAsync_FileChangesKey_MovesItBetweenRecords(
        string indexedKey,
        string fileKey)
    {
        await using var harness = await Harness.CreateUnversionedAsync();
        var path = await harness.WriteAsync("record.json", new TestRecord(indexedKey, "first"));
        await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        await harness.WriteAsync("record.json", new TestRecord(fileKey, "second"));
        var result = await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.Complete);
        harness.Index.CurrentFiles.Should().NotContainKey(indexedKey);
        harness.Index.CurrentFiles[fileKey].FileName.Should().Be("record.json");
        harness.Index.CurrentFiles[fileKey].Projection.Should().Be("second");
    }

    [Fact]
    public async Task ReconcileAsync_FingerprintChangesAfterLock_UsesLatestReadResult()
    {
        var scriptedStore = new ScriptedFileStore(new FileStore());
        await using var harness = await Harness.CreateUnversionedAsync(scriptedStore);
        var path = await harness.WriteAsync("record.json", new TestRecord("id-1", "first"));
        var replacement = await TestFiles.ToJsonAsync(new TestRecord("id-1", "second"), schemaVersion: null);
        var firstFingerprint = GetFingerprint(path);
        scriptedStore.EnqueueFingerprintResult(path, firstFingerprint);
        scriptedStore.EnqueueFingerprintResult(path, () => ReplaceFile(path, replacement));

        var result = await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.Complete);
        var state = harness.Index.CurrentFiles["id-1"];
        state.Projection.Should().Be("second");
        state.Fingerprint.Should().Be(GetFingerprint(path));
    }

    [Fact]
    public async Task ReconcileAsync_FileKeyChangesAfterLock_ReturnsMinRetryWithoutMutation()
    {
        var scriptedStore = new ScriptedFileStore(new FileStore());
        await using var harness = await Harness.CreateUnversionedAsync(scriptedStore);
        var path = await harness.WriteAsync("record.json", new TestRecord("id-1", "first"));
        var replacement = await TestFiles.ToJsonAsync(new TestRecord("id-2", "second"), schemaVersion: null);
        var firstFingerprint = GetFingerprint(path);
        scriptedStore.EnqueueFingerprintResult(path, firstFingerprint);
        scriptedStore.EnqueueFingerprintResult(path, () => ReplaceFile(path, replacement));

        var firstResult = await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        firstResult.Should().Be(RetryDecision.RetryWithMinBackoff);
        harness.Index.CurrentFiles.Should().BeEmpty();

        var secondResult = await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        secondResult.Should().Be(RetryDecision.Complete);
        harness.Index.CurrentFiles.Should().ContainSingle().Which.Key.Should().Be("id-2");
        harness.Index.CurrentFiles["id-2"].Projection.Should().Be("second");
    }

    // The pre-read fingerprint says the file exists, the read says it does not. Feeding the stale
    // pre-read observation to the post-read decision would keep the record with an error instead of
    // deleting it.
    [Fact]
    public async Task ReconcileAsync_FileDisappearsDuringRead_UsesPostReadObservation()
    {
        var scriptedStore = new ScriptedFileStore(new FileStore());
        await using var harness = await Harness.CreateUnversionedAsync(scriptedStore);
        var path = await harness.WriteAsync("record.json", new TestRecord("id-1", "value"));
        await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        scriptedStore.EnqueueFingerprintResult(
            path,
            new FileFingerprint(DateTime.UtcNow.AddMinutes(1), 123, Exists: true));
        scriptedStore.EnqueueReadAccessResult(
            path,
            FileErrorPersistence.Persistent,
            new FileFingerprint(null, null, Exists: false));
        scriptedStore.EnqueueFingerprintResult(path, new FileFingerprint(null, null, Exists: false));

        var result = await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.Complete);
        harness.Index.CurrentFiles.Should().NotContainKey("id-1");
    }

    [Fact]
    public async Task ReconcileAsync_MissingIndexedFile_RemovesItFromIndex()
    {
        await using var harness = await Harness.CreateUnversionedAsync();
        var path = await harness.WriteAsync("record.json", new TestRecord("id-1", "value"));
        await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        File.Delete(path);
        var result = await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.Complete);
        harness.Index.CurrentFiles.Should().NotContainKey("id-1");
    }

    [Fact]
    public async Task ReconcileAsync_InvalidIndexedFile_StoresErrorState()
    {
        await using var harness = await Harness.CreateUnversionedAsync();
        var path = await harness.WriteAsync("record.json", new TestRecord("id-1", "value"));
        await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        await File.WriteAllTextAsync(path, "invalid json", TestContext.Current.CancellationToken);
        var result = await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.Complete);
        var state = harness.Index.CurrentFiles["id-1"];
        state.ErrorInfo.Should().NotBeNull();
        state.ErrorInfo!.Reason.Should().Be(FileErrorReason.Invalid);
    }

    [Fact]
    public async Task ReconcileAsync_IndexedFileFingerprintFails_StoresErrorAndKeepsLastState()
    {
        var scriptedStore = new ScriptedFileStore(new FileStore());
        await using var harness = await Harness.CreateUnversionedAsync(scriptedStore);
        var path = await harness.WriteAsync("record.json", new TestRecord("id-1", "value"));
        await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);
        var indexedFingerprint = harness.Index.CurrentFiles["id-1"].Fingerprint;

        scriptedStore.EnqueueFingerprintError(path, new UnauthorizedAccessException("first pass"));
        scriptedStore.EnqueueFingerprintError(path, new UnauthorizedAccessException("second pass"));
        var result = await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.Complete);
        var state = harness.Index.CurrentFiles["id-1"];
        state.ErrorInfo.Should().NotBeNull();
        state.ErrorInfo!.Reason.Should().Be(FileErrorReason.Unavailable);
        state.Projection.Should().Be("value");
        state.Fingerprint.Should().Be(indexedFingerprint);
    }

    // The first pass reads the changed file, the second pass cannot observe it. The decision of the
    // second pass rests on its own observation, so the first pass read never reaches the index.
    [Fact]
    public async Task ReconcileAsync_FingerprintFailsAfterFirstRead_DoesNotIndexCachedRead()
    {
        var scriptedStore = new ScriptedFileStore(new FileStore());
        await using var harness = await Harness.CreateUnversionedAsync(scriptedStore);
        var path = await harness.WriteAsync("record.json", new TestRecord("id-1", "first"));
        await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);
        var indexedFingerprint = harness.Index.CurrentFiles["id-1"].Fingerprint;

        await harness.WriteAsync("record.json", new TestRecord("id-1", "second"));
        scriptedStore.EnqueueFingerprintResult(path, GetFingerprint(path));
        scriptedStore.EnqueueFingerprintError(path, new UnauthorizedAccessException("second pass"));
        var result = await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.Complete);
        var state = harness.Index.CurrentFiles["id-1"];
        state.ErrorInfo.Should().NotBeNull();
        state.Projection.Should().Be("first");
        state.Fingerprint.Should().Be(indexedFingerprint);
    }

    [Fact]
    public async Task ReconcileAsync_LegacyCurrentFile_UpdatesFileAndIndexedPhysicalState()
    {
        await using var harness = await Harness.CreateVersionedAsync();
        var path = await harness.WriteLegacyAsync("record.json", new LegacyTestRecord("id-1", "legacy"));

        var result = await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.Complete);
        var persisted = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        JsonSerializer.Deserialize(persisted, TestsJsonContext.Default.TestRecord)
            .Should().Be(new TestRecord("id-1", "migrated-legacy"));
        persisted.Should().NotContain("LegacyValue");

        var state = harness.Index.CurrentFiles["id-1"];
        state.SchemaVersion.Should().Be(1);
        state.Fingerprint.Should().Be(GetFingerprint(path));
    }

    [Fact]
    public async Task ReconcileAsync_LegacyDormantFile_DoesNotUpdateFile()
    {
        await using var harness = await Harness.CreateVersionedAsync();
        var legacyPath = await harness.WriteLegacyAsync("legacy.json", new LegacyTestRecord("id-1", "legacy"));
        var currentPath = await harness.WriteAsync("current.json", new TestRecord("id-1", "current"));

        await harness.Reconciler.ReconcileAsync(currentPath, TestContext.Current.CancellationToken);
        var result = await harness.Reconciler.ReconcileAsync(legacyPath, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.Complete);
        harness.Index.CurrentFiles["id-1"].FileName.Should().Be("current.json");
        harness.GetRecord("id-1").Files["legacy.json"].SchemaVersion.Should().Be(0);
        (await File.ReadAllTextAsync(legacyPath, TestContext.Current.CancellationToken)).Should().Contain("LegacyValue");
    }

    [Fact]
    public async Task ReconcileAsync_TransientFormatUpdateWriteFailure_ReturnsRetryAndKeepsPhysicalVersion()
    {
        var scriptedStore = new ScriptedFileStore(new FileStore());
        await using var harness = await Harness.CreateVersionedAsync(scriptedStore);
        var path = await harness.WriteLegacyAsync("record.json", new LegacyTestRecord("id-1", "legacy"));
        scriptedStore.EnqueueWriteResult(
            path,
            new FileWriteResult(
                null,
                new FileError(
                    FileErrorReason.Unavailable,
                    FileErrorPersistence.Transient,
                    new IOException("transient write"))));

        var firstResult = await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        firstResult.Should().Be(RetryDecision.RetryWithBackoff);
        harness.Index.CurrentFiles["id-1"].SchemaVersion.Should().Be(0);
        (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).Should().Contain("LegacyValue");

        var secondResult = await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        secondResult.Should().Be(RetryDecision.Complete);
        harness.Index.CurrentFiles["id-1"].SchemaVersion.Should().Be(1);
    }

    [Fact]
    public async Task ReconcileAsync_LegacyCurrentFileInAnotherFormat_MovesRecordToCurrentFormatFile()
    {
        await using var harness = await Harness.CreateVersionedWithAlternativeCurrentFormatAsync();
        var legacyPath = await harness.WriteLegacyAsync("record.json", new LegacyTestRecord("id-1", "legacy"));

        var result = await harness.Reconciler.ReconcileAsync(legacyPath, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.Complete);
        File.Exists(legacyPath).Should().BeFalse();
        var currentPath = Path.Combine(harness.CollectionPath, "record.alt");
        var persisted = await File.ReadAllTextAsync(currentPath, TestContext.Current.CancellationToken);
        JsonSerializer.Deserialize(persisted, TestsJsonContext.Default.TestRecord)
            .Should().Be(new TestRecord("id-1", "migrated-legacy"));

        var record = harness.GetRecord("id-1");
        record.Files.Keys.Should().BeEquivalentTo(["record.alt"]);
        var state = record.CurrentFile;
        state.ErrorInfo.Should().BeNull();
        state.SchemaVersion.Should().Be(1);
        state.Fingerprint.Should().Be(GetFingerprint(currentPath));
    }

    [Fact]
    public async Task ReconcileAsync_LegacyFileNameInCurrentFormatTakenByAnotherKey_MovesRecordToGeneratedFileName()
    {
        await using var harness = await Harness.CreateVersionedWithAlternativeCurrentFormatAsync();
        var takenPath = await harness.WriteAsync("record.alt", new TestRecord("id-2", "other"));
        await harness.Reconciler.ReconcileAsync(takenPath, TestContext.Current.CancellationToken);
        var legacyPath = await harness.WriteLegacyAsync("record.json", new LegacyTestRecord("id-1", "legacy"));

        var result = await harness.Reconciler.ReconcileAsync(legacyPath, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.Complete);
        File.Exists(legacyPath).Should().BeFalse();
        harness.GetRecord("id-1").Files.Keys.Should().BeEquivalentTo(["id-1.alt"]);
        harness.GetRecord("id-2").Files.Keys.Should().BeEquivalentTo(["record.alt"]);
        var taken = await File.ReadAllTextAsync(takenPath, TestContext.Current.CancellationToken);
        JsonSerializer.Deserialize(taken, TestsJsonContext.Default.TestRecord)
            .Should().Be(new TestRecord("id-2", "other"));
    }

    // The file that takes the name is on disk but not in the index yet, so only the disk can
    // reject the name. Overwriting it would lose another record.
    [Fact]
    public async Task ReconcileAsync_LegacyFileNameInCurrentFormatTakenByUnindexedFile_MovesRecordToGeneratedFileName()
    {
        await using var harness = await Harness.CreateVersionedWithAlternativeCurrentFormatAsync();
        var takenPath = await harness.WriteAsync("record.alt", new TestRecord("id-2", "other"));
        var legacyPath = await harness.WriteLegacyAsync("record.json", new LegacyTestRecord("id-1", "legacy"));

        var result = await harness.Reconciler.ReconcileAsync(legacyPath, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.Complete);
        var taken = await File.ReadAllTextAsync(takenPath, TestContext.Current.CancellationToken);
        JsonSerializer.Deserialize(taken, TestsJsonContext.Default.TestRecord)
            .Should().Be(new TestRecord("id-2", "other"));
        File.Exists(legacyPath).Should().BeFalse();
        harness.GetRecord("id-1").Files.Keys.Should().BeEquivalentTo(["id-1.alt"]);
    }

    [Fact]
    public async Task ContinueAfterRead_WithHeldMatchingLock_UpdatesIndex()
    {
        await using var harness = await Harness.CreateUnversionedAsync();
        var path = await harness.WriteAsync("record.json", new TestRecord("id-1", "first"));
        await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        await harness.WriteAsync("record.json", new TestRecord("ID-1", "second"));
        var readResult = await harness.Store.ReadAsync(path, TestContext.Current.CancellationToken);
        using var sharedScope = await harness.Index.EnterSharedScopeAsync(TestContext.Current.CancellationToken);
        using var recordScope = await sharedScope.LockRecordAsync("id-1", TestContext.Current.CancellationToken);

        var result = await harness.Reconciler.ContinueAfterReadAsync(
            path,
            sharedScope,
            recordScope,
            readResult, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.Complete);
        harness.Index.CurrentFiles["id-1"].Projection.Should().Be("second");
    }

    [Fact]
    public async Task ContinueAfterRead_WithDifferentFileKey_DeletesStaleIndexEntryAndRequestsRetry()
    {
        await using var harness = await Harness.CreateUnversionedAsync();
        var path = await harness.WriteAsync("record.json", new TestRecord("id-1", "first"));
        await harness.Reconciler.ReconcileAsync(path, TestContext.Current.CancellationToken);

        await harness.WriteAsync("record.json", new TestRecord("id-2", "second"));
        var readResult = await harness.Store.ReadAsync(path, TestContext.Current.CancellationToken);
        using var sharedScope = await harness.Index.EnterSharedScopeAsync(TestContext.Current.CancellationToken);
        using var recordScope = await sharedScope.LockRecordAsync("id-1", TestContext.Current.CancellationToken);

        var result = await harness.Reconciler.ContinueAfterReadAsync(
            path,
            sharedScope,
            recordScope,
            readResult, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.RetryWithMinBackoff);
        harness.Index.CurrentFiles.Should().NotContainKey("id-1");
        harness.Index.CurrentFiles.Should().NotContainKey("id-2");
    }

    [Fact]
    public async Task ContinueAfterRead_LegacyFile_UpdatesIndexAndRequestsRetry()
    {
        await using var harness = await Harness.CreateVersionedAsync();
        var path = await harness.WriteLegacyAsync("record.json", new LegacyTestRecord("id-1", "legacy"));
        var readResult = await harness.Store.ReadAsync(path, TestContext.Current.CancellationToken);
        using var sharedScope = await harness.Index.EnterSharedScopeAsync(TestContext.Current.CancellationToken);
        using var recordScope = await sharedScope.LockRecordAsync("id-1", TestContext.Current.CancellationToken);

        var result = await harness.Reconciler.ContinueAfterReadAsync(path, sharedScope, recordScope, readResult, TestContext.Current.CancellationToken);

        result.Should().Be(RetryDecision.RetryWithMinBackoff);
        harness.Index.CurrentFiles["id-1"].SchemaVersion.Should().Be(0);
        (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).Should().Contain("LegacyValue");
    }

    private static FileFingerprint GetFingerprint(string path)
    {
        return new FileStore().GetFileFingerprint(path).Fingerprint!.Value;
    }

    private static FileFingerprint ReplaceFile(string path, string json)
    {
        File.WriteAllText(path, json);
        return GetFingerprint(path);
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly string _rootPath;

        private Harness(
            string rootPath,
            string collectionPath,
            RecordScopedIndexEngine<string, TestRecord, string> engine,
            CollectionIndex<string, TestRecord, string> index,
            RecordStore<string, TestRecord> store,
            FileReconciler<string, TestRecord, string> reconciler)
        {
            _rootPath = rootPath;
            CollectionPath = collectionPath;
            Engine = engine;
            Index = index;
            Store = store;
            Reconciler = reconciler;
        }

        public string CollectionPath { get; }
        public RecordScopedIndexEngine<string, TestRecord, string> Engine { get; }
        public CollectionIndex<string, TestRecord, string> Index { get; }
        public RecordStore<string, TestRecord> Store { get; }
        public FileReconciler<string, TestRecord, string> Reconciler { get; }
        public int? CurrentSchemaVersion { get; private init; }

        public static async Task<Harness> CreateUnversionedAsync(IFileStore? fileStore = null)
        {
            var policy = RecordSchema.WithoutVersioning(
                JsonCodec.CreateFormat(TestsJsonContext.Default.TestRecord));
            return await CreateAsync(policy, currentSchemaVersion: null, fileStore);
        }

        public static async Task<Harness> CreateVersionedAsync(IFileStore? fileStore = null)
        {
            var policy = RecordSchema
                .StartWith<LegacyTestRecord>(0)
                .UpgradeTo(1, legacy => new TestRecord(legacy.Id, $"migrated-{legacy.LegacyValue}"))
                .Build();
            return await CreateAsync(policy, currentSchemaVersion: 1, fileStore);
        }

        // Version 0 is in the default JSON format, version 1 in the alternative one, so updating a
        // legacy file has to move it to another extension.
        public static async Task<Harness> CreateVersionedWithAlternativeCurrentFormatAsync()
        {
            var policy = RecordSchema
                .StartWith<LegacyTestRecord>(0)
                .UpgradeTo(
                    1,
                    legacy => new TestRecord(legacy.Id, $"migrated-{legacy.LegacyValue}"),
                    new AlternativeJsonFormat<TestRecord>(TestsJsonContext.Default.TestRecord))
                .Build();
            return await CreateAsync(
                policy,
                currentSchemaVersion: 1,
                fileStore: null,
                new RecordCodecRegistry([new JsonCodec(), new AlternativeJsonCodec()]));
        }

        private static async Task<Harness> CreateAsync(
            RecordSchema<TestRecord> policy,
            int? currentSchemaVersion,
            IFileStore? fileStore,
            RecordCodecRegistry? codecs = null)
        {
            var rootPath = Directory.CreateTempSubdirectory().FullName;
            var collectionPath = Path.Combine(rootPath, "collection");
            var indexPath = Path.Combine(rootPath, "index.json");
            Directory.CreateDirectory(collectionPath);

            var context = TestCollectionContext.Create<string, TestRecord, string>(
                static record => record.Id,
                static record => record.Value,
                static record => [record.Id],
                StringComparer.OrdinalIgnoreCase,
                StringComparer.OrdinalIgnoreCase,
                policy,
                TestsJsonContext.Default.String,
                TestsJsonContext.Default.String);
            var persistence = TestCollectionContext.CreateJsonIndexPersistence(
                TestsJsonContext.Default.String,
                TestsJsonContext.Default.String,
                StringComparer.OrdinalIgnoreCase);
            var engine = await RecordScopedIndexEngine<string, TestRecord, string>.LoadAsync(
                indexPath,
                context,
                persistence);
            var index = new CollectionIndex<string, TestRecord, string>(engine, context);
            var effectiveFileStore = fileStore ?? new FileStore();
            var store = TestCollectionContext.CreateRecordStore<string, TestRecord>(policy, effectiveFileStore, codecs);
            var reconciler = new FileReconciler<string, TestRecord, string>(
                context,
                effectiveFileStore,
                store,
                TestCollectionContext.CreateWriter(collectionPath, context, store),
                index,
                NullLogger<FileReconciler<string, TestRecord, string>>.Instance);

            return new(rootPath, collectionPath, engine, index, store, reconciler)
            {
                CurrentSchemaVersion = currentSchemaVersion,
            };
        }

        public IReadOnlyRecordIndexState<string, string> GetRecord(string key)
        {
            Engine.TryGetRecord(key, out var record).Should().BeTrue();
            return record!;
        }

        public Task<string> WriteAsync(string fileName, TestRecord record)
            => TestFiles.WriteAsync(Path.Combine(CollectionPath, fileName), record, CurrentSchemaVersion);

        public Task<string> WriteLegacyAsync(string fileName, LegacyTestRecord record)
            => TestFiles.WriteAsync(Path.Combine(CollectionPath, fileName), record, schemaVersion: 0);

        public async ValueTask DisposeAsync()
        {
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
}
