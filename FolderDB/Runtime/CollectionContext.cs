using System;
using System.Collections.Generic;
using System.Text.Json.Serialization.Metadata;
using FolderDB.Codecs;

namespace FolderDB.Runtime;

internal sealed class CollectionContext<TKey, TRecord, TProjection>
{
    public required string Name { get; init; }
    public required Func<TRecord, TKey> GetKey { get; init; }
    public required IComparer<TKey> KeyComparer { get; init; }
    public required IEqualityComparer<TKey> KeyEqualityComparer { get; init; }
    public required Func<TRecord, IEnumerable<string>> FileNameGenerator { get; init; }
    public required Func<TRecord, TProjection> CreateProjection { get; init; }
    public required RecordSchema<TRecord> Schema { get; init; }
    public required JsonTypeInfo<TKey> KeyTypeInfo { get; init; }
    public required JsonTypeInfo<TProjection> ProjectionTypeInfo { get; init; }
    public required int? ProjectionVersion { get; init; }
}
