namespace FolderDB.Codecs;

internal interface IRecordUpgrader<in TFrom, out TNext>
{
    TNext Upgrade(TFrom record);
}
