using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.Infrastructure.Exceptions;

namespace FolderDB.Encoding;

/// <summary>
/// Converts between records and UTF-8 encoded JSON.
/// </summary>
public class JsonCodec : IRecordCodec
{
    /// <summary>
    /// The name of the JSON property that stores the schema version.
    /// </summary>
    /// <remarks>
    /// The name is case-sensitive. Records should not have a JSON property with this name.
    /// </remarks>
    public const string SchemaVersionPropertyName = "_schemaVersion";
    private static JsonSerializerOptions? _reflectionOptions;
    private readonly JsonSerializerOptions? _options;

    /// <inheritdoc/>
    public string FileExtension => ".json";

    /// <summary>
    /// Initializes a new instance of the <see cref="JsonCodec"/> class.
    /// </summary>
    /// <param name="options">
    /// The options for records without a format, or <see langword="null"/> to use the defaults options.
    /// </param>
    public JsonCodec(JsonSerializerOptions? options = null)
    {
        _options = options ?? GetReflectionOptionsIfEnabled();
    }

    /// <summary>
    /// Creates a format for <typeparamref name="T"/> records from the specified JSON contract metadata.
    /// </summary>
    /// <typeparam name="T">The record type.</typeparam>
    /// <param name="typeInfo">The JSON contract metadata of the record type.</param>
    /// <returns>The created format.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="typeInfo"/> is <see langword="null"/>.</exception>
    public static JsonFormat<T> CreateFormat<T>(JsonTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return new JsonFormat<T>(typeInfo);
    }

    /// <summary>
    /// Creates a format for <typeparamref name="T"/> records from the JSON contract metadata
    /// resolved by the specified options.
    /// </summary>
    /// <typeparam name="T">The record type.</typeparam>
    /// <param name="options">
    /// The options to resolve the metadata, or <see langword="null"/> to use the default options.
    /// </param>
    /// <returns>The created format.</returns>
    /// <exception cref="ArgumentException"><typeparamref name="T"/> is not valid for serialization.</exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="options"/> does not specify a <see cref="JsonSerializerOptions.TypeInfoResolver"/> and
    /// reflection-based serialization is disabled.
    /// </exception>
    [RequiresUnreferencedCode("Uses reflection-based resolver via populateMissingResolver.")]
    [RequiresDynamicCode("May require runtime code generation for reflection-based serialization.")]
    public static JsonFormat<T> CreateFormat<T>(JsonSerializerOptions? options = null)
    {
        options ??= new JsonSerializerOptions();
        options.MakeReadOnly(populateMissingResolver: true);
        return new JsonFormat<T>((JsonTypeInfo<T>)options.GetTypeInfo(typeof(T)));
    }

    /// <inheritdoc/>
    public async Task<IRecordDocument> OpenAsync(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            return new JsonRecordDocument(document, this);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new RecordConversionException("Failed to parse a JSON record file.", inner: ex);
        }
    }

    /// <inheritdoc/>
    public async Task WriteAsync<TRecord>(
        Stream stream,
        TRecord record,
        int? schemaVersion,
        IRecordFormat<TRecord>? format,
        CancellationToken cancellationToken)
    {
        try
        {
            var typeInfo = ResolveTypeInfo(format);
            if (schemaVersion is not { } version)
            {
                await JsonSerializer.SerializeAsync(stream, record, typeInfo, cancellationToken);
                return;
            }

            var element = JsonSerializer.SerializeToElement(record, typeInfo);
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new RecordConversionException(
                    $"Versioned record is not a JSON object: type={typeof(TRecord).Name} valueKind={element.ValueKind}.");
            }

            var writerOptions = new JsonWriterOptions
            {
                Indented = typeInfo.Options.WriteIndented,
                Encoder = typeInfo.Options.Encoder,
            };
            await using var writer = new Utf8JsonWriter(stream, writerOptions);
            // System.Text.Json requires metadata properties such as $type and $id to come first,
            // so the schema version is written right after them.
            writer.WriteStartObject();
            var versionWritten = false;
            foreach (var property in element.EnumerateObject())
            {
                if (property.NameEquals(SchemaVersionPropertyName))
                {
                    continue;
                }

                if (!versionWritten && !property.Name.StartsWith('$'))
                {
                    writer.WriteNumber(SchemaVersionPropertyName, version);
                    versionWritten = true;
                }

                property.WriteTo(writer);
            }

            if (!versionWritten)
            {
                writer.WriteNumber(SchemaVersionPropertyName, version);
            }

            writer.WriteEndObject();
            await writer.FlushAsync(cancellationToken);
        }
        catch (RecordConversionException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new RecordConversionException(
                $"Failed to encode a JSON record: type={typeof(TRecord).Name}.",
                inner: ex);
        }
    }

    /// <exception cref="RecordConversionException">The document cannot be converted to <typeparamref name="T"/>.</exception>
    internal T Deserialize<T>(JsonDocument document, IRecordFormat<T>? format)
    {
        try
        {
            return document.Deserialize(ResolveTypeInfo(format))
                ?? throw new RecordConversionException($"JSON record is null: type={typeof(T).Name}.");
        }
        catch (RecordConversionException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new RecordConversionException($"Failed to deserialize a JSON record: type={typeof(T).Name}.", inner: ex);
        }
    }

    /// <exception cref="InvalidOperationException">
    /// <paramref name="format"/> belongs to another codec.
    /// </exception>
    /// <exception cref="RecordConversionException">
    /// <paramref name="format"/> is <see langword="null"/> and reflection-based serialization is disabled.
    /// </exception>
    /// <remarks>
    /// Also exceptions from:
    /// <see cref="JsonSerializerOptions.GetTypeInfo(Type)"/>.
    /// </remarks>
    private JsonTypeInfo<T> ResolveTypeInfo<T>(IRecordFormat<T>? format)
    {
        if (format is JsonFormat<T> jsonFormat)
        {
            return jsonFormat.TypeInfo;
        }

        if (format is not null)
        {
            throw new InvalidOperationException(
                $"Record format belongs to another codec: type={typeof(T).Name} format={format.GetType().Name} codecType={format.CodecType.Name}.");
        }

        if (_options is null)
        {
            throw new RecordConversionException(
                $"Schema version has no format and reflection-based serialization is disabled: type={typeof(T).Name}.");
        }

        return (JsonTypeInfo<T>)_options.GetTypeInfo(typeof(T));
    }

    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026",
        Justification = "Reflection is used only when JsonSerializer.IsReflectionEnabledByDefault is true.")]
    [UnconditionalSuppressMessage(
        "AOT",
        "IL3050",
        Justification = "Reflection is used only when JsonSerializer.IsReflectionEnabledByDefault is true.")]
    private static JsonSerializerOptions? GetReflectionOptionsIfEnabled()
    {
        if (!JsonSerializer.IsReflectionEnabledByDefault)
        {
            return null;
        }

        if (_reflectionOptions is null)
        {
            var options = new JsonSerializerOptions();
            options.MakeReadOnly(populateMissingResolver: true);
            _reflectionOptions = options;
        }

        return _reflectionOptions;
    }
}
