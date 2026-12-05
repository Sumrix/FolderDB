using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.Indexing.State;
using FolderDB.Infrastructure.Helpers;
using FolderDB.Infrastructure.Primitives;
using FolderDB.Runtime;

namespace FolderDB.Indexing.Scopes;

internal class SharedIndexScope<TKey, TRecord, TProjection>(
    RecordScopedIndexEngine<TKey, TRecord, TProjection> engine,
    CollectionContext<TKey, TRecord, TProjection> context,
    IDisposable readerLock) : IDisposable
    where TRecord : class
    where TKey : notnull
{
    public IReadOnlyDictionary<TKey, IReadOnlyRecordIndexState<TKey, TProjection>> Records => engine.Records;
    public IReadOnlyDictionary<string, IReadOnlyFileIndexState<TKey, TProjection>> Files => engine.Files;

    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public async Task<RecordScope<TKey, TRecord, TProjection>> LockRecordAsync(
        TKey key,
        CancellationToken cancellationToken = default)
    {
        var keyLock = await engine.KeyLocks.LockAsync(key, cancellationToken);
        return new RecordScope<TKey, TRecord, TProjection>(engine, keyLock, key);
    }

    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public async Task<RecordScopePair<TKey, TRecord, TProjection>> LockRecordsAsync(
        Option<TKey> firstKey,
        Option<TKey> secondKey,
        CancellationToken cancellationToken = default)
    {
        switch (firstKey.HasValue, secondKey.HasValue)
        {
            case (false, false):
                return new(null, null);

            case (true, false):
                return new(await LockRecordAsync(firstKey.Value!, cancellationToken), null);

            case (false, true):
                return new(null, await LockRecordAsync(secondKey.Value!, cancellationToken));

            case (true, true):
                if (context.KeyEqualityComparer.Equals(firstKey.Value!, secondKey.Value!))
                {
                    var scope = await LockRecordAsync(firstKey.Value!, cancellationToken);
                    return new(scope, scope);
                }

                RecordScope<TKey, TRecord, TProjection>? lowerScope = null;
                RecordScope<TKey, TRecord, TProjection>? higherScope = null;
                try
                {
                    var firstKeyIsLower = context.KeyComparer.Compare(firstKey.Value!, secondKey.Value!) <= 0;
                    var (lowerKey, higherKey) = firstKeyIsLower
                        ? (firstKey.Value!, secondKey.Value!)
                        : (secondKey.Value!, firstKey.Value!);
                    lowerScope = await LockRecordAsync(lowerKey, cancellationToken);
                    higherScope = await LockRecordAsync(higherKey, cancellationToken);

                    return firstKeyIsLower
                        ? new(lowerScope, higherScope)
                        : new RecordScopePair<TKey, TRecord, TProjection>(higherScope, lowerScope);
                }
                catch
                {
                    DisposeHelper.SafeDispose(lowerScope);
                    DisposeHelper.SafeDispose(higherScope);
                    throw;
                }
        }
    }

    public void Dispose()
    {
        readerLock.Dispose();
    }
}
