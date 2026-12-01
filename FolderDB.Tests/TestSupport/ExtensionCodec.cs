using FolderDB.Encoding;

namespace FolderDB.Tests.TestSupport;

// The JSON codec under any extension, including extensions that StoreOptions rejects.
internal sealed class ExtensionCodec(string? extension) : JsonCodec, IRecordCodec
{
    string IRecordCodec.FileExtension => extension!;
}
