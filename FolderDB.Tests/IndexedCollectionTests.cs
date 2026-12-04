using System;
using System.IO;
using System.Threading.Tasks;
using FolderDB.Codecs;
using FolderDB.Runtime;
using FolderDB.Tests.TestSupport;

namespace FolderDB.Tests;

public sealed class IndexedCollectionTests
{
    private const int _testTimeoutMs = 10_000;

    [Fact]
    public async Task Files_WhenRecordWritten_ExposesDetailedIndexState()
    {
        var rootPath = Directory.CreateTempSubdirectory().FullName;

        try
        {
            await using var store = await FolderStore.OpenAsync(rootPath, [CreateCollectionDefinition()], cancellationToken: TestContext.Current.CancellationToken);
            var collection = store.Collection<string, PlainTestRecord, NoProjection>();

            await collection.TryUpsertAsync(new PlainTestRecord("id-1", "value-1"), TestContext.Current.CancellationToken);

            var file = Assert.Single(collection.Files).Value;
            Assert.Null(file.ErrorInfo);
            Assert.NotNull(file.FileName);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact(Timeout = _testTimeoutMs)]
    public async Task Files_WhenProjectionVersionChanged_RecalculatesProjections()
    {
        var before = CreateIndexedCollectionDefinition(record => record, projectionVersion: 0);
        var after = CreateIndexedCollectionDefinition(record => record with { Value = "changed" }, projectionVersion: 1);

        await AssertProjectionAfterReopenAsync(before, after, new PlainTestRecord("id-1", "changed"));
    }

    [Fact(Timeout = _testTimeoutMs)]
    public async Task Files_WhenCollectionWasNotIndexed_CalculatesProjections()
    {
        var before = CreateCollectionDefinition();
        var after = CreateIndexedCollectionDefinition(record => record, projectionVersion: 0);

        await AssertProjectionAfterReopenAsync(before, after, new PlainTestRecord("id-1", "value-1"));
    }

    private static async Task AssertProjectionAfterReopenAsync(
        ICollectionDefinition before,
        ICollectionDefinition after,
        PlainTestRecord expectedProjection)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var rootPath = Directory.CreateTempSubdirectory().FullName;

        try
        {
            await using (var store = await FolderStore.OpenAsync(rootPath, [before], cancellationToken: cancellationToken))
            {
                await store.Collection<string, PlainTestRecord>().UpsertAsync(new PlainTestRecord("id-1", "value-1"), cancellationToken);
                await store.FlushIndexAsync(cancellationToken);
            }

            await using (var store = await FolderStore.OpenAsync(rootPath, [after], cancellationToken: cancellationToken))
            {
                var files = store.Collection<string, PlainTestRecord, PlainTestRecord>().Files;

                // The directory is rescanned in the background after opening.
                while (!files.TryGetValue("id-1", out var file) || file.Projection != expectedProjection)
                {
                    await Task.Delay(10, cancellationToken);
                }
            }
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    private static CollectionDefinition<string, PlainTestRecord, PlainTestRecord> CreateIndexedCollectionDefinition(
        Func<PlainTestRecord, PlainTestRecord> projection,
        int projectionVersion)
    {
        return new CollectionDefinition<string, PlainTestRecord, PlainTestRecord>(
            RecordSchema.WithoutVersioning(
                JsonCodec.CreateFormat(TestsJsonContext.Default.PlainTestRecord)),
            TestsJsonContext.Default.String,
            TestsJsonContext.Default.PlainTestRecord)
        {
            Key = record => record.Id,
            Projection = projection,
            ProjectionVersion = projectionVersion
        };
    }

    private static CollectionDefinition<string, PlainTestRecord> CreateCollectionDefinition()
    {
        return new CollectionDefinition<string, PlainTestRecord>(
            RecordSchema.WithoutVersioning(
                JsonCodec.CreateFormat(TestsJsonContext.Default.PlainTestRecord)),
            TestsJsonContext.Default.String)
        {
            Key = record => record.Id
        };
    }
}
