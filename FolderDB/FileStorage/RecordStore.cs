using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.Codecs;

namespace FolderDB.FileStorage;

internal sealed class RecordStore<TKey, TRecord>(ResolvedRecordSchema<TRecord> schema, IFileStore store)
{
    public string CurrentFileExtension => schema.Current.Codec.FileExtension;

    public bool IsInCurrentFormat(string path)
    {
        return string.Equals(Path.GetExtension(path), CurrentFileExtension, StringComparison.OrdinalIgnoreCase);
    }

    public bool IsInSchemaVersionFormat(string path, int? schemaVersion)
    {
        return schema.TryGetVersion(schemaVersion, out var version) &&
               string.Equals(Path.GetExtension(path), version.Codec.FileExtension, StringComparison.OrdinalIgnoreCase);
    }

    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public Task<FileReadResult<RecordReadResult<TRecord>>> ReadAsync(string path, CancellationToken cancellationToken)
    {
        return store.ReadAsync(
            path,
            async stream =>
            {
                var codec = GetCodec(path);
                using var document = await codec.OpenAsync(stream, cancellationToken);

                var schemaVersion = document.ReadSchemaVersion();
                if (!schema.TryGetVersion(schemaVersion, out var version))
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
                    schema.CurrentSchemaVersion,
                    record);
            },
            cancellationToken);
    }

    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public Task<FileWriteResult> WriteAsync(string path, TRecord record, CancellationToken cancellationToken)
    {
        return store.WriteAsync(
            path,
            stream => GetCodec(path).WriteAsync(
                stream,
                record,
                schema.CurrentSchemaVersion,
                schema.CurrentFormat,
                cancellationToken),
            cancellationToken);
    }

    public IFileCreator BeginCreate(string directoryPath, TRecord record, CancellationToken cancellationToken)
    {
        var codec = schema.Current.Codec;
        return store.BeginCreate(
            directoryPath,
            stream => codec.WriteAsync(
                stream,
                record,
                schema.CurrentSchemaVersion,
                schema.CurrentFormat,
                cancellationToken));
    }

    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public Task<FileDeleteResult> DeleteAsync(string path, CancellationToken cancellationToken)
        => store.DeleteAsync(path, cancellationToken);

    /// <exception cref="RecordConversionException">No schema version uses the extension of <paramref name="path"/>.</exception>
    private IRecordCodec GetCodec(string path)
    {
        return schema.TryGetCodec(path, out var codec)
            ? codec
            : throw new RecordConversionException($"No schema version uses the file extension: path=\"{path}\".");
    }
}
