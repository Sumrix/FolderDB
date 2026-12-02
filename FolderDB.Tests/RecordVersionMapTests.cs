using FolderDB.Encoding;
using FolderDB.FileStorage;
using FolderDB.Tests.TestSupport;

namespace FolderDB.Tests;

public sealed class RecordVersionMapTests
{
    [Fact]
    public void Constructor_WithoutVersioning_KeepsOnlyExtensionOfItsCodec()
    {
        var versions = new RecordVersionMap<TestRecord>(
            RecordSchema.WithoutVersioning(JsonCodec.CreateFormat(TestsJsonContext.Default.TestRecord)),
            new RecordCodecRegistry([new JsonCodec(), new AlternativeJsonCodec()]));

        Assert.Equal([".json"], versions.FileExtensions);
        Assert.True(versions.IsSupportedFile("record.JSON"));
        Assert.False(versions.IsSupportedFile("record.alt"));
    }

    [Fact]
    public void Constructor_Versioned_KeepsExtensionsOfAllVersions()
    {
        var versions = new RecordVersionMap<TestRecord>(
            RecordSchema
                .StartWith(0, JsonCodec.CreateFormat(TestsJsonContext.Default.TestRecord))
                .UpgradeTo(
                    1,
                    record => record,
                    new AlternativeJsonFormat<TestRecord>(TestsJsonContext.Default.TestRecord))
                .Build(),
            new RecordCodecRegistry([new JsonCodec(), new AlternativeJsonCodec(), new ExtensionCodec(".other")]));

        Assert.Equivalent(new[] { ".json", ".alt" }, versions.FileExtensions, strict: true);
        Assert.Equal(1, versions.CurrentSchemaVersion);
        Assert.Equal(".alt", versions.Current.Codec.FileExtension);
    }
}
