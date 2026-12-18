using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace FolderDB.FileStorage;

/// <summary>
/// Provides safe low-level file operations.
/// Implementations are expected to convert file access failures into result values instead of throwing.
/// To change file access error classification, provide a custom implementation of this interface.
/// </summary>
public interface IFileStore
{
    /// <summary>
    /// Reads a file from disk by using the specified parser.
    /// </summary>
    /// <remarks>
    /// Returns a result regardless of the outcome, except for cancellation.
    /// </remarks>
    /// <typeparam name="T">The type of the value returned by the parser.</typeparam>
    /// <param name="path">The path of the file to read.</param>
    /// <param name="parseAction">The parser that converts the file stream to a value.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that returns the outcome of the read operation.</returns>
    /// <exception cref="OperationCanceledException">
    /// The cancellation token was canceled. This exception is stored into the returned task.
    /// </exception>
    Task<FileReadResult<T>> ReadAsync<T>(string path, Func<Stream, Task<T>> parseAction, CancellationToken cancellationToken);

    /// <summary>
    /// Writes a file to disk by using the specified writer.
    /// </summary>
    /// <remarks>
    /// Returns a result regardless of the outcome, except for cancellation. Implementations replace the file
    /// atomically and create its directory if it does not exist. Temporary files have the extension
    /// <see cref="FileStore.TempFileExtension"/>.
    /// </remarks>
    /// <param name="path">The path of the file to write.</param>
    /// <param name="writeAction">The delegate that writes the content to the file stream.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that returns the outcome of the write operation.</returns>
    /// <exception cref="OperationCanceledException">
    /// The cancellation token was canceled. This exception is stored into the returned task.
    /// </exception>
    Task<FileWriteResult> WriteAsync(string path, Func<Stream, Task> writeAction, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a file.
    /// </summary>
    /// <remarks>
    /// Returns a result regardless of the outcome, except for cancellation.
    /// </remarks>
    /// <param name="path">The path of the file to delete.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that returns the outcome of the delete operation.</returns>
    /// <exception cref="OperationCanceledException">
    /// The cancellation token was canceled. This exception is stored into the returned task.
    /// </exception>
    Task<FileDeleteResult> DeleteAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the fingerprint of a file.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <returns>The outcome of the fingerprint operation.</returns>
    FileFingerprintResult GetFileFingerprint(string path);

    /// <summary>
    /// Begins an operation that creates a new file.
    /// </summary>
    /// <param name="directoryPath">The path of the directory to create the file in.</param>
    /// <param name="writeAction">The delegate that writes the content to the file stream.</param>
    /// <returns>The creator that creates the file.</returns>
    IFileCreator BeginCreate(string directoryPath, Func<Stream, Task> writeAction);
}
