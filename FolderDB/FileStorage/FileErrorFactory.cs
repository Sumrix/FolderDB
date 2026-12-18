using System;
using System.IO;
using Microsoft.Extensions.Logging;

namespace FolderDB.FileStorage;

// Turns exceptions of file system calls into FileError values and logs them.
internal class FileErrorFactory(ILogger logger)
{
    public FileError ToError(Exception ex, string path, string operation, FileErrorPersistence persistence)
    {
        if (persistence == FileErrorPersistence.Transient)
        {
            logger.LogWarning(ex, "{Operation} transient failure: path=\"{Path}\"", operation, path);
        }
        else
        {
            logger.LogError(ex, "{Operation} failed: path=\"{Path}\"", operation, path);
        }

        return new FileError(FileErrorReason.Unavailable, persistence, ex);
    }

    public FileError ToError(Exception ex, string path, string operation)
    {
        var persistence = ex is IOException ioEx && IoErrorCodes.IsTransient(ioEx)
            ? FileErrorPersistence.Transient
            : FileErrorPersistence.Persistent;
        return ToError(ex, path, operation, persistence);
    }

    public FileError ToReplaceError(UnauthorizedAccessException ex, string path, string operation)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (FileNotFoundException)
        {
            return ToError(ex, path, operation, FileErrorPersistence.Transient);
        }

        if ((attributes & (FileAttributes.Directory | FileAttributes.ReadOnly)) != 0)
        {
            return ToError(ex, path, operation, FileErrorPersistence.Persistent);
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        catch (IOException probeEx) when (IoErrorCodes.IsTransient(probeEx))
        {
            return ToError(ex, path, operation, FileErrorPersistence.Transient);
        }
        catch (Exception)
        {
            return ToError(ex, path, operation, FileErrorPersistence.Persistent);
        }

        return ToError(ex, path, operation, FileErrorPersistence.Transient);
    }
}
