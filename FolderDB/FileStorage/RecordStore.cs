using System;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.Encoding;
using FolderDB.Infrastructure.Exceptions;

namespace FolderDB.FileStorage;

internal sealed class RecordStore<TKey, TRecord>(RecordVersionMap<TRecord> versions, IFileStore store)
{
    public string CurrentFileExtension => versions.Current.Codec.FileExtension;

    public string? GetExpectedFileExtension(int? schemaVersion)
    {
        return versions.TryGetVersion(schemaVersion, out var version)
            ? version.Codec.FileExtension
            : null;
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
                if (!versions.TryGetVersion(schemaVersion, out var version))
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
                    versions.CurrentSchemaVersion,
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
                versions.CurrentSchemaVersion,
                versions.CurrentFormat,
                cancellationToken),
            cancellationToken);
    }

    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public Task<FileDeleteResult> DeleteAsync(string path, CancellationToken cancellationToken)
        => store.DeleteAsync(path, cancellationToken);

    /// <exception cref="RecordConversionException">No schema version uses the extension of <paramref name="path"/>.</exception>
    private IRecordCodec GetCodec(string path)
    {
        return versions.TryGetCodec(path, out var codec)
            ? codec
            : throw new RecordConversionException($"No schema version uses the file extension: path=\"{path}\".");
    }
}
