using System;
using System.Text.Json.Serialization.Metadata;

namespace FolderDB.Codecs;

/// <summary>
/// Specifies that records of a type are converted by <see cref="JsonCodec"/> with the specified
/// JSON contract metadata.
/// </summary>
/// <typeparam name="T">The record type.</typeparam>
public class JsonFormat<T> : IRecordFormat<T>
{
    /// <summary>
    /// Gets the JSON contract metadata of the record type.
    /// </summary>
    /// <returns>The JSON contract metadata of the record type.</returns>
    public JsonTypeInfo<T> TypeInfo { get; }

    /// <inheritdoc/>
    public Type CodecType => typeof(JsonCodec);

    /// <summary>
    /// Initializes a new instance of the <see cref="JsonFormat{T}"/> class.
    /// </summary>
    /// <param name="typeInfo">The JSON contract metadata of the record type.</param>
    /// <exception cref="ArgumentNullException"><paramref name="typeInfo"/> is <see langword="null"/>.</exception>
    public JsonFormat(JsonTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        TypeInfo = typeInfo;
    }
}
