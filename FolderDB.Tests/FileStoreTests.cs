using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.FileStorage;

namespace FolderDB.Tests;

public class FileStoreTests
{
    [Fact]
    public async Task ReadAsync_WhenReadActionThrows_ReturnsAccessSuccessWithOperationFailure()
    {
        var rootPath = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(rootPath, "record.json");
            await File.WriteAllTextAsync(path, "{}", TestContext.Current.CancellationToken);
            var store = new FileStore();

            var result = await store.ReadAsync<string>(
                path,
                _ => throw new InvalidOperationException("boom"),
                CancellationToken.None);

            Assert.True(result.IsFileAccessSuccessful);
            Assert.False(result.IsSuccess);
            Assert.True(result.Fingerprint?.Exists);
            var exception = Assert.IsType<InvalidOperationException>(result.Error?.Exception);
            Assert.Equal("boom", exception.Message);
        }
        finally
        {
            TryDeleteDirectory(rootPath);
        }
    }

    [Fact]
    public async Task WriteAsync_WhenWriteActionThrows_ReturnsAccessSuccessWithOperationFailureAndDeletesTemporaryFile()
    {
        var rootPath = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(rootPath, "record.json");
            var store = new FileStore();

            var result = await store.WriteAsync(
                path,
                async stream =>
                {
                    await stream.WriteAsync(new byte[] { 1, 2, 3 }, CancellationToken.None);
                    throw new InvalidOperationException("boom");
                },
                CancellationToken.None);

            Assert.True(result.IsFileAccessSuccessful);
            Assert.Equal(FileErrorReason.Invalid, result.Error?.Reason);
            Assert.Equal(FileErrorPersistence.Persistent, result.Error?.Persistence);
            Assert.False(result.IsSuccess);
            Assert.Null(result.Fingerprint);
            var exception = Assert.IsType<InvalidOperationException>(result.Error?.Exception);
            Assert.Equal("boom", exception.Message);
            Assert.False(File.Exists(path));
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally
        {
            TryDeleteDirectory(rootPath);
        }
    }

    // Windows reports a replace blocked by an open handle as access denied, the same as a persistent cause.
    [Fact]
    public async Task WriteAsync_OnWindows_WhenTargetIsHeldOpen_ReturnsTransientError()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows reports this case as access denied.");

        var rootPath = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(rootPath, "record.json");
            await File.WriteAllTextAsync(path, "held", TestContext.Current.CancellationToken);
            var store = new FileStore();

            FileWriteResult result;
            await using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                result = await store.WriteAsync(path, stream => stream.WriteAsync(new byte[] { 1 }).AsTask(), CancellationToken.None);
            }

            Assert.Equal(FileErrorPersistence.Transient, result.Error?.Persistence);
            Assert.IsType<UnauthorizedAccessException>(result.Error?.Exception);
            Assert.Equal("held", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            TryDeleteDirectory(rootPath);
        }
    }

    [Fact]
    public async Task WriteAsync_OnWindows_WhenTargetIsReadOnly_ReturnsPersistentError()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows reports this case as access denied.");

        var rootPath = Directory.CreateTempSubdirectory().FullName;
        var path = Path.Combine(rootPath, "record.json");
        try
        {
            await File.WriteAllTextAsync(path, "read-only", TestContext.Current.CancellationToken);
            File.SetAttributes(path, FileAttributes.ReadOnly);
            var store = new FileStore();

            var result = await store.WriteAsync(path, stream => stream.WriteAsync(new byte[] { 1 }).AsTask(), CancellationToken.None);

            Assert.Equal(FileErrorPersistence.Persistent, result.Error?.Persistence);
            Assert.IsType<UnauthorizedAccessException>(result.Error?.Exception);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
            TryDeleteDirectory(rootPath);
        }
    }

    [Fact]
    public async Task WriteAsync_OnWindows_WhenTargetIsDirectory_ReturnsPersistentError()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows reports this case as access denied.");

        var rootPath = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(rootPath, "record.json");
            Directory.CreateDirectory(path);
            var store = new FileStore();

            var result = await store.WriteAsync(path, stream => stream.WriteAsync(new byte[] { 1 }).AsTask(), CancellationToken.None);

            Assert.Equal(FileErrorPersistence.Persistent, result.Error?.Persistence);
            Assert.IsType<UnauthorizedAccessException>(result.Error?.Exception);
        }
        finally
        {
            TryDeleteDirectory(rootPath);
        }
    }

    [Fact]
    public async Task TryCreateAsync_WhenPathIsTaken_KeepsTakenFileAndCreatesUnderNextPath()
    {
        var rootPath = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var takenPath = Path.Combine(rootPath, "taken.json");
            var freePath = Path.Combine(rootPath, "free.json");
            await File.WriteAllTextAsync(takenPath, "taken", TestContext.Current.CancellationToken);
            var store = new FileStore();
            var writes = 0;

            using (var creator = store.BeginCreate(rootPath, async stream =>
            {
                writes++;
                await stream.WriteAsync(new byte[] { 1, 2, 3 });
            }))
            {
                var takenResult = await creator.TryCreateAsync("taken.json", TestContext.Current.CancellationToken);
                var createdResult = await creator.TryCreateAsync("free.json", TestContext.Current.CancellationToken);

                Assert.Equal(new FileCreateResult(null), takenResult);
                Assert.True(createdResult.IsCreated);
            }

            Assert.Equal(1, writes);
            Assert.Equal("taken", await File.ReadAllTextAsync(takenPath, TestContext.Current.CancellationToken));
            Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(freePath, TestContext.Current.CancellationToken));
            Assert.Equal(2, Directory.GetFiles(rootPath).Length);
        }
        finally
        {
            TryDeleteDirectory(rootPath);
        }
    }

    [Fact]
    public async Task TryCreateAsync_WhenDirectoryWasDeletedAfterTemporaryFile_ReturnsTransientErrorAndRewritesOnRetry()
    {
        var rootPath = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var directoryPath = Path.Combine(rootPath, "collection");
            Directory.CreateDirectory(directoryPath);
            await File.WriteAllTextAsync(Path.Combine(directoryPath, "taken.json"), "taken", TestContext.Current.CancellationToken);
            var store = new FileStore();
            var writes = 0;

            using (var creator = store.BeginCreate(directoryPath, async stream =>
            {
                writes++;
                await stream.WriteAsync(new byte[] { 1, 2, 3 });
            }))
            {
                await creator.TryCreateAsync("taken.json", TestContext.Current.CancellationToken);
                Directory.Delete(directoryPath, recursive: true);

                var failedResult = await creator.TryCreateAsync("free.json", TestContext.Current.CancellationToken);
                var createdResult = await creator.TryCreateAsync("free.json", TestContext.Current.CancellationToken);

                Assert.Equal(FileErrorPersistence.Transient, failedResult.Error?.Persistence);
                Assert.True(createdResult.IsCreated);
            }

            Assert.Equal(2, writes);
            Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(Path.Combine(directoryPath, "free.json"), TestContext.Current.CancellationToken));
            Assert.Single(Directory.GetFiles(directoryPath));
        }
        finally
        {
            TryDeleteDirectory(rootPath);
        }
    }

    [Fact]
    public async Task Dispose_WhenNoPathWasFree_DeletesTemporaryFile()
    {
        var rootPath = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var takenPath = Path.Combine(rootPath, "taken.json");
            await File.WriteAllTextAsync(takenPath, "taken", TestContext.Current.CancellationToken);
            var store = new FileStore();

            using (var creator = store.BeginCreate(rootPath, _ => Task.CompletedTask))
            {
                await creator.TryCreateAsync("taken.json", TestContext.Current.CancellationToken);
            }

            Assert.Equal([takenPath], Directory.GetFiles(rootPath));
        }
        finally
        {
            TryDeleteDirectory(rootPath);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }
}
