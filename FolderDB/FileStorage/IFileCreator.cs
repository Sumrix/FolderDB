using System;
using System.Threading;
using System.Threading.Tasks;

namespace FolderDB.FileStorage;

/// <summary>
/// Creates a new file in the directory passed to <see cref="IFileStore.BeginCreate"/>.
/// </summary>
/// <remarks>
/// A creator creates at most one file.
/// </remarks>
public interface IFileCreator : IDisposable
{
    /// <summary>
    /// Tries to create a new file under the specified path.
    /// </summary>
    /// <param name="path">
    /// The path of the file relative to the directory passed to <see cref="IFileStore.BeginCreate"/>.
    /// It does not lead outside that directory.
    /// </param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that returns the outcome of the create operation.</returns>
    /// <exception cref="InvalidOperationException">The creator has already created the file.</exception>
    /// <exception cref="OperationCanceledException">
    /// The cancellation token was canceled. This exception is stored into the returned task.
    /// </exception>
    Task<FileCreateResult> TryCreateAsync(string path, CancellationToken cancellationToken);
}
