using System.IO;
using System.Threading.Tasks;
using FolderDB.Encoding;
using FolderDB.Tests.TestSupport;

namespace FolderDB.Tests;

public sealed class JsonCodecTests
{
    [Fact]
    public async Task WriteAsync_PolymorphicRecordWithSchemaVersion_WritesVersionAfterMetadataAndRoundTrips()
    {
        var codec = new JsonCodec();
        var format = JsonCodec.CreateFormat(TestsJsonContext.Default.PolymorphicTestRecord);
        PolymorphicTestRecord record = new DerivedTestRecord("id-1", "value");
        using var stream = new MemoryStream();

        await codec.WriteAsync(stream, record, 3, format, TestContext.Current.CancellationToken);

        var json = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        Assert.StartsWith("""{"$type":"derived","_schemaVersion":3,""", json);

        stream.Position = 0;
        using var document = await codec.OpenAsync(stream, TestContext.Current.CancellationToken);
        Assert.Equal(3, document.ReadSchemaVersion());
        Assert.Equal(record, document.ReadRecord(format));
    }
}
