namespace FolderDB.Codecs;

internal record ResolvedSchemaVersion<TRecord>(int? SchemaVersion, IRecordDecoder<TRecord> Decoder, IRecordCodec Codec);
