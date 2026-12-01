using System;
using System.Diagnostics.CodeAnalysis;

namespace FolderDB.Encoding;

/// <summary>
/// Represents a sequence of schema versions that can be extended with a later version
/// or built into a <see cref="RecordSchema{TRecord}"/>.
/// </summary>
/// <typeparam name="TCurrent">The record type of the latest schema version in the sequence.</typeparam>
public interface IRecordSchemaBuilder<TCurrent>
    where TCurrent : class
{
    /// <summary>
    /// Adds a later schema version whose records are upgraded from the latest schema version, with the default format.
    /// </summary>
    /// <remarks>
    /// The default format uses the default codec, which is the first codec in <see cref="StoreOptions.Codecs"/>.
    /// </remarks>
    /// <typeparam name="TNext">The record type of the added schema version.</typeparam>
    /// <param name="version">The added schema version.</param>
    /// <param name="upgrade">A function that converts a record of the latest schema version to a record of the added schema version.</param>
    /// <returns>A builder for the sequence that ends with the added schema version.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="upgrade"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="version"/> is less than or equal to the latest schema version.</exception>
    [RequiresUnreferencedCode(RecordSchema.ReflectionMessage)]
    [RequiresDynamicCode(RecordSchema.ReflectionMessage)]
    IRecordSchemaBuilder<TNext> UpgradeTo<TNext>(
        int version,
        Func<TCurrent, TNext> upgrade)
        where TNext : class;

    /// <summary>
    /// Adds a later schema version whose records are upgraded from the latest schema version, with the specified format.
    /// </summary>
    /// <typeparam name="TNext">The record type of the added schema version.</typeparam>
    /// <param name="version">The added schema version.</param>
    /// <param name="upgrade">A function that converts a record of the latest schema version to a record of the added schema version.</param>
    /// <param name="format">The format of the records of the added schema version.</param>
    /// <returns>A builder for the sequence that ends with the added schema version.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="upgrade"/> or <paramref name="format"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="version"/> is less than or equal to the latest schema version.</exception>
    IRecordSchemaBuilder<TNext> UpgradeTo<TNext>(
        int version,
        Func<TCurrent, TNext> upgrade,
        IRecordFormat<TNext> format)
        where TNext : class;

    /// <summary>
    /// Builds a schema from the sequence of schema versions.
    /// </summary>
    /// <returns>The created schema.</returns>
    RecordSchema<TCurrent> Build();
}
