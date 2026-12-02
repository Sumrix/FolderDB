using System.Collections.Generic;

namespace FolderDB.Encoding;

internal class RecordDecoderRegistry<TRecord>
{
    public Dictionary<int, IRecordDecoder<TRecord>> Versioned { get; } = [];
    public IRecordDecoder<TRecord>? Unversioned { get; private set; }

    public bool TryAdd(int? version, IRecordDecoder<TRecord> decoder)
    {
        if (version is { } number)
        {
            return Versioned.TryAdd(number, decoder);
        }

        if (Unversioned is not null)
        {
            return false;
        }

        Unversioned = decoder;
        return true;
    }
}
