using System;
using System.IO;

namespace FolderDB.FileStorage;

/// <summary>
/// Provides a heuristic classification of I/O errors based on observed platform-specific error codes.
/// The result is not a reliable truth about the underlying failure and should be treated as an observation.
/// </summary>
internal static class IoErrorCodes
{
    // Windows HRESULT_FROM_WIN32
    private const int HR_SHARING_VIOLATION = unchecked((int)0x80070020);
    private const int HR_LOCK_VIOLATION = unchecked((int)0x80070021);
    private const int HR_SHARING_BUFFER_EXCEEDED = unchecked((int)0x80070024);
    private const int HR_ALREADY_EXISTS = unchecked((int)0x800700B7);

    // On Unix, IOException.HResult is the raw errno of the platform, and some numbers differ between Linux and macOS.
    private const int UNIX_EEXIST = 17;

    private const int LINUX_EAGAIN = 11;
    private const int LINUX_ESTALE = 116;

    private const int MACOS_EAGAIN = 35;
    private const int MACOS_ESTALE = 70;

    // Observed means seen in a diagnostics run on Windows 11, Ubuntu 22.04 and macOS 12 with .NET 10:
    // each scenario holds a file the way another process would and records the error of every file
    // operation FolderDB uses.
    //
    // Observed as transient:
    // - Windows SHARING_VIOLATION: every FileShare conflict, including a byte-range lock on a handle
    //   that conflicts with the operation.
    // - Windows LOCK_VIOLATION: a read or write of a range locked by a handle that does not conflict
    //   with the operation.
    // - Linux and macOS EAGAIN (EWOULDBLOCK): every FileShare conflict. The number differs between them.
    //
    // Kept without observation:
    // - Windows SHARING_BUFFER_EXCEEDED: an SMB server runs out of room for sharing locks, which frees
    //   up as other clients close their files.
    // - ESTALE: a network file system reports it when another client replaces a file under an open
    //   handle, which FolderDB's own atomic replace does; a retry opens the new file.
    //
    // Left out on purpose:
    // - EINTR: System.Native retries every file call it interrupts (pal_io.c, runtime v10.0.16),
    //   so it does not reach managed code.
    // - EBUSY: a busy mount point or device, which does not free up within a retry.
    // - ETXTBSY: a write to a running executable, which lasts as long as the program runs.
    /// <summary>
    /// Determines whether the observed I/O error looks transient on the current platform.
    /// The result is heuristic and should not be treated as a guaranteed property of the failure.
    /// </summary>
    public static bool IsTransient(IOException ex)
    {
        if (OperatingSystem.IsWindows())
            return ex.HResult is HR_SHARING_VIOLATION or HR_LOCK_VIOLATION or HR_SHARING_BUFFER_EXCEEDED;

        if (OperatingSystem.IsMacOS())
            return ex.HResult is MACOS_EAGAIN or MACOS_ESTALE;

        // Linux
        return ex.HResult is LINUX_EAGAIN or LINUX_ESTALE;
    }

    /// <summary>
    /// Determines whether the observed I/O error reports that the target file already exists.
    /// </summary>
    public static bool IsAlreadyExists(IOException ex)
    {
        if (OperatingSystem.IsWindows())
            return ex.HResult is HR_ALREADY_EXISTS;

        // Linux/macOS
        return ex.HResult is UNIX_EEXIST;
    }
}
