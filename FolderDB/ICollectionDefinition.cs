using System;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.Runtime;

namespace FolderDB;

/// <summary>
/// Defines a mechanism for starting a collection in a store.
/// </summary>
public interface ICollectionDefinition
{
    /// <summary>
    /// Gets or sets the name of the collection, which is also the name of its directory.
    /// </summary>
    /// <remarks>
    /// Characters that a file name cannot contain are replaced with an underscore, so two names
    /// that differ only in those characters end up colliding. The collection directory must not be
    /// the directory set by <see cref="StoreOptions.ServiceDirectory"/>.
    /// </remarks>
    /// <returns>
    /// The name of the collection. The default is <see langword="null"/>, which indicates that
    /// the name of type is used.
    /// </returns>
    string? Name { get; }

    /// <summary>
    /// Gets the type of the records the collection stores.
    /// </summary>
    /// <returns>The record type.</returns>
    Type RecordType { get; }

    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    internal Task<ICollectionEngine> StartEngineAsync(
        string collectionPath,
        string indexFilePath,
        StoreContext storeContext,
        CancellationToken cancellationToken = default);
}
