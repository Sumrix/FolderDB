using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.Infrastructure.Logging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FolderDB.FileStorage;

/// <summary>
/// Provides the default implementation of <see cref="IFileStore"/>.
/// </summary>
/// <param name="logger">The logger for file operations. Nothing is logged when this is <see langword="null"/>.</param>
public sealed class FileStore(ILogger<FileStore>? logger = null) : IFileStore
{
    /// <summary>
    /// Represents the extension of temporary files.
    /// </summary>
    /// <remarks>
    /// A codec cannot use this extension, so temporary files are never read as records.
    /// </remarks>
    public const string TempFileExtension = ".tmp";

    private readonly ILogger<FileStore> _logger = logger ?? NullLogger<FileStore>.Instance;

    private readonly FileErrorFactory _errors = new(logger ?? NullLogger<FileStore>.Instance);

    /// <inheritdoc/>
    public async Task<FileReadResult<T>> ReadAsync<T>(string path, Func<Stream, Task<T>> parseAction, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var _ = _logger.BeginMethodScope();
        try
        {
            await using var fs = CreateReadStream(path);
            cancellationToken.ThrowIfCancellationRequested();

            T? result;
            FileError? error = null;
            try
            {
                result = await parseAction(fs);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                result = default;
                error = new FileError(FileErrorReason.Invalid, FileErrorPersistence.Persistent, e);
                _logger.LogWarning(e, "File parsing failed: path=\"{Path}\"", path);
            }

            var fingerprint = GetFileFingerprint(fs);
            return new FileReadResult<T>(result, fingerprint, error);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new FileReadResult<T>(
                default,
                new FileFingerprint(null, null, Exists: false));
        }
        catch (Exception ex)
        {
            var fingerprintResult = GetFileFingerprint(path);
            var fingerprint = fingerprintResult.Fingerprint;

            if (fingerprint != null && !fingerprint.Value.Exists)
            {
                return new FileReadResult<T>(default, fingerprint.Value);
            }

            return new FileReadResult<T>(default, fingerprint, _errors.ToError(ex, path, "Read"));
        }
    }

    /// <inheritdoc/>
    public async Task<FileWriteResult> WriteAsync(string path, Func<Stream, Task> writeAction, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var _ = _logger.BeginMethodScope();

        var tempPath = path + TempFileExtension;
        try
        {
            var tempResult = await WriteTempFileAsync(tempPath, writeAction, cancellationToken);
            if (!tempResult.IsSuccess)
            {
                return tempResult;
            }

            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                File.Move(tempPath, path, overwrite: true);
            }
            catch (UnauthorizedAccessException ex) when (OperatingSystem.IsWindows())
            {
                return new FileWriteResult(null, _errors.ToReplaceError(ex, path, "Write"));
            }

            return tempResult;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        // The directory or the temporary file was deleted during the write; a retry recreates both.
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new FileWriteResult(null, _errors.ToError(ex, path, "Write", FileErrorPersistence.Transient));
        }
        catch (Exception ex)
        {
            return new FileWriteResult(null, _errors.ToError(ex, path, "Write"));
        }
        finally
        {
            DeleteTempFile(tempPath);
        }
    }

    /// <inheritdoc/>
    public IFileCreator BeginCreate(string directoryPath, Func<Stream, Task> writeAction)
    {
        return new FileCreator(this, _errors, directoryPath, writeAction, _logger);
    }

    // Leaves file system exceptions to the caller, which classifies them with FileErrorFactory.
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    internal async Task<FileWriteResult> WriteTempFileAsync(
        string tempPath,
        Func<Stream, Task> writeAction,
        CancellationToken cancellationToken)
    {
        var directoryPath = Path.GetDirectoryName(tempPath);
        if (!string.IsNullOrEmpty(directoryPath))
        {
            Directory.CreateDirectory(directoryPath);
        }

        await using (var fs = CreateWriteStream(tempPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await writeAction(fs);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Write action failed: tempPath=\"{TempPath}\"", tempPath);
                return new FileWriteResult(
                    null,
                    new FileError(FileErrorReason.Invalid, FileErrorPersistence.Persistent, ex));
            }
        }

        var fingerprintResult = GetFileFingerprint(tempPath);
        return fingerprintResult.IsSuccess
            ? new FileWriteResult(fingerprintResult.Fingerprint)
            : new FileWriteResult(null, fingerprintResult.Error);
    }

    internal void DeleteTempFile(string tempPath)
    {
        try
        {
            File.Delete(tempPath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Temporary file cleanup failed: tempPath=\"{TempPath}\"", tempPath);
        }
    }

    /// <inheritdoc/>
    public Task<FileDeleteResult> DeleteAsync(string path, CancellationToken cancellationToken)
    {
        using var _ = _logger.BeginMethodScope();

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            File.Delete(path);
            return Task.FromResult(new FileDeleteResult());
        }
        catch (DirectoryNotFoundException)
        {
            return Task.FromResult(new FileDeleteResult());
        }
        catch (Exception ex)
        {
            return Task.FromResult(new FileDeleteResult(_errors.ToError(ex, path, "Delete")));
        }
    }

    /// <inheritdoc/>
    public FileFingerprintResult GetFileFingerprint(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return new FileFingerprintResult(new FileFingerprint(info.LastWriteTimeUtc, info.Length, true));
        }
        // DirectoryNotFoundException cannot happen
        catch (FileNotFoundException)
        {
            return new FileFingerprintResult(new FileFingerprint(null, null, false));
        }
        catch (Exception ex)
        {
            return new FileFingerprintResult(
                null,
                _errors.ToError(ex, path, "Fingerprint", FileErrorPersistence.Persistent));
        }
    }

    private static FileFingerprint GetFileFingerprint(FileStream fs)
    {
        return new FileFingerprint(
            File.GetLastWriteTimeUtc(fs.SafeFileHandle),
            fs.Length,
            true);
    }

    private static FileStream CreateWriteStream(string path)
    {
        return new FileStream(
            path,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 64 * 1024,
            useAsync: true);
    }

    private static FileStream CreateReadStream(string path)
    {
        // Buffer size measurements: benchmarks/ReadBufferBenchmark/README.md.
        return new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete,
            bufferSize: OperatingSystem.IsWindows() ? 4096 : 0,
            useAsync: true);
    }
}
