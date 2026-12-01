using System;
using System.Collections.Generic;

namespace FolderDB.Encoding;

/// <summary>
/// Describes the schema versions of a record: the upgrades that bring an older version to the current one,
/// and the type and format of each version.
/// </summary>
/// <remarks>
/// Create it with <see cref="RecordSchema"/>. A schema without versioning has a single
/// version, and its files store no schema version.
/// </remarks>
/// <typeparam name="TRecord">The record type of the current schema version.</typeparam>
public class RecordSchema<TRecord>
{
    internal IReadOnlyDictionary<int, IRecordDecoder<TRecord>> Decoders { get; }
    internal int? CurrentSchemaVersion { get; }
    internal IRecordFormat<TRecord>? CurrentFormat { get; }

    internal RecordSchema(IRecordFormat<TRecord>? format)
    {
        CurrentFormat = format;
        Decoders = new Dictionary<int, IRecordDecoder<TRecord>>();
    }

    internal RecordSchema(
        IReadOnlyDictionary<int, IRecordDecoder<TRecord>> decoders,
        int currentSchemaVersion,
        IRecordFormat<TRecord>? format)
    {
        ArgumentNullException.ThrowIfNull(decoders);

        Decoders = decoders;
        CurrentSchemaVersion = currentSchemaVersion;
        CurrentFormat = format;
    }
}
