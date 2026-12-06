using FolderDB.FileStorage;

namespace FolderDB.Indexing.State;

/// <summary>
/// Exposes read-only information about an indexed file.
/// </summary>
internal interface IReadOnlyFileIndexState<TKey, TProjection>
{
    IReadOnlyRecordIndexState<TKey, TProjection> Record { get; }

    string FileName { get; }

    FileIndexStatus Status { get; }

    FileErrorInfo? ErrorInfo { get; }

    TProjection? Projection { get; }

    FileFingerprint Fingerprint { get; }

    int? SchemaVersion { get; }
}
