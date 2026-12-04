namespace FolderDB.FileStorage;

/// <summary>
/// Represents the outcome of a file operation.
/// </summary>
public interface IFileOperationResult
{
    /// <summary>
    /// Gets the error that occurred during the file operation.
    /// </summary>
    /// <returns>The error, or <see langword="null"/> if no error occurred.</returns>
    FileError? Error { get; }
}