namespace FolderDB.Indexing.Reconciliation;

internal readonly record struct FileReconciliationDecision
{
    private FileReconciliationDecision(
        IndexMutation indexedKeyPart,
        IndexMutation diskKeyPart,
        bool requiresRead = false)
    {
        IndexedKeyPart = indexedKeyPart;
        DiskKeyPart = diskKeyPart;
        RequiresRead = requiresRead;
    }

    // See docs/index-reconciliation-rulebook.md, Chapter 1: Analyze Data.
    public static readonly FileReconciliationDecision Skip =
        new(IndexMutation.None, IndexMutation.None);

    public static readonly FileReconciliationDecision ReadFile =
        new(IndexMutation.None, IndexMutation.None, requiresRead: true);

    public static readonly FileReconciliationDecision Delete =
        new(IndexMutation.Delete, IndexMutation.None);

    public static readonly FileReconciliationDecision UpsertRecord =
        new(IndexMutation.None, IndexMutation.UpsertRecord);

    public static readonly FileReconciliationDecision UpsertReadError =
        new(IndexMutation.UpsertReadError, IndexMutation.None);

    public static readonly FileReconciliationDecision UpsertFormatError =
        new(IndexMutation.UpsertFormatError, IndexMutation.None);

    public static readonly FileReconciliationDecision DeleteThenUpsertRecord =
        new(IndexMutation.Delete, IndexMutation.UpsertRecord);

    public IndexMutation IndexedKeyPart { get; }

    public IndexMutation DiskKeyPart { get; }

    public bool RequiresRead { get; }

    public override string ToString()
    {
        if (RequiresRead)
        {
            return nameof(ReadFile);
        }

        return (IndexedKeyPart, DiskKeyPart) switch
        {
            (IndexMutation.None, IndexMutation.None) => nameof(Skip),
            (IndexMutation.None, var diskKeyPart) => diskKeyPart.ToString(),
            (var indexedKeyPart, IndexMutation.None) => indexedKeyPart.ToString(),
            var (indexedKeyPart, diskKeyPart) => $"{indexedKeyPart}Then{diskKeyPart}"
        };
    }
}
