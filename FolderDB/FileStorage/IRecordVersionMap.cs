using System.Diagnostics.CodeAnalysis;

namespace FolderDB.FileStorage;

internal interface IRecordVersionMap<TRecord>
{
    RecordVersion<TRecord> Current { get; }

    bool TryGetVersion(int? schemaVersion, [NotNullWhen(true)] out RecordVersion<TRecord>? version);
}
