namespace FolderDB.Encoding;

internal interface IRecordUpgrader<in TFrom, out TNext>
{
    TNext Upgrade(TFrom record);
}
