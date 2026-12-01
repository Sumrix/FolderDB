using System;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.Encoding;
using FolderDB.Infrastructure.Exceptions;

namespace FolderDB.FileStorage;

internal sealed class RecordStore<TKey, TRecord>
{
    private readonly RecordSchema<TRecord> _schema;
    private readonly RecordCodecRegistry _codecs;
    private readonly IFileStore _store;
    private readonly IRecordVersionMap<TRecord> _versions;

    /// <exception cref="InvalidOperationException">
    /// No registered codec handles the format of one of the schema versions.
    /// </exception>
    public RecordStore(RecordSchema<TRecord> schema, RecordCodecRegistry codecs, IFileStore store)
    {
        _schema = schema;
        _codecs = codecs;
        _store = store;
        _versions = schema.CurrentSchemaVersion is { } currentSchemaVersion
            ? new VersionedRecordVersionMap<TRecord>(schema, currentSchemaVersion, codecs)
            : new UnversionedRecordVersionMap<TRecord>(schema, codecs);
    }

    public string CurrentFileExtension => _versions.Current.Codec.FileExtension;

    public string? GetExpectedFileExtension(int? schemaVersion)
    {
        return _versions.TryGetVersion(schemaVersion, out var version)
            ? version.Codec.FileExtension
            : null;
    }

    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public Task<FileReadResult<RecordReadResult<TRecord>>> ReadAsync(string path, CancellationToken cancellationToken)
    {
        return _store.ReadAsync(
            path,
            async stream =>
            {
                var codec = GetCodec(path);
                using var document = await codec.OpenAsync(stream, cancellationToken);

                var schemaVersion = document.ReadSchemaVersion();
                if (!_versions.TryGetVersion(schemaVersion, out var version))
                {
                    throw new RecordConversionException(
                        $"Unsupported schema version: version={schemaVersion?.ToString() ?? "none"} type={typeof(TRecord).Name}.");
                }

                if (!ReferenceEquals(version.Codec, codec))
                {
                    throw new RecordConversionException(
                        $"Record format does not match its schema version: path=\"{path}\" version={version.SchemaVersion?.ToString() ?? "none"} expectedExtension=\"{version.Codec.FileExtension}\" actualExtension=\"{codec.FileExtension}\".");
                }

                var record = version.Decoder.Decode(document);
                return new RecordReadResult<TRecord>(
                    version.SchemaVersion,
                    _schema.CurrentSchemaVersion,
                    record);
            },
            cancellationToken);
    }

    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public Task<FileWriteResult> WriteAsync(string path, TRecord record, CancellationToken cancellationToken)
    {
        return _store.WriteAsync(
            path,
            stream => GetCodec(path).WriteAsync(
                stream,
                record,
                _schema.CurrentSchemaVersion,
                _schema.CurrentFormat,
                cancellationToken),
            cancellationToken);
    }

    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public Task<FileDeleteResult> DeleteAsync(string path, CancellationToken cancellationToken)
        => _store.DeleteAsync(path, cancellationToken);

    /// <exception cref="RecordConversionException">No codec is registered for the extension of <paramref name="path"/>.</exception>
    private IRecordCodec GetCodec(string path)
    {
        return _codecs.TryGetCodec(path, out var codec)
            ? codec
            : throw new RecordConversionException($"No codec is registered for the file extension: path=\"{path}\".");
    }
}
