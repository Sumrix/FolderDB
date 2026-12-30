using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using FolderDB.Tests.TestSupport;

namespace FolderDB.Tests;

public class DirectoryReconcilerTests
{
    [Fact]
    public async Task RequestDirectoryReconcile_WhenCollectionDirectoryMissing_ClearsIndex()
    {
        await using var harness = await ReconcilerHarness.CreateAsync();
        var filePath = await harness.WriteRecordAsync("alpha.json", new("id-1", "value"));
        harness.RequestFileReconcile(filePath);
        await harness.RetryScheduler.RunAllAsync(TestContext.Current.CancellationToken);
        AssertNoRetry(harness);

        Directory.Delete(harness.CollectionPath, recursive: true);

        harness.RequestDirectoryReconcile();
        await harness.RetryScheduler.RunAllAsync(TestContext.Current.CancellationToken);
        AssertNoRetry(harness);

        using var scope = await harness.Index.EnterSharedScopeAsync(TestContext.Current.CancellationToken);
        Assert.Empty(scope.CurrentFiles);
        Assert.Empty(scope.Files);
    }

    [Fact]
    public async Task RequestDirectoryReconcile_WhenIndexedFileDeleted_RemovesDeletedFileFromIndex()
    {
        await using var harness = await ReconcilerHarness.CreateAsync();
        await harness.WriteRecordAsync("a.json", new("id-a", "one"));
        var bPath = await harness.WriteRecordAsync("b.json", new("id-b", "two"));

        harness.RequestDirectoryReconcile();
        await harness.RetryScheduler.RunAllAsync(TestContext.Current.CancellationToken);
        AssertNoRetry(harness);

        File.Delete(bPath);

        harness.RequestDirectoryReconcile();
        await harness.RetryScheduler.RunAllAsync(TestContext.Current.CancellationToken);
        AssertNoRetry(harness);

        using var scope = await harness.Index.EnterSharedScopeAsync(TestContext.Current.CancellationToken);
        Assert.Single(scope.CurrentFiles);
        Assert.Single(scope.Files);
        Assert.True(scope.CurrentFiles.ContainsKey("id-a"));
        Assert.True(scope.Files.ContainsKey("a.json"));
        Assert.False(scope.Files.ContainsKey("b.json"));
    }

    [Fact]
    public async Task RequestDirectoryReconcile_WhenDirectoryHasMixedFiles_BuildsIndexAndMigratesLegacy()
    {
        await using var harness = await ReconcilerHarness.CreateAsync();
        await harness.WriteRecordAsync("a.json", new("id-a", "one"));
        var legacyPath = await harness.WriteLegacyRecordAsync("legacy.json", new("id-legacy", "old"));
        await File.WriteAllTextAsync(Path.Combine(harness.CollectionPath, "broken.json"), "{ not json", TestContext.Current.CancellationToken);

        harness.RequestDirectoryReconcile();
        await harness.RetryScheduler.RunAllAsync(TestContext.Current.CancellationToken);
        AssertNoRetry(harness);

        using (var scope = await harness.Index.EnterSharedScopeAsync(TestContext.Current.CancellationToken))
        {
            Assert.Equal(2, scope.CurrentFiles.Count);
            Assert.Equal(2, scope.Files.Count);
            Assert.True(scope.CurrentFiles.ContainsKey("id-a"));
            Assert.True(scope.CurrentFiles.ContainsKey("id-legacy"));
            Assert.True(scope.Files.ContainsKey("a.json"));
            Assert.True(scope.Files.ContainsKey("legacy.json"));
            Assert.False(scope.Files.ContainsKey("broken.json"));
            Assert.Equal("migrated-old", scope.Files["legacy.json"].Projection);
        }

        var persistedLegacy = await File.ReadAllTextAsync(legacyPath, TestContext.Current.CancellationToken);
        var persistedLegacyRecord = JsonSerializer.Deserialize(persistedLegacy, TestsJsonContext.Default.TestRecord);
        Assert.Equal(new TestRecord("id-legacy", "migrated-old"), persistedLegacyRecord);
        Assert.DoesNotContain("LegacyValue", persistedLegacy, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RequestDirectoryReconcile_WhenTwoFilesShareSameKey_KeepsBothFilesAndSelectsLatestAsCurrent()
    {
        await using var harness = await ReconcilerHarness.CreateAsync();
        var aPath = await harness.WriteRecordAsync("a.json", new("shared-id", "one"));
        var bPath = await harness.WriteRecordAsync("b.json", new("shared-id", "two"));
        File.SetLastWriteTimeUtc(aPath, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(bPath, new DateTime(2024, 1, 1, 0, 0, 1, DateTimeKind.Utc));

        harness.RequestDirectoryReconcile();
        await harness.RetryScheduler.RunAllAsync(TestContext.Current.CancellationToken);
        AssertNoRetry(harness);

        using var scope = await harness.Index.EnterSharedScopeAsync(TestContext.Current.CancellationToken);
        Assert.Equal("shared-id", Assert.Single(scope.CurrentFiles).Key);
        using var recordScope = await scope.LockRecordAsync("shared-id", TestContext.Current.CancellationToken);
        Assert.True(recordScope.TryGetState(out var record));
        Assert.Equal(2, record.Files.Count);
        Assert.Equal("b.json", record.CurrentFile.FileName);
        Assert.True(scope.Files.ContainsKey("a.json"));
        Assert.True(scope.Files.ContainsKey("b.json"));
        Assert.Equal("two", record.CurrentFile.Projection);
    }

    private static void AssertNoRetry(ReconcilerHarness harness) => Assert.Equal(0, harness.RetryScheduler.PendingCount);
}
