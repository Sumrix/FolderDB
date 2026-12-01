using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using FolderDB.Encoding;

namespace FolderDB.FileStorage;

internal class VersionedRecordVersionMap<TRecord> : IRecordVersionMap<TRecord>
{
    private readonly Dictionary<int, RecordVersion<TRecord>> _versions;

    /// <exception cref="System.InvalidOperationException">
    /// No registered codec handles the format of one of the schema versions.
    /// </exception>
    public VersionedRecordVersionMap(RecordSchema<TRecord> schema, int currentSchemaVersion, RecordCodecRegistry codecs)
    {
        _versions = schema.Decoders.ToDictionary(
            decoder => decoder.Key,
            decoder => new RecordVersion<TRecord>(
                decoder.Key,
                decoder.Value,
                codecs.GetCodec(decoder.Value.CodecType)));
        Current = _versions[currentSchemaVersion];
    }

    public RecordVersion<TRecord> Current { get; }

    public bool TryGetVersion(int? schemaVersion, [NotNullWhen(true)] out RecordVersion<TRecord>? version)
    {
        if (schemaVersion is { } value)
        {
            return _versions.TryGetValue(value, out version);
        }

        version = null;
        return false;
    }
}
