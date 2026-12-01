using System.Diagnostics.CodeAnalysis;
using FolderDB.Encoding;

namespace FolderDB.FileStorage;

internal class UnversionedRecordVersionMap<TRecord> : IRecordVersionMap<TRecord>
{
    /// <exception cref="System.InvalidOperationException">
    /// No registered codec handles the format of the schema.
    /// </exception>
    public UnversionedRecordVersionMap(RecordSchema<TRecord> schema, RecordCodecRegistry codecs)
    {
        Current = new RecordVersion<TRecord>(
            null,
            new RecordDecoder<TRecord, TRecord>(new IdentityUpgrader<TRecord>(), schema.CurrentFormat),
            codecs.GetCodec(schema.CurrentFormat?.CodecType));
    }

    public RecordVersion<TRecord> Current { get; }

    public bool TryGetVersion(int? schemaVersion, [NotNullWhen(true)] out RecordVersion<TRecord>? version)
    {
        version = Current;
        return true;
    }
}
