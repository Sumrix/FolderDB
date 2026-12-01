using System;

namespace FolderDB.Encoding;

/// <summary>
/// Defines which codec converts records of a type and how it converts them.
/// </summary>
/// <typeparam name="T">The record type.</typeparam>
public interface IRecordFormat<T>
{
    /// <summary>
    /// Gets the type of the codec that converts records in this format.
    /// </summary>
    Type CodecType { get; }
}
