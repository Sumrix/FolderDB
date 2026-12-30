using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using FolderDB.Codecs;
using FolderDB.FileStorage;
using FolderDB.Indexing;
using FolderDB.Indexing.Persistence;
using FolderDB.Indexing.State;
using FolderDB.Runtime;
using FolderDB.Tests.TestSupport;

namespace FolderDB.Tests;

public class RecordScopedIndexEngineTests : IDisposable
{
    private static readonly CollectionContext<string, TestRecord, string> _stringCollection =
        TestCollectionContext.Create<string, TestRecord, string>(
            static record => record.Id,
            static value => value.Value,
            static record => [record.Id],
            StringComparer.Ordinal,
            StringComparer.Ordinal,
            RecordSchema.StartWith(1, JsonCodec.CreateFormat(TestsJsonContext.Default.TestRecord)).Build(),
            TestsJsonContext.Default.String,
            TestsJsonContext.Default.String);
    private static readonly JsonCollectionIndexPersistence<string, string> _stringPersistence =
        TestCollectionContext.CreateJsonIndexPersistence(
            TestsJsonContext.Default.String,
            TestsJsonContext.Default.String,
            StringComparer.Ordinal);

    private static readonly CollectionContext<string, TestRecord, NoProjection> _noProjectionCollection =
        TestCollectionContext.Create<string, TestRecord, NoProjection>(
            static record => record.Id,
            static _ => default,
            static record => [record.Id],
            StringComparer.Ordinal,
            StringComparer.Ordinal,
            RecordSchema.StartWith(1, JsonCodec.CreateFormat(TestsJsonContext.Default.TestRecord)).Build(),
            TestsJsonContext.Default.String,
            TestsJsonContext.Default.NoProjection);
    private static readonly JsonCollectionIndexPersistence<string, NoProjection> _noProjectionPersistence =
        TestCollectionContext.CreateJsonIndexPersistence(
            TestsJsonContext.Default.String,
            TestsJsonContext.Default.NoProjection,
            StringComparer.Ordinal);

    private readonly string _dir;
    private readonly string _path;

