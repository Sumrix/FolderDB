using System;
using System.Collections.Generic;
using System.Text.Json.Serialization.Metadata;
using FolderDB.Codecs;
using FolderDB.FileStorage;
using FolderDB.Indexing.Persistence;
using FolderDB.Runtime;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FolderDB.Tests.TestSupport;

internal static class TestCollectionContext
{
    public static RecordCodecRegistry Codecs { get; } = new([new JsonCodec()]);

    public static CollectionContext<TKey, TRecord, TProjection> Create<TKey, TRecord, TProjection>(
        Func<TRecord, TKey> getKey,
        Func<TRecord, TProjection> createProjection,
        Func<TRecord, IEnumerable<string>> generateFileNames,
        IEqualityComparer<TKey> keyEqualityComparer,
        IComparer<TKey> keyComparer,
        RecordSchema<TRecord> schema,
        JsonTypeInfo<TKey> keyTypeInfo,
        JsonTypeInfo<TProjection> projectionTypeInfo)
        where TRecord : class
        where TKey : notnull
    {
        return new CollectionContext<TKey, TRecord, TProjection>
        {
            Name = typeof(TRecord).Name,
            GetKey = getKey,
            KeyComparer = keyComparer,
            KeyEqualityComparer = keyEqualityComparer,
            FileNameGenerator = generateFileNames,
            CreateProjection = createProjection,
            Schema = schema,
            KeyTypeInfo = keyTypeInfo,
            ProjectionTypeInfo = projectionTypeInfo,
            ProjectionVersion = 0,
        };
    }

    public static RecordStore<TKey, TRecord> CreateRecordStore<TKey, TRecord>(
        RecordSchema<TRecord> schema,
        IFileStore fileStore,
        RecordCodecRegistry? codecs = null)
    {
        return new RecordStore<TKey, TRecord>(new ResolvedRecordSchema<TRecord>(schema, codecs ?? Codecs), fileStore);
    }

    public static IndexedRecordWriter<TKey, TRecord, TProjection> CreateWriter<TKey, TRecord, TProjection>(
        string collectionPath,
        CollectionContext<TKey, TRecord, TProjection> context,
        RecordStore<TKey, TRecord> store)
        where TRecord : class
        where TKey : notnull
    {
        return new IndexedRecordWriter<TKey, TRecord, TProjection>(
            collectionPath,
            context,
            store,
            NullLogger<IndexedRecordWriter<TKey, TRecord, TProjection>>.Instance);
    }

    public static JsonCollectionIndexPersistence<TKey, TProjection> CreateJsonIndexPersistence<TKey, TProjection>(
        JsonTypeInfo<TKey> keyTypeInfo,
        JsonTypeInfo<TProjection> projectionTypeInfo,
        IEqualityComparer<TKey> keyEqualityComparer,
        Func<string, int?, bool>? isInSchemaVersionFormat = null)
        where TKey : notnull
    {
        return new JsonCollectionIndexPersistence<TKey, TProjection>(
            keyTypeInfo,
            projectionTypeInfo,
            keyEqualityComparer,
            projectionVersion: 0,
            isInSchemaVersionFormat ?? (static (_, _) => true),
            NullLoggerFactory.Instance.CreateLogger<JsonCollectionIndexPersistence<TKey, TProjection>>());
    }
}
