using FolderDB.FileStorage;

namespace FolderDB.Indexing.State;

/// <summary>
/// Stores the immutable in-memory state of a single file.
/// </summary>
internal record FileIndexState<TKey, TProjection> : IReadOnlyFileIndexState<TKey, TProjection>
{
    public required RecordIndexState<TKey, TProjection> Record { get; init; }

    public required string FileName { get; init; }

    public required FileIndexStatus Status { get; init; }

    public FileErrorInfo? ErrorInfo { get; init; }

    public TProjection? Projection { get; init; }

    public required FileFingerprint Fingerprint { get; init; }

    public int? SchemaVersion { get; init; }

    IReadOnlyRecordIndexState<TKey, TProjection> IReadOnlyFileIndexState<TKey, TProjection>.Record => Record;
}