    public RecordScopedIndexEngineTests()
    {
        _dir = Directory.CreateTempSubdirectory().FullName;
        _path = Path.Combine(_dir, "index.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public async Task LoadFileAsync_WhenFileMissing_StartsWithEmptyState()
    {
        await using var engine = await CreateNoProjectionEngineAsync();
        ShouldBeEmpty(engine);
    }

    [Fact]
    public async Task LoadFileAsync_WhenJsonInvalid_StartsWithEmptyState()
    {
        await File.WriteAllTextAsync(_path, "not a json", TestContext.Current.CancellationToken);
        await using var engine = await CreateNoProjectionEngineAsync();
        ShouldBeEmpty(engine);
    }

    [Fact]
    public async Task Upsert_AddsRecordAndFileMapping()
    {
        await using var engine = await CreateNoProjectionEngineAsync();
        var fingerprint = new FileFingerprint(DateTime.UnixEpoch, 10, true);

        engine.Upsert("id-1", "file-a.json", fingerprint, 1, new TestRecord("id-1", "value")).Should().Be(IndexOperationResult.Applied);

        var expected = new IndexSnapshot(
            [new("id-1", "id-1", "file-a.json", [new("file-a.json", "id-1", FileIndexStatus.Committed, fingerprint)])],
            [new("file-a.json", "id-1", FileIndexStatus.Committed, fingerprint)]);

        ShouldMatchSnapshot(engine, expected);
    }

    [Fact]
    public async Task Upsert_MultipleFilesForRecord_SelectsCurrentByLastWriteThenFirstFileName()
    {
        await using var engine = await CreateNoProjectionEngineAsync();

        var t1 = new DateTime(2025, 01, 01, 0, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2025, 01, 01, 0, 0, 1, DateTimeKind.Utc);

        engine.Upsert("id-1", "b.json", new(t1, 1, true), 1, new TestRecord("id-1", "value")).Should().Be(IndexOperationResult.Applied);
        engine.Upsert("id-1", "c.json", new(t2, 1, true), 1, new TestRecord("id-1", "value")).Should().Be(IndexOperationResult.Applied);
        engine.CurrentFiles["id-1"].FileName.Should().Be("c.json");

        engine.Upsert("id-1", "a.json", new(t2, 1, true), 1, new TestRecord("id-1", "value")).Should().Be(IndexOperationResult.Applied);
        engine.CurrentFiles["id-1"].FileName.Should().Be("a.json");
    }

    [Fact]
    public async Task CurrentFiles_WhenCommittedAndErrorInfoFilesExist_PrefersCommittedStatus()
    {
        await using var engine = await CreateNoProjectionEngineAsync();

        var older = new FileFingerprint(new DateTime(2025, 01, 01, 0, 0, 0, DateTimeKind.Utc), 1, true);
        var newer = new FileFingerprint(new DateTime(2025, 01, 01, 0, 0, 1, DateTimeKind.Utc), 1, true);
        var errorInfo = FileErrorInfo.Create(
            FileErrorReason.Invalid,
            FileErrorPersistence.Persistent,
            new InvalidDataException("broken"));

        engine.Upsert("id-1", "committed.json", older, 1, new TestRecord("id-1", "value")).Should().Be(IndexOperationResult.Applied);
        engine.Upsert("id-1", "invalid.json", older, 1, new TestRecord("id-1", "value")).Should().Be(IndexOperationResult.Applied);
        engine.UpdateError("id-1", "invalid.json", newer, errorInfo).Should().Be(IndexOperationResult.Applied);

        engine.CurrentFiles["id-1"].FileName.Should().Be("committed.json");

        engine.DeleteFile("id-1", "committed.json").Should().Be(IndexOperationResult.Applied);
        engine.CurrentFiles["id-1"].FileName.Should().Be("invalid.json");
    }

    [Fact]
    public async Task Upsert_WhenFileBelongsToAnotherKey_ReturnsBlockedAndKeepsOriginalOwner()
    {
        await using var engine = await CreateNoProjectionEngineAsync();
        var fp = new FileFingerprint(DateTime.UnixEpoch, 1, true);

        engine.Upsert("id-1", "shared.json", fp, 1, new TestRecord("id-1", "value")).Should().Be(IndexOperationResult.Applied);
        var result = engine.Upsert("id-2", "shared.json", fp, 1, new TestRecord("id-2", "value"));
        result.Should().Be(IndexOperationResult.BlockedByAnotherKey);
        engine.CurrentFiles.ContainsKey("id-2").Should().BeFalse();
    }

    [Fact]
    public async Task DeleteFile_WhenFileBelongsToAnotherKey_ReturnsBlockedAndKeepsOriginalOwner()
    {
        await using var engine = await CreateNoProjectionEngineAsync();
        var fp = new FileFingerprint(DateTime.UnixEpoch, 1, true);

        engine.Upsert("id-1", "shared.json", fp, 1, new TestRecord("id-1", "value")).Should().Be(IndexOperationResult.Applied);

        engine.DeleteFile("id-2", "shared.json").Should().Be(IndexOperationResult.BlockedByAnotherKey);
        engine.Files["shared.json"].RecordKey.Should().Be("id-1");
        engine.CurrentFiles.ContainsKey("id-2").Should().BeFalse();
    }

    [Fact]
    public async Task Delete_RemovesRecordAndAllItsFiles()
    {
        await using var engine = await CreateNoProjectionEngineAsync();
        engine.Upsert("id-1", "a.json", new(DateTime.UnixEpoch, 1, true), 1, new TestRecord("id-1", "value"));
        engine.Upsert("id-1", "b.json", new(DateTime.UnixEpoch, 2, true), 1, new TestRecord("id-1", "value"));
        engine.Delete("id-1");
        ShouldBeEmpty(engine);
    }

    [Fact]
    public async Task CommitReservedFileName_WhenReservedBySameKey_CommitsAndUpdatesCurrent()
    {
        await using var engine = await CreateNoProjectionEngineAsync();
        const string fileName = "alpha.json";
        engine.TryReserveFileName("id-1", fileName).Should().BeTrue();
        var fp = new FileFingerprint(new DateTime(2025, 01, 01, 0, 0, 1, DateTimeKind.Utc), 123, true);
        engine.CommitReservedFileName("id-1", fileName, fp, new("id-1", "value")).Should().BeTrue();
        engine.CurrentFiles["id-1"].FileName.Should().Be(fileName);
        engine.Files[fileName].SchemaVersion.Should().Be(1);
    }

    [Fact]
    public async Task Upsert_WhenNothingChanged_KeepsProjection()
    {
        await using var engine = await RecordScopedIndexEngine<string, TestRecord, string>.LoadAsync(
            _path,
            _stringCollection,
            _stringPersistence,
            cancellationToken: TestContext.Current.CancellationToken);

        var fingerprint = new FileFingerprint(DateTime.UnixEpoch, 10, true);
        engine.Upsert("id-1", "file-a.json", fingerprint, 1, new TestRecord("id-1", "first")).Should().Be(IndexOperationResult.Applied);
        engine.Upsert("id-1", "file-a.json", fingerprint, 1, new TestRecord("id-1", "second")).Should().Be(IndexOperationResult.NoChanges);

        engine.Files["file-a.json"].Projection.Should().Be("first");
    }

    [Fact]
    public async Task Upsert_SuccessfulUnversionedRead_ClearsIndexedSchemaVersion()
    {
        await using var engine = await CreateNoProjectionEngineAsync();
        var fingerprint = new FileFingerprint(DateTime.UnixEpoch, 10, true);
        var record = new TestRecord("id-1", "value");
        engine.Upsert("id-1", "file-a.json", fingerprint, 1, record)
            .Should().Be(IndexOperationResult.Applied);

        engine.Upsert("id-1", "file-a.json", fingerprint, null, record)
            .Should().Be(IndexOperationResult.Applied);

        engine.Files["file-a.json"].SchemaVersion.Should().BeNull();
    }

    [Fact]
    public async Task UpdateError_WhenCommittedFileBecomesErrorInfo_KeepsLastProjection()
    {
        await using var engine = await RecordScopedIndexEngine<string, TestRecord, string>.LoadAsync(
            _path,
            _stringCollection,
            _stringPersistence,
            cancellationToken: TestContext.Current.CancellationToken);

        var fingerprint = new FileFingerprint(DateTime.UnixEpoch, 10, true);
        var errorInfo = FileErrorInfo.Create(
            FileErrorReason.Unavailable,
            FileErrorPersistence.Persistent,
            new IOException("locked"));

        engine.Upsert("id-1", "file-a.json", fingerprint, 1, new TestRecord("id-1", "first")).Should().Be(IndexOperationResult.Applied);
        engine.UpdateError("id-1", "file-a.json", fingerprint, errorInfo).Should().Be(IndexOperationResult.Applied);

        engine.Files["file-a.json"].Projection.Should().Be("first"); 
        
        var currentFile = engine.CurrentFiles["id-1"];

        currentFile.Projection.Should().Be("first");
        currentFile.ErrorInfo.Should().Be(errorInfo);
        currentFile.SchemaVersion.Should().Be(1);
    }

    [Fact]
    public async Task LoadFileAsync_WhenProjectionExists_RehydratesProjectionAndCurrentIndex()
    {
        var dto = new IndexDto([
            new RecordDto(
                JsonSerializer.SerializeToUtf8Bytes("id-1", TestsJsonContext.Default.String),
                new Dictionary<string, FileDto>
                {
                    ["user.json"] = new(
                        JsonSerializer.SerializeToUtf8Bytes("Harry Potter", TestsJsonContext.Default.String),
                        new FileFingerprint(DateTime.UnixEpoch, 1, true),
                        SchemaVersion: 1)
                })
        ], ProjectionVersion: 0);

        await File.WriteAllTextAsync(_path, JsonSerializer.Serialize(dto), TestContext.Current.CancellationToken);
        await using var engine = await RecordScopedIndexEngine<string, TestRecord, string>.LoadAsync(
            _path,
            _stringCollection,
            _stringPersistence,
            cancellationToken: TestContext.Current.CancellationToken);

        engine.CurrentFiles["id-1"].Projection.Should().Be("Harry Potter");
        engine.Files["user.json"].Projection.Should().Be("Harry Potter");
        engine.Files["user.json"].Status.Should().Be(FileIndexStatus.Committed);
        engine.Files["user.json"].ErrorInfo.Should().BeNull();
        engine.Files["user.json"].SchemaVersion.Should().Be(1);
    }

    [Fact]
    public async Task LoadFileAsync_WhenFileErrorInfoExists_RehydratesStatusAndErrorInfo()
    {
        var errorInfo = new FileErrorInfo(
            FileErrorReason.Unavailable,
            FileErrorPersistence.Persistent,
            typeof(UnauthorizedAccessException).FullName!,
            "access denied",
            unchecked((int)0x80070005));
        var fingerprint = new FileFingerprint(DateTime.UnixEpoch, 1, true);
        var state = new CollectionIndexState<string, string>(StringComparer.Ordinal);
        var record = new RecordIndexState<string, string> { Key = "id-1" };
        var file = new FileIndexState<string, string>
        {
            RecordKey = record.Key,
            FileName = "user.json",
            Status = FileIndexStatus.Committed,
            ErrorInfo = errorInfo,
            Projection = default!,
            Fingerprint = fingerprint,
            SchemaVersion = 1
        };
        state.Records["id-1"] = record;
        state.Links["user.json"] = new RecordFileLink<string, string> { Record = record, File = file };
        record.SetFile(file);

        await File.WriteAllBytesAsync(_path, _stringPersistence.SerializeToBytes(state), TestContext.Current.CancellationToken);
        await using var engine = await RecordScopedIndexEngine<string, TestRecord, string>.LoadAsync(
            _path,
            _stringCollection,
            _stringPersistence,
            cancellationToken: TestContext.Current.CancellationToken);

        engine.Files["user.json"].Status.Should().Be(FileIndexStatus.Committed);
        engine.Files["user.json"].ErrorInfo.Should().Be(errorInfo);
        engine.Files["user.json"].SchemaVersion.Should().Be(1);
        engine.CurrentFiles["id-1"].FileName.Should().Be("user.json");
        engine.CurrentFiles["id-1"].ErrorInfo.Should().Be(errorInfo);
    }

    [Fact]
    public async Task LoadFileAsync_WhenFileIsNotInFormatOfItsSchemaVersion_LeavesFileOut()
    {
        var recordStore = TestCollectionContext.CreateRecordStore<string, TestRecord>(
            _stringCollection.Schema,
            new FileStore());
        var persistence = TestCollectionContext.CreateJsonIndexPersistence(
            TestsJsonContext.Default.String,
            TestsJsonContext.Default.String,
            StringComparer.Ordinal,
            recordStore.IsInSchemaVersionFormat);
        var fingerprint = new FileFingerprint(DateTime.UnixEpoch, 1, true);
        var projection = JsonSerializer.SerializeToUtf8Bytes("value", TestsJsonContext.Default.String);
        var dto = new IndexDto([
            new RecordDto(
                JsonSerializer.SerializeToUtf8Bytes("id-1", TestsJsonContext.Default.String),
                new Dictionary<string, FileDto>
                {
                    ["id-1.json"] = new(projection, fingerprint, SchemaVersion: 1),
                    ["id-1.alt"] = new(projection, fingerprint, SchemaVersion: 1)
                }),
            new RecordDto(
                JsonSerializer.SerializeToUtf8Bytes("id-2", TestsJsonContext.Default.String),
                new Dictionary<string, FileDto>
                {
                    ["id-2.json"] = new(projection, fingerprint, SchemaVersion: null)
                })
        ], ProjectionVersion: 0);

        await File.WriteAllTextAsync(_path, JsonSerializer.Serialize(dto), TestContext.Current.CancellationToken);
        await using var engine = await RecordScopedIndexEngine<string, TestRecord, string>.LoadAsync(
            _path,
            _stringCollection,
            persistence,
            cancellationToken: TestContext.Current.CancellationToken);

        engine.Files.Keys.Should().BeEquivalentTo(["id-1.json"]);
        engine.CurrentFiles.Keys.Should().BeEquivalentTo(["id-1"]);
        GetRecord(engine, "id-1").Files.Keys.Should().BeEquivalentTo(["id-1.json"]);
    }

    [Fact]
    public async Task FlushAsync_WhenIndexIsEmptyAndNotLoaded_SavesIndex()
    {
        await using (var engine = await CreateNoProjectionEngineAsync())
        {
            engine.IsLoaded.Should().BeFalse();
            await engine.FlushAsync(TestContext.Current.CancellationToken);
        }

        await using var reloadedEngine = await CreateNoProjectionEngineAsync();
        reloadedEngine.IsLoaded.Should().BeTrue();
    }

    private Task<RecordScopedIndexEngine<string, TestRecord, NoProjection>> CreateNoProjectionEngineAsync() =>
        RecordScopedIndexEngine<string, TestRecord, NoProjection>.LoadAsync(
            _path,
            _noProjectionCollection,
            _noProjectionPersistence);

    private static void ShouldMatchSnapshot(RecordScopedIndexEngine<string, TestRecord, NoProjection> engine, IndexSnapshot expected) =>
        Snapshot(engine).Should().BeEquivalentTo(expected, o => o.WithStrictOrdering());

    private static void ShouldBeEmpty(RecordScopedIndexEngine<string, TestRecord, NoProjection> engine) =>
        Snapshot(engine).Should().BeEquivalentTo(new IndexSnapshot([], []), o => o.WithStrictOrdering());

    private static IndexSnapshot Snapshot(RecordScopedIndexEngine<string, TestRecord, NoProjection> engine)
    {
        var records = engine.CurrentFiles
            .OrderBy(static kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new RecordSnapshot(
                kv.Key,
                kv.Value.RecordKey,
                kv.Value.FileName,
                GetRecord(engine, kv.Key).Files.OrderBy(static f => f.Key, StringComparer.Ordinal)
                    .Select(static f => new FileSnapshot(f.Key, f.Value.RecordKey, f.Value.Status, f.Value.Fingerprint))
                    .ToArray()))
            .ToArray();

        var files = engine.Files
            .OrderBy(static kv => kv.Key, StringComparer.Ordinal)
            .Select(static kv => new FileSnapshot(kv.Key, kv.Value.RecordKey, kv.Value.Status, kv.Value.Fingerprint))
            .ToArray();

        return new(records, files);
    }

    private static IReadOnlyRecordIndexState<string, TProjection> GetRecord<TProjection>(
        RecordScopedIndexEngine<string, TestRecord, TProjection> engine,
        string key)
    {
        engine.TryGetRecord(key, out var record).Should().BeTrue();
        return record!;
    }

    private sealed record IndexSnapshot(RecordSnapshot[] Records, FileSnapshot[] Files);
    private sealed record RecordSnapshot(string Key, string RecordKey, string CurrentFileName, FileSnapshot[] Files);
    private sealed record FileSnapshot(string FileName, string? OwnerKey, FileIndexStatus Status, FileFingerprint Fingerprint);
}
