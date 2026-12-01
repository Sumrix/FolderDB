namespace FolderDB.Encoding;

internal class IdentityUpgrader<TCurrent> : IRecordUpgrader<TCurrent, TCurrent>
{
    public TCurrent Upgrade(TCurrent record)
    {
        return record;
    }
}
