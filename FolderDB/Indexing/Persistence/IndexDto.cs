namespace FolderDB.Indexing.Persistence;

internal sealed record IndexDto(RecordDto[] Records, int? ProjectionVersion);
