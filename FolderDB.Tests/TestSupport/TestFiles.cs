using System.IO;
using System.Threading.Tasks;
using FolderDB.Encoding;

namespace FolderDB.Tests.TestSupport;

// Writes record files through JsonCodec, the same way the library does, so the schema version
// is stored by the codec and not by a property of the record.
internal static class TestFiles
{
    public static async Task<string> ToJsonAsync<T>(T record, int? schemaVersion)
    {
        using var stream = new MemoryStream();
        await new JsonCodec().WriteAsync(stream, record, schemaVersion, format: null, TestContext.Current.CancellationToken);
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    public static async Task<string> WriteAsync<T>(string path, T record, int? schemaVersion)
    {
        var json = await ToJsonAsync(record, schemaVersion);
        await File.WriteAllTextAsync(path, json, TestContext.Current.CancellationToken);
        return path;
    }
}
