using System.Diagnostics.CodeAnalysis;

namespace FolderDB.FileStorage;

/// <summary>
/// Represents the outcome of a file create operation.
/// </summary>
/// <param name="Fingerprint">
/// The fingerprint of the created file, or <see langword="null"/> if no file was created.
/// </param>
/// <param name="Error">The error that occurred, or <see langword="null"/> if no error occurred.</param>
public readonly record struct FileCreateResult(
    FileFingerprint? Fingerprint,
    FileError? Error = null) : IFileOperationResult
{
    /// <summary>
    /// Gets a value indicating whether the file was created.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> if the file was created; otherwise, <see langword="false"/>.
    /// </returns>
    [MemberNotNullWhen(true, nameof(Fingerprint))]
    public bool IsCreated => Fingerprint is not null;
}
