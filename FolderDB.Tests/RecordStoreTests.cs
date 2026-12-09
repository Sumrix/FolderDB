using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using FolderDB.Codecs;
using FolderDB.FileStorage;
using FolderDB.Tests.TestSupport;

namespace FolderDB.Tests;

public sealed class RecordStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory().FullName;

    [Fact]
    public async Task ReadAsync_WithoutVersioningAndCustomCodecOptions_UsesCodecOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        };
        var store = TestCollectionContext.CreateRecordStore<string, SnakeCaseRecord>(
            RecordSchema.WithoutVersioning<SnakeCaseRecord>(),
            new FileStore(),
            new RecordCodecRegistry([new JsonCodec(options)]));
        var record = new SnakeCaseRecord("id-1", "value-1");
        var path = await WriteAsync("record.json", JsonSerializer.Serialize(record, options));

        var result = await store.ReadAsync(path, TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.SourceSchemaVersion);
        Assert.Null(result.Value.TargetSchemaVersion);
        Assert.Equal(record, result.Value.Record);
    }

    [Fact]
    public async Task ReadAsync_LegacyFile_ReturnsSourceAndTargetSchemaVersions()
    {
        var store = CreateVersionedStore(legacy => new TestRecord(legacy.Id, legacy.Value));
        var path = await WriteRecordAsync("record.json", new LegacyMigrationRecord("id-1", "value-1"), schemaVersion: 0);

        var result = await store.ReadAsync(path, TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.SourceSchemaVersion);
        Assert.Equal(1, result.Value.TargetSchemaVersion);
        Assert.Equal(new TestRecord("id-1", "value-1"), result.Value.Record);
    }

    [Fact]
    public async Task ReadAsync_FileWithoutSchemaVersion_UpgradesFromUnversionedVersion()
    {
        var store = CreateStoreStartingUnversioned();
        var path = await WriteRecordAsync("record.json", new LegacyMigrationRecord("id-1", "value-1"), schemaVersion: null);

        var result = await store.ReadAsync(path, TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.SourceSchemaVersion);
        Assert.Equal(1, result.Value.TargetSchemaVersion);
        Assert.Equal(new TestRecord("id-1", "value-1"), result.Value.Record);
    }

    [Fact]
    public async Task ReadAsync_FileWithoutSchemaVersionAndSchemaStartingWithNumber_ReturnsInvalidFileError()
    {
        var store = CreateVersionedStore(legacy => new TestRecord(legacy.Id, legacy.Value));
        var path = await WriteRecordAsync("record.json", new LegacyMigrationRecord("id-1", "value-1"), schemaVersion: null);

        var result = await store.ReadAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(FileErrorReason.Invalid, result.Error?.Reason);
        Assert.Contains("Unsupported schema version", result.Error!.Exception.Message);
    }

    [Fact]
    public async Task ReadAsync_UpgradeReturnsNull_ReturnsInvalidFileError()
    {
        var store = CreateVersionedStore(_ => null!);
        var path = await WriteRecordAsync("record.json", new LegacyMigrationRecord("id-1", "value-1"), schemaVersion: 0);

        var result = await store.ReadAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(FileErrorReason.Invalid, result.Error?.Reason);
        Assert.Contains("Upgrade returned null", result.Error!.Exception.Message);
    }

    [Fact]
    public async Task ReadAsync_UnsupportedSchemaVersion_ReturnsInvalidFileError()
    {
        var store = CreateVersionedStore(legacy => new TestRecord(legacy.Id, legacy.Value));
        var path = await WriteRecordAsync("record.json", new LegacyMigrationRecord("id-1", "value-1"), schemaVersion: 5);

        var result = await store.ReadAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(FileErrorReason.Invalid, result.Error?.Reason);
        Assert.Contains("Unsupported schema version", result.Error!.Exception.Message);
    }

    [Fact]
    public async Task ReadAsync_FileNotInSchemaVersionFormat_ReturnsInvalidFileError()
    {
        // Version 0 is in JSON and version 1 in the alternative format, so a version 0 record
        // in an .alt file has an extension of the collection, but not of its version.
        var store = TestCollectionContext.CreateRecordStore<string, TestRecord>(
            RecordSchema
                .StartWith<LegacyMigrationRecord>(0)
                .UpgradeTo(
                    1,
                    legacy => new TestRecord(legacy.Id, legacy.Value),
                    new AlternativeJsonFormat<TestRecord>(TestsJsonContext.Default.TestRecord))
                .Build(),
            new FileStore(),
            new RecordCodecRegistry([new JsonCodec(), new AlternativeJsonCodec()]));
        var path = await WriteRecordAsync("record.alt", new LegacyMigrationRecord("id-1", "value-1"), schemaVersion: 0);

        var result = await store.ReadAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(FileErrorReason.Invalid, result.Error?.Reason);
        Assert.Contains("does not match its schema version", result.Error!.Exception.Message);
    }

    [Fact]
    public async Task ReadAsync_ExtensionWithoutCodec_ReturnsInvalidFileError()
    {
        var store = CreateVersionedStore(legacy => new TestRecord(legacy.Id, legacy.Value));
        var path = await WriteRecordAsync("record.txt", new LegacyMigrationRecord("id-1", "value-1"), schemaVersion: 0);

        var result = await store.ReadAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(FileErrorReason.Invalid, result.Error?.Reason);
        Assert.Contains("No schema version uses the file extension", result.Error!.Exception.Message);
    }

    [Fact]
    public async Task ReadAsync_ExtensionOfCodecNotUsedByCollection_ReturnsInvalidFileError()
    {
        var store = TestCollectionContext.CreateRecordStore<string, TestRecord>(
            RecordSchema.WithoutVersioning<TestRecord>(),
            new FileStore(),
            new RecordCodecRegistry([new JsonCodec(), new AlternativeJsonCodec()]));
        var path = await WriteRecordAsync("record.alt", new TestRecord("id-1", "value"), schemaVersion: null);

        var result = await store.ReadAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(FileErrorReason.Invalid, result.Error?.Reason);
        Assert.Contains("No schema version uses the file extension", result.Error!.Exception.Message);
    }

    [Theory]
    [InlineData("record.json", 0, true)]
    [InlineData("record.JSON", 1, true)]
    [InlineData("record.alt", 1, false)]
    [InlineData("record.json", 5, false)]
    [InlineData("record.json", null, false)]
    public void IsInSchemaVersionFormat_Versioned_MatchesExtensionOfKnownVersionsOnly(string path, int? schemaVersion, bool expected)
    {
        var store = CreateVersionedStore(legacy => new TestRecord(legacy.Id, legacy.Value));

        Assert.Equal(expected, store.IsInSchemaVersionFormat(path, schemaVersion));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public void IsInSchemaVersionFormat_StartingUnversioned_MatchesExtensionOfKnownVersionsOnly(int? schemaVersion, bool expected)
    {
        var store = CreateStoreStartingUnversioned();

        Assert.Equal(expected, store.IsInSchemaVersionFormat("record.json", schemaVersion));
    }

    [Theory]
    [InlineData("record.alt", null, true)]
    [InlineData("record.alt", 3, true)]
    [InlineData("record.json", null, false)]
    public void IsInSchemaVersionFormat_WithoutVersioning_MatchesDefaultCodecExtension(string path, int? schemaVersion, bool expected)
    {
        var store = TestCollectionContext.CreateRecordStore<string, TestRecord>(
            RecordSchema.WithoutVersioning<TestRecord>(),
            new FileStore(),
            new RecordCodecRegistry([new AlternativeJsonCodec(), new JsonCodec()]));

        Assert.Equal(expected, store.IsInSchemaVersionFormat(path, schemaVersion));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch
        {
        }
    }

    private static RecordStore<string, TestRecord> CreateVersionedStore(Func<LegacyMigrationRecord, TestRecord> upgrade)
    {
        return TestCollectionContext.CreateRecordStore<string, TestRecord>(
            RecordSchema
                .StartWith<LegacyMigrationRecord>(0)
                .UpgradeTo(1, upgrade, JsonCodec.CreateFormat(TestsJsonContext.Default.TestRecord))
                .Build(),
            new FileStore());
    }

    private static RecordStore<string, TestRecord> CreateStoreStartingUnversioned()
    {
        return TestCollectionContext.CreateRecordStore<string, TestRecord>(
            RecordSchema
                .StartWith<LegacyMigrationRecord>(null)
                .UpgradeTo(
                    1,
                    legacy => new TestRecord(legacy.Id, legacy.Value),
                    JsonCodec.CreateFormat(TestsJsonContext.Default.TestRecord))
                .Build(),
            new FileStore());
    }

    private async Task<string> WriteAsync(string fileName, string content)
    {
        var path = Path.Combine(_directory, fileName);
        await File.WriteAllTextAsync(path, content, TestContext.Current.CancellationToken);
        return path;
    }

    private Task<string> WriteRecordAsync<T>(string fileName, T record, int? schemaVersion)
        => TestFiles.WriteAsync(Path.Combine(_directory, fileName), record, schemaVersion);

    private sealed record SnakeCaseRecord(string Id, string DisplayValue);

    private sealed record LegacyMigrationRecord(string Id, string Value);
}
