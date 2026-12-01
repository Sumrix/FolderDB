using System;
using FolderDB.Infrastructure.Exceptions;

namespace FolderDB.Encoding;

internal class ChainedUpgrader<TFrom, TNext, TCurrent>(
    Func<TFrom, TNext> upgradeFunction,
    IRecordUpgrader<TNext, TCurrent> nextUpgrader,
    int expectedVersion)
    : IRecordUpgrader<TFrom, TCurrent>
    where TNext : class
{
    /// <exception cref="RecordConversionException">The upgrade returned <see langword="null"/>.</exception>
    public TCurrent Upgrade(TFrom record)
    {
        var next = upgradeFunction(record)
            ?? throw new RecordConversionException(
                $"Upgrade returned null: expected={expectedVersion}, type={typeof(TNext).Name}.");

        return nextUpgrader.Upgrade(next);
    }
}
