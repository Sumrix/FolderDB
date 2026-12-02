using System;
using System.Diagnostics.CodeAnalysis;

namespace FolderDB.Encoding;

/// <summary>
/// Provides methods for creating <see cref="RecordSchema{TRecord}"/> instances.
/// </summary>
public static class RecordSchema
{
    internal const string ReflectionMessage =
        "A schema step without a format makes the codec resolve the record type through reflection.";

    /// <summary>
    /// Creates a schema for a record type that does not use schema versions, with the default format.
    /// </summary>
    /// <remarks>
    /// The default format uses the default codec, which is the first codec in <see cref="StoreOptions.Codecs"/>.
    /// </remarks>
    /// <typeparam name="T">The record type.</typeparam>
    /// <returns>The created schema.</returns>
    [RequiresUnreferencedCode(ReflectionMessage)]
    [RequiresDynamicCode(ReflectionMessage)]
    public static RecordSchema<T> WithoutVersioning<T>()
    {
        return new RecordSchema<T>(null);
    }

    /// <summary>
    /// Creates a schema for a record type that does not use schema versions, with the specified format.
    /// </summary>
    /// <typeparam name="T">The record type.</typeparam>
    /// <param name="format">The format of the records.</param>
    /// <returns>The created schema.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="format"/> is <see langword="null"/>.</exception>
    public static RecordSchema<T> WithoutVersioning<T>(IRecordFormat<T> format)
    {
        ArgumentNullException.ThrowIfNull(format);
        return new RecordSchema<T>(format);
    }

    /// <summary>
    /// Starts a schema for a record type that uses schema versions, with the default format.
    /// </summary>
    /// <remarks>
    /// The default format uses the default codec, which is the first codec in <see cref="StoreOptions.Codecs"/>.
    /// </remarks>
    /// <typeparam name="T">The record type of the first schema version.</typeparam>
    /// <param name="version">
    /// The first schema version, or <see langword="null"/> if its files had no schema version.
    /// </param>
    /// <returns>A builder for adding later schema versions.</returns>
    [RequiresUnreferencedCode(ReflectionMessage)]
    [RequiresDynamicCode(ReflectionMessage)]
    public static IRecordSchemaBuilder<T> StartWith<T>(int? version)
        where T : class
    {
        return new RecordSchemaBuilderStep<T, T>(version, null, null, null);
    }

    /// <summary>
    /// Starts a schema for a record type that uses schema versions, with the specified format.
    /// </summary>
    /// <typeparam name="T">The record type of the first schema version.</typeparam>
    /// <param name="version">
    /// The first schema version, or <see langword="null"/> if its files had no schema version.
    /// </param>
    /// <param name="format">The format of the records of the first schema version.</param>
    /// <returns>A builder for adding later schema versions.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="format"/> is <see langword="null"/>.</exception>
    public static IRecordSchemaBuilder<T> StartWith<T>(int? version, IRecordFormat<T> format)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(format);
        return new RecordSchemaBuilderStep<T, T>(version, null, null, format);
    }
}
