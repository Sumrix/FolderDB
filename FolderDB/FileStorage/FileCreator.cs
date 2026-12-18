using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.Infrastructure.Logging;
using Microsoft.Extensions.Logging;

namespace FolderDB.FileStorage;

internal class FileCreator(
    FileStore store,
    FileErrorFactory errors,
    string directoryPath,
    Func<Stream, Task> writeAction,
    ILogger logger) : IFileCreator
{
    private string? _tempPath;
    private FileFingerprint? _fingerprint;
    private bool _isCreated;

    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public async Task<FileCreateResult> TryCreateAsync(string path, CancellationToken cancellationToken)
    {
        if (_isCreated)
        {
            throw new InvalidOperationException("The creator has already created the file.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        using var _ = logger.BeginMethodScope();

        var fullPath = directoryPath + Path.DirectorySeparatorChar + path;
        try
        {
            if (_fingerprint is null)
            {
                _tempPath ??= directoryPath +
                    Path.DirectorySeparatorChar +
                    Path.GetRandomFileName() +
                    FileStore.TempFileExtension;
                var tempResult = await store.WriteTempFileAsync(_tempPath, writeAction, cancellationToken);
                _fingerprint = tempResult.Fingerprint;
                if (!tempResult.IsSuccess)
                {
                    return new FileCreateResult(null, tempResult.Error);
                }
            }

            if (!TryMoveTempFile(fullPath))
            {
                return new FileCreateResult(null);
            }

            _isCreated = true;
            return new FileCreateResult(_fingerprint);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // The temporary file or its directory was deleted; the next attempt writes the temporary file again.
            _fingerprint = null;
            return new FileCreateResult(null, errors.ToError(ex, fullPath, "Create", FileErrorPersistence.Transient));
        }
        catch (Exception ex)
        {
            return new FileCreateResult(null, errors.ToError(ex, fullPath, "Create"));
        }
    }

    public void Dispose()
    {
        if (_tempPath is not null)
        {
            store.DeleteTempFile(_tempPath);
            _tempPath = null;
        }
    }

    private bool TryMoveTempFile(string path)
    {
        try
        {
            File.Move(_tempPath!, path, overwrite: false);
            _tempPath = null;
            return true;
        }
        catch (IOException ex) when (IoErrorCodes.IsAlreadyExists(ex))
        {
            logger.LogTrace("Create skipped taken path: path=\"{Path}\"", path);
            return false;
        }
    }
}
