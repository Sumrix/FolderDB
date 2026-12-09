using System.Diagnostics.CodeAnalysis;

namespace FolderDB.FileStorage;

/// <summary>
/// Represents the outcome of a file fingerprint operation.
/// </summary>
/// <param name="Fingerprint">
/// The fingerprint of the file, or <see langword="null"/> if the operation failed.
/// </param>
/// <param name="Error">The error that occurred, or <see langword="null"/> if no error occurred.</param>
public readonly record struct FileFingerprintResult(
    FileFingerprint? Fingerprint,
    FileError? Error = null) : IFileOperationResult
{
    /// <summary>
    /// Gets a value indicating whether the fingerprint was obtained successfully.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> if the operation completed without an error; otherwise, <see langword="false"/>.
    /// </returns>
    [MemberNotNullWhen(true, nameof(Fingerprint))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => Error is null;
}
