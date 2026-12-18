using System;
using System.Threading;
using System.Threading.Tasks;

namespace FolderDB.FileStorage;

// Repeats a create attempt after a transient failure. A taken path is not a failure, so it is not repeated.
internal class RetryFileCreator(IFileCreator inner, RetryFileStore store) : IFileCreator
{
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public Task<FileCreateResult> TryCreateAsync(string path, CancellationToken cancellationToken)
    {
        return store.CreateWithRetryAsync(
            path,
            () => inner.TryCreateAsync(path, cancellationToken),
            cancellationToken);
    }

    public void Dispose()
    {
        inner.Dispose();
    }
}
