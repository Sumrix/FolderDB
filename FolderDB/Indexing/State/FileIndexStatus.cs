namespace FolderDB.Indexing.State;

/// <summary>
/// Describes how FolderDB currently understands an indexed file.
/// </summary>
internal enum FileIndexStatus
{
    Reserved,
    Committed
}
