using System;

namespace FolderDB.Codecs;

internal class RecordDecoder<TFrom, TCurrent>(
    Func<TFrom, TCurrent> upgrade,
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
            return upgrade(record);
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
