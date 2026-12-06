using System;
using System.Collections.Generic;
using System.Linq;
using FolderDB.FileStorage;
using FolderDB.Infrastructure.Collections;
using FolderDB.Infrastructure.Helpers;

namespace FolderDB.Indexing.State;

/// <summary>
/// Stores the mutable in-memory state of a single record.
/// </summary>
/// <remarks>
/// A record must have at least one file.
/// </remarks>
internal class RecordIndexState<TKey, TProjection> : IReadOnlyRecordIndexState<TKey, TProjection>
{
    private readonly ProjectedReadOnlyDictionary<
        string,
        FileIndexEntry<TKey, TProjection>,
        IReadOnlyFileIndexState<TKey, TProjection>> _readOnlyFiles;
    private FileIndexState<TKey, TProjection>? _currentFile;

    public required TKey Key { get; init; }

    public Dictionary<string, FileIndexEntry<TKey, TProjection>> Files { get; }

    public IReadOnlyFileIndexState<TKey, TProjection> CurrentFile => _currentFile
        ?? throw new InvalidOperationException("Record index state does not have a current file.");

    IReadOnlyDictionary<string, IReadOnlyFileIndexState<TKey, TProjection>>
        IReadOnlyRecordIndexState<TKey, TProjection>.Files => _readOnlyFiles;

    public RecordIndexState()
    {
        Files = new(PathHelper.OSDependedPathComparer);
        _readOnlyFiles = new(Files, static entry => entry.State);
    }

    public void RecalculateCurrent()
    {
        _currentFile = Files
            .Select(kv =>
            {
                var state = kv.Value.State;
                return new FileSelectionKey(GetPriority(state.Status, state.ErrorInfo), state);
            })
            .Max(FileComparer.Instance)
            ?.State
            ?? throw new InvalidOperationException("Record index state does not have files.");
    }

    private static int GetPriority(FileIndexStatus status, FileErrorInfo? errorInfo)
    {
        if (status == FileIndexStatus.Reserved)
            return 0;

        if (errorInfo is null)
            return 3;

        return errorInfo.Reason switch
        {
            FileErrorReason.Unavailable => 2,
            FileErrorReason.Invalid => 1,
            _ => 0
        };
    }

    private class FileComparer : IComparer<FileSelectionKey?>
    {
        public static FileComparer Instance { get; } = new();

        public int Compare(FileSelectionKey? x, FileSelectionKey? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var cmp = x.Priority.CompareTo(y.Priority);
            if (cmp != 0) return cmp;

            cmp = Nullable.Compare(x.State.Fingerprint.LastWriteUtc, y.State.Fingerprint.LastWriteUtc);
            if (cmp != 0) return cmp;

            return -PathHelper.OSDependedPathComparer.Compare(x.State.FileName, y.State.FileName);
        }
    }

    private sealed record FileSelectionKey(
        int Priority,
        FileIndexState<TKey, TProjection> State);
}
