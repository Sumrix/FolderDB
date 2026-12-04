using System;
using System.Threading;
using Nito.Disposables;

namespace FolderDB.Infrastructure.Concurrency;

internal static class ReaderWriterLockSlimExtensions
{
    public static IDisposable ReadLock(this ReaderWriterLockSlim rw)
    {
        rw.EnterReadLock();
        return Disposable.Create(rw.ExitReadLock);
    }

    public static IDisposable WriteLock(this ReaderWriterLockSlim rw)
    {
        rw.EnterWriteLock();
        return Disposable.Create(rw.ExitWriteLock);
    }
}