using System.Threading;
using System.Threading.Tasks;
using FolderDB.Indexing.State;

namespace FolderDB.Indexing.Persistence;

internal interface ICollectionIndexPersistence<TKey, TProjection>
    where TKey : notnull
{
    Task<CollectionIndexState<TKey, TProjection>?> LoadIfExistsAsync(
        string path,
        CancellationToken cancellationToken = default);

    byte[] SerializeToBytes(CollectionIndexState<TKey, TProjection> state);
}
