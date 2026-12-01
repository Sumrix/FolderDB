using System;
using FolderDB.Infrastructure.Exceptions;

namespace FolderDB.Encoding;

internal interface IRecordDecoder<out TRecord>
{
    Type? CodecType { get; }

    /// <exception cref="RecordConversionException">
    /// <paramref name="document"/> cannot be converted to <typeparamref name="TRecord"/>.
    /// </exception>
    TRecord Decode(IRecordDocument document);
}
