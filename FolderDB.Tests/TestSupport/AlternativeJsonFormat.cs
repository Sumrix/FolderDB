using System;
using System.Text.Json.Serialization.Metadata;
using FolderDB.Encoding;

namespace FolderDB.Tests.TestSupport;

// A JSON format that belongs to AlternativeJsonCodec, so a schema version can be bound to it.
internal sealed class AlternativeJsonFormat<T>(JsonTypeInfo<T> typeInfo) : JsonFormat<T>(typeInfo), IRecordFormat<T>
{
    public new Type CodecType => typeof(AlternativeJsonCodec);
}
