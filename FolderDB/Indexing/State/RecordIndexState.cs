using System;
using System.Collections.Generic;
using System.Linq;
using FolderDB.FileStorage;
using FolderDB.Infrastructure.Helpers;

namespace FolderDB.Indexing.State;

/// <summary>
/// Stores the mutable in-memory state of a single record.
/// </summary>
/// <remarks>
/// A record must have at least one file.
/// Use it only under the lock of its key. Only <see cref="CurrentFile"/> can be read without the lock.
/// </remarks>
internal class RecordIndexState<TKey, TProjection> : IReadOnlyRecordIndexState<TKey, TProjection>
{
    private readonly Dictionary<string, FileIndexState<TKey, TProjection>> _files = new(PathHelper.OSDependedPathComparer);
    private FileIndexState<TKey, TProjection>? _currentFile;

    public required TKey Key { get; init; }
    public IReadOnlyDictionary<string, FileIndexState<TKey, TProjection>> Files => _files;
    public FileIndexState<TKey, TProjection> CurrentFile => _currentFile
        ?? throw new InvalidOperationException("Record index state does not have a current file.");

    public void SetFile(FileIndexState<TKey, TProjection> file)
    {
        _files[file.FileName] = file;
        RecalculateCurrent();
    }

    public void RemoveFile(string fileName)
    {
        _files.Remove(fileName);

        // Removing the last file keeps CurrentFile, because it can be read without a key lock
        // until the record is removed from the index.
        if (_files.Count > 0)
        {
            RecalculateCurrent();
        }
    }

    private void RecalculateCurrent()
    {
        _currentFile = _files.Values.Max(FileComparer.Instance);
    }

    private class FileComparer : IComparer<FileIndexState<TKey, TProjection>>
    {
        public static FileComparer Instance { get; } = new();

        public int Compare(FileIndexState<TKey, TProjection>? x, FileIndexState<TKey, TProjection>? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var cmp = GetPriority(x.Status, x.ErrorInfo).CompareTo(GetPriority(y.Status, y.ErrorInfo));
            if (cmp != 0) return cmp;

            cmp = Nullable.Compare(x.Fingerprint.LastWriteUtc, y.Fingerprint.LastWriteUtc);
            if (cmp != 0) return cmp;

            return -PathHelper.OSDependedPathComparer.Compare(x.FileName, y.FileName);
        }

        private static int GetPriority(FileIndexStatus status, FileErrorInfo? errorInfo)
        {
            if (status == FileIndexStatus.Reserved)
                return 0;

            if (errorInfo is null || errorInfo.Persistence == FileErrorPersistence.Transient)
                return 3;

            return errorInfo.Reason switch
            {
                FileErrorReason.Unavailable => 2,
                FileErrorReason.Invalid => 1,
                _ => 0
            };
        }
    }
}
