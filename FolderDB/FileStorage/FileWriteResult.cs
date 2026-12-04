using System.Diagnostics.CodeAnalysis;

namespace FolderDB.FileStorage;

/// <summary>
/// Represents the outcome of a file write operation.
/// </summary>
/// <param name="Fingerprint">
/// The fingerprint of the written file, or <see langword="null"/> if the operation failed.
/// </param>
/// <param name="Error">The error that occurred, or <see langword="null"/> if no error occurred.</param>
public readonly record struct FileWriteResult(
    FileFingerprint? Fingerprint,
    FileError? Error = null) : IFileOperationResult
{
    /// <summary>
    /// Gets a value indicating whether file access was successful.
    /// </summary>
    /// <returns>
    /// <see langword="false"/> if the reason of <see cref="Error"/> is <see cref="FileErrorReason.Unavailable"/>;
    /// otherwise, <see langword="true"/>.
    /// </returns>
    public bool IsFileAccessSuccessful => Error?.Reason != FileErrorReason.Unavailable;

    /// <summary>
    /// Gets a value indicating whether the file was written successfully.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> if the operation completed without an error; otherwise, <see langword="false"/>.
    /// </returns>
    [MemberNotNullWhen(true, nameof(Fingerprint))]
    public bool IsSuccess => Error is null;
}
