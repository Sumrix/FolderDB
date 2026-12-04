using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.Infrastructure.Exceptions;

namespace FolderDB.Codecs;

/// <summary>
/// Defines methods for converting between records and bytes.
/// </summary>
public interface IRecordCodec
{
    /// <summary>
    /// Gets the file extension used for records converted with this codec.
    /// </summary>
    /// <remarks>
    /// The extension has the form returned by <see cref="Path.GetExtension(string)"/>, for example <c>.json</c>.
    /// <c>.tmp</c> is reserved for temporary files.
    /// </remarks>
    /// <returns>The file extension, including the period.</returns>
    string FileExtension { get; }

    /// <summary>
    /// Parses a <see cref="Stream"/> as data representing a single record into an <see cref="IRecordDocument"/>.
    /// </summary>
    /// <remarks>
    /// The caller owns the stream and keeps it open until the returned document is disposed.
    /// Implementations do not dispose the stream.
    /// </remarks>
    /// <param name="stream">The stream to read the record data from.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that returns the parsed <see cref="IRecordDocument"/>.</returns>
    /// <exception cref="OperationCanceledException">
    /// The cancellation token was canceled. This exception is stored into the returned task.
    /// </exception>
    /// <exception cref="RecordConversionException">
    /// The data in <paramref name="stream"/> is not valid in this codec's format.
    /// </exception>
    Task<IRecordDocument> OpenAsync(Stream stream, CancellationToken cancellationToken);

    /// <summary>
    /// Converts a record to bytes and writes them to a <see cref="Stream"/>.
    /// </summary>
    /// <remarks>
    /// The caller owns the stream. Implementations do not dispose the stream.
    /// </remarks>
    /// <typeparam name="TRecord">The record type.</typeparam>
    /// <param name="stream">The stream to write the record data to.</param>
    /// <param name="record">The record to convert.</param>
    /// <param name="schemaVersion">The schema version to write, or <see langword="null"/> to write none.</param>
    /// <param name="format">The format of the record, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous write operation.</returns>
    /// <exception cref="OperationCanceledException">
    /// The cancellation token was canceled. This exception is stored into the returned task.
    /// </exception>
    /// <exception cref="RecordConversionException">
    /// <paramref name="record"/> cannot be converted to bytes.
    /// </exception>
    Task WriteAsync<TRecord>(
        Stream stream,
        TRecord record,
        int? schemaVersion,
        IRecordFormat<TRecord>? format,
        CancellationToken cancellationToken);
}
