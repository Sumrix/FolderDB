namespace FolderDB.FileStorage;

internal readonly record struct RecordReadResult<TRecord>(
    int? SourceSchemaVersion,
    int? TargetSchemaVersion,
    TRecord Record);
