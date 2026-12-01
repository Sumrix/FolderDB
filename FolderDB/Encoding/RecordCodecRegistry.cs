using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;

namespace FolderDB.Encoding;

internal class RecordCodecRegistry
{
    private readonly IRecordCodec[] _codecs;
    private readonly Dictionary<string, IRecordCodec> _codecsByExtension;

    public RecordCodecRegistry(IEnumerable<IRecordCodec> codecs)
    {
        _codecs = codecs.ToArray();
        _codecsByExtension = _codecs.ToDictionary(
            codec => codec.FileExtension,
            StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<IRecordCodec> Codecs => _codecs;

    public IReadOnlyCollection<string> FileExtensions => _codecsByExtension.Keys;

    public bool TryGetCodec(string path, [NotNullWhen(true)] out IRecordCodec? codec)
    {
        return _codecsByExtension.TryGetValue(Path.GetExtension(path), out codec);
    }

    public bool IsSupportedFile(string path)
    {
        return _codecsByExtension.ContainsKey(Path.GetExtension(path));
    }

    /// <exception cref="InvalidOperationException">No registered codec is of type <paramref name="codecType"/>.</exception>
    public IRecordCodec GetCodec(Type? codecType)
    {
        if (codecType is null)
        {
            return _codecs[0];
        }

        return _codecs.FirstOrDefault(codecType.IsInstanceOfType)
            ?? throw new InvalidOperationException(
                $"No registered codec handles the record format: codecType={codecType.Name}.");
    }
}
