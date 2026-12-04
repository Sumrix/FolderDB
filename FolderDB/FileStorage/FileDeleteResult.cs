using System.Diagnostics.CodeAnalysis;

namespace FolderDB.FileStorage;

/// <summary>
/// Represents the outcome of a file delete operation.
/// </summary>
/// <param name="Error">The error that occurred, or <see langword="null"/> if no error occurred.</param>
public readonly record struct FileDeleteResult(
    FileError? Error = null) : IFileOperationResult
{
    /// <summary>
    /// Gets a value indicating whether the operation was successful.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> if the operation was successful; otherwise, <see langword="false"/>.
    /// </returns>
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => Error is null;
}
