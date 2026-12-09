using System.Diagnostics.CodeAnalysis;

namespace FolderDB.FileStorage;

/// <summary>
/// Represents the outcome of a file read operation.
/// </summary>
/// <typeparam name="T">The type of the value read from the file.</typeparam>
/// <param name="Value">
/// The value read from the file, or the default value of <typeparamref name="T"/> if the file does not
/// exist or the operation failed.
/// </param>
/// <param name="Fingerprint">The fingerprint of the file.</param>
/// <param name="Error">The error that occurred, or <see langword="null"/> if no error occurred.</param>
public readonly record struct FileReadResult<T>(
    T? Value,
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
    /// Gets a value indicating whether the file was read successfully.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> if the file exists and was read without an error; otherwise, <see langword="false"/>.
    /// </returns>
    [MemberNotNullWhen(true, nameof(Value))]
    public bool IsSuccess => Error is null && Fingerprint?.Exists == true;
}
