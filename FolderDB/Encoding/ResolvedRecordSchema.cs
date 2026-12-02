using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;

namespace FolderDB.Encoding;

internal class ResolvedRecordSchema<TRecord>
{
    private readonly Dictionary<int, ResolvedSchemaVersion<TRecord>> _versionsByNumber;
    private readonly ResolvedSchemaVersion<TRecord>? _unversioned;
    private readonly Dictionary<string, IRecordCodec> _codecsByExtension;

    public ResolvedSchemaVersion<TRecord> Current { get; }
    public int? CurrentSchemaVersion => Current.SchemaVersion;
    public IRecordFormat<TRecord>? CurrentFormat { get; }
    public IReadOnlyCollection<string> FileExtensions => _codecsByExtension.Keys;

    /// <exception cref="InvalidOperationException">
    /// No registered codec handles the format of one of the schema versions.
    /// </exception>
    public ResolvedRecordSchema(RecordSchema<TRecord> schema, RecordCodecRegistry codecs)
    {
        CurrentFormat = schema.CurrentFormat;
        if (schema.CurrentSchemaVersion is { } currentSchemaVersion)
        {
            _versionsByNumber = schema.Decoders.Versioned.ToDictionary(
                decoder => decoder.Key,
                decoder => new ResolvedSchemaVersion<TRecord>(
                    decoder.Key,
                    decoder.Value,
                    GetCodec(codecs, decoder.Value.CodecType, decoder.Key)));
            if (schema.Decoders.Unversioned is { } unversionedDecoder)
            {
                _unversioned = new ResolvedSchemaVersion<TRecord>(
                    null,
                    unversionedDecoder,
                    GetCodec(codecs, unversionedDecoder.CodecType, null));
            }

            Current = _versionsByNumber[currentSchemaVersion];
        }
        else
        {
            var decoder = new RecordDecoder<TRecord, TRecord>(new IdentityUpgrader<TRecord>(), schema.CurrentFormat);
            Current = new ResolvedSchemaVersion<TRecord>(null, decoder, GetCodec(codecs, decoder.CodecType, null));
            _versionsByNumber = [];
        }

        var versions = _versionsByNumber.Values.Append(Current);
        if (_unversioned is not null)
        {
            versions = versions.Append(_unversioned);
        }

        _codecsByExtension = versions
            .Select(version => version.Codec)
            .Distinct()
            .ToDictionary(codec => codec.FileExtension, StringComparer.OrdinalIgnoreCase);
    }

    public bool TryGetVersion(int? schemaVersion, [NotNullWhen(true)] out ResolvedSchemaVersion<TRecord>? version)
    {
        // Files of a schema without versioning are read as the current version whatever version they store.
        if (CurrentSchemaVersion is null)
        {
            version = Current;
            return true;
        }

        if (schemaVersion is { } number)
        {
            return _versionsByNumber.TryGetValue(number, out version);
        }

        version = _unversioned;
        return version is not null;
    }

    public bool TryGetCodec(string path, [NotNullWhen(true)] out IRecordCodec? codec)
    {
        return _codecsByExtension.TryGetValue(Path.GetExtension(path), out codec);
    }

    public bool IsSupportedFile(string path)
    {
        return _codecsByExtension.ContainsKey(Path.GetExtension(path));
    }

    /// <exception cref="InvalidOperationException">No registered codec is of type <paramref name="codecType"/>.</exception>
    private static IRecordCodec GetCodec(RecordCodecRegistry codecs, Type? codecType, int? schemaVersion)
    {
        return codecs.TryGetCodec(codecType, out var codec)
            ? codec
            : throw new InvalidOperationException(
                $"No codec in {nameof(StoreOptions)}.{nameof(StoreOptions.Codecs)} handles the format of a schema version: " +
                $"recordType={typeof(TRecord).Name} schemaVersion={schemaVersion?.ToString() ?? "none"} codecType={codecType?.Name}.");
    }
}
