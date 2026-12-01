using System;
using FolderDB.Infrastructure.Exceptions;

namespace FolderDB.Encoding;

/// <summary>
/// Defines methods for reading parsed record data.
/// </summary>
/// <remarks>
/// <para>
/// The record type depends on the schema version, so the caller reads the schema version first and then
/// reads the record with the format of that schema version.
/// </para>
/// <para>
/// Implementations parse the data once, in <see cref="IRecordCodec.OpenAsync"/>, and keep the parsed data in the
/// document, for example as a <see cref="System.Text.Json.JsonDocument"/> or a YAML node tree. The schema version
/// is read from the parsed data without creating the record, and the record is created only in
/// <see cref="ReadRecord{T}"/>. <see cref="IDisposable.Dispose"/> releases the parsed data but not the stream,
/// which belongs to the caller.
/// </para>
/// </remarks>
public interface IRecordDocument : IDisposable
{
    /// <summary>
    /// Reads the schema version stored in the data.
    /// </summary>
    /// <returns>The schema version, or <see langword="null"/> if the data stores none.</returns>
    /// <exception cref="RecordConversionException">
    /// The data stores a schema version that cannot be read.
    /// </exception>
    int? ReadSchemaVersion();

    /// <summary>
    /// Reads the record from the data.
    /// </summary>
    /// <typeparam name="T">The record type.</typeparam>
    /// <param name="format">The format of the record, or <see langword="null"/>.</param>
    /// <returns>The read record.</returns>
    /// <exception cref="RecordConversionException">
    /// The data cannot be converted to <typeparamref name="T"/>.
    /// </exception>
    T ReadRecord<T>(IRecordFormat<T>? format);
}