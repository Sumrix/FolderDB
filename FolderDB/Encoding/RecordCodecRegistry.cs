using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace FolderDB.Encoding;

internal class RecordCodecRegistry(IEnumerable<IRecordCodec> codecs)
{
    private readonly IRecordCodec[] _codecs = codecs.ToArray();

    // A null codec type means a version without a format, which uses the default codec.
    public bool TryGetCodec(Type? codecType, [NotNullWhen(true)] out IRecordCodec? codec)
    {
        codec = codecType is null
            ? _codecs[0]
            : _codecs.FirstOrDefault(codecType.IsInstanceOfType);
        return codec is not null;
    }
}
