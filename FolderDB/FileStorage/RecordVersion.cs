using FolderDB.Encoding;

namespace FolderDB.FileStorage;

internal record RecordVersion<TRecord>(int? SchemaVersion, IRecordDecoder<TRecord> Decoder, IRecordCodec Codec);
