using FolderDB.Encoding;

namespace FolderDB.Tests.TestSupport;

// The JSON codec under another extension: a second registered format without a second serializer.
internal sealed class AlternativeJsonCodec : JsonCodec, IRecordCodec
{
    public new string FileExtension => ".alt";
}
