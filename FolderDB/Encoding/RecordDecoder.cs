using System;
using FolderDB.Infrastructure.Exceptions;

namespace FolderDB.Encoding;

internal class RecordDecoder<TFrom, TCurrent>(
    IRecordUpgrader<TFrom, TCurrent> upgrader,
    IRecordFormat<TFrom>? format)
    : IRecordDecoder<TCurrent>
{
    public Type? CodecType => format?.CodecType;

    /// <exception cref="RecordConversionException">
    /// <paramref name="document"/> cannot be read as <typeparamref name="TFrom"/>.
    ///
    /// -or-
    ///
    /// The upgrade to <typeparamref name="TCurrent"/> failed.
    /// </exception>
    public TCurrent Decode(IRecordDocument document)
    {
        try
        {
            var record = document.ReadRecord(format);
            return upgrader.Upgrade(record);
        }
        catch (RecordConversionException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new RecordConversionException(
                $"Failed to convert record from {typeof(TFrom).Name} to {typeof(TCurrent).Name}.",
                inner: ex);
        }
    }
}
