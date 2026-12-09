using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.Indexing.State;
using FolderDB.Infrastructure.Logging;
using Microsoft.Extensions.Logging;

namespace FolderDB.Indexing.Persistence;

internal class JsonCollectionIndexPersistence<TKey, TProjection>
    where TKey : notnull
{
    private readonly JsonTypeInfo<TKey> _keyTypeInfo;
    private readonly JsonTypeInfo<TProjection> _projectionTypeInfo;
    private readonly IEqualityComparer<TKey> _keyEqualityComparer;
    private readonly int? _projectionVersion;
    private readonly Func<string, int?, bool> _isInSchemaVersionFormat;
    private readonly ILogger<JsonCollectionIndexPersistence<TKey, TProjection>> _logger;

    public JsonCollectionIndexPersistence(
        JsonTypeInfo<TKey> keyTypeInfo,
        JsonTypeInfo<TProjection> projectionTypeInfo,
        IEqualityComparer<TKey> keyEqualityComparer,
        int? projectionVersion,
        Func<string, int?, bool> isInSchemaVersionFormat,
        ILogger<JsonCollectionIndexPersistence<TKey, TProjection>> logger)
    {
        ArgumentNullException.ThrowIfNull(keyTypeInfo);
        ArgumentNullException.ThrowIfNull(projectionTypeInfo);
        ArgumentNullException.ThrowIfNull(keyEqualityComparer);
        ArgumentNullException.ThrowIfNull(isInSchemaVersionFormat);
        ArgumentNullException.ThrowIfNull(logger);

        _keyTypeInfo = keyTypeInfo;
        _projectionTypeInfo = projectionTypeInfo;
        _keyEqualityComparer = keyEqualityComparer;
        _projectionVersion = projectionVersion;
        _isInSchemaVersionFormat = isInSchemaVersionFormat;
        _logger = logger;
    }

    public async Task<CollectionIndexState<TKey, TProjection>?> LoadIfExistsAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var _ = _logger.BeginMethodScope();

        _logger.LogTrace("Loading: file=\"{Path}\"", path);

        try
        {
            var rawDto = await LoadDtoAsync(path, cancellationToken);
            if (rawDto?.ProjectionVersion != _projectionVersion)
            {
                _logger.LogDebug(
                    "Index file is outdated, starting without cached state: file=\"{Path}\" savedVersion={SavedVersion} currentVersion={CurrentVersion}",
                    path, rawDto?.ProjectionVersion, _projectionVersion);
                return null;
            }

            var state = BuildStateFromDto(rawDto);
            _logger.LogDebug("Starting with loaded state: file=\"{Path}\" records={Records}", path, state.Records.Count);
            return state;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            _logger.LogTrace("Index file not found, starting without cached state: file=\"{Path}\"", path);
            return null;
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Failed to load index state from file: file=\"{Path}\"", path);
            return null;
        }
    }

    public byte[] SerializeToBytes(CollectionIndexState<TKey, TProjection> state)
    {
        ArgumentNullException.ThrowIfNull(state);

        using var _ = _logger.BeginMethodScope();

        try
        {
            var dto = BuildDtoFromState(state);
            return JsonSerializer.SerializeToUtf8Bytes(dto, IndexDtoJsonContext.Default.IndexDto);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Failed to serialize index state to bytes");
            throw;
        }
    }

    private async Task<IndexDto?> LoadDtoAsync(string path, CancellationToken cancellationToken)
    {
        using var _ = _logger.BeginMethodScope();

        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var dto = await JsonSerializer.DeserializeAsync(fs, IndexDtoJsonContext.Default.IndexDto, cancellationToken);
        _logger.LogTrace(
            "Loaded: file=\"{Path}\" records={Records} projectionVersion={ProjectionVersion}",
            path, dto?.Records.Length ?? 0, dto?.ProjectionVersion);

        return dto;
    }

    private IndexDto BuildDtoFromState(CollectionIndexState<TKey, TProjection> state)
    {
        var dtoRecords = (
            from record in state.Records.Values
            let files = record.Files.Values
                .Select(entry => entry.State)
                .Where(file => file.Status != FileIndexStatus.Reserved)
                .ToDictionary(
                    file => file.FileName,
                    file => new FileDto(
                        file.Status == FileIndexStatus.Committed
                            ? JsonSerializer.SerializeToUtf8Bytes(file.Projection!, _projectionTypeInfo)
                            : null,
                        file.Fingerprint,
                        file.Status,
                        file.ErrorInfo,
                        file.SchemaVersion))
            where files.Count != 0
            let keyBytes = JsonSerializer.SerializeToUtf8Bytes(record.Key, _keyTypeInfo)
            select new RecordDto(keyBytes, files)
        ).ToArray();

        return new IndexDto(dtoRecords, _projectionVersion);
    }

    private CollectionIndexState<TKey, TProjection> BuildStateFromDto(IndexDto? dto)
    {
        using var __ = _logger.BeginMethodScope();

        var state = new CollectionIndexState<TKey, TProjection>(_keyEqualityComparer);

        if (dto?.Records is null)
            return state;

        foreach (var recordDto in dto.Records)
        {
            if (recordDto.Files.Count == 0)
                continue;

            var key = JsonSerializer.Deserialize(recordDto.Key, _keyTypeInfo);

            if (key is null)
            {
                _logger.LogWarning("Skipping index DTO record with null key");
                continue;
            }

            var record = state.Records.GetOrAdd(key, static k => new RecordIndexState<TKey, TProjection> { Key = k });

            foreach (var (fileName, fileDto) in recordDto.Files)
            {
                if (string.IsNullOrWhiteSpace(fileName))
                    continue;

                if (state.Files.ContainsKey(fileName))
                    continue;

                // The index may be saved with another schema or other codecs. A file that is no longer
                // in the format of its schema version is left out, and the rescan reads it as a new file.
                if (!_isInSchemaVersionFormat(fileName, fileDto.SchemaVersion))
                {
                    _logger.LogDebug(
                        "Skipping indexed file not in the format of its schema version: file=\"{File}\" schemaVersion={SchemaVersion}",
                        fileName,
                        fileDto.SchemaVersion);
                    continue;
                }

                var projection = fileDto.Status == FileIndexStatus.Committed
                    ? JsonSerializer.Deserialize(fileDto.Projection, _projectionTypeInfo)
                    : default;

                var file = new FileIndexEntry<TKey, TProjection>
                {
                    State = new FileIndexState<TKey, TProjection>
                    {
                        Record = record,
                        FileName = fileName,
                        Status = fileDto.Status,
                        ErrorInfo = fileDto.ErrorInfo,
                        Projection = projection,
                        Fingerprint = fileDto.Fingerprint,
                        SchemaVersion = fileDto.SchemaVersion
                    }
                };

                state.Files[fileName] = file;
                record.Files[fileName] = file;
            }
        }

        foreach (var (key, record) in state.Records)
        {
            if (record.Files.Count == 0)
            {
                state.Records.TryRemove(key, out _);
                continue;
            }

            record.RecalculateCurrent();
        }

        return state;
    }
}
