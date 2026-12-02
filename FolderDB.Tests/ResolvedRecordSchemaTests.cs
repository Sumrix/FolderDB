using FolderDB.Encoding;
using FolderDB.Tests.TestSupport;

namespace FolderDB.Tests;

public sealed class ResolvedRecordSchemaTests
{
    [Fact]
    public void Constructor_WithoutVersioning_KeepsOnlyExtensionOfItsCodec()
    {
        var schema = new ResolvedRecordSchema<TestRecord>(
            RecordSchema.WithoutVersioning(JsonCodec.CreateFormat(TestsJsonContext.Default.TestRecord)),
            new RecordCodecRegistry([new JsonCodec(), new AlternativeJsonCodec()]));

        Assert.Equal([".json"], schema.FileExtensions);
        Assert.True(schema.IsSupportedFile("record.JSON"));
        Assert.False(schema.IsSupportedFile("record.alt"));
    }

    [Fact]
    public void Constructor_Versioned_KeepsExtensionsOfAllVersions()
    {
        var schema = new ResolvedRecordSchema<TestRecord>(
            RecordSchema
                .StartWith(0, JsonCodec.CreateFormat(TestsJsonContext.Default.TestRecord))
                .UpgradeTo(
                    1,
                    record => record,
                    new AlternativeJsonFormat<TestRecord>(TestsJsonContext.Default.TestRecord))
                .Build(),
            new RecordCodecRegistry([new JsonCodec(), new AlternativeJsonCodec(), new ExtensionCodec(".other")]));

        Assert.Equivalent(new[] { ".json", ".alt" }, schema.FileExtensions, strict: true);
        Assert.Equal(1, schema.CurrentSchemaVersion);
        Assert.Equal(".alt", schema.Current.Codec.FileExtension);
    }

    [Fact]
    public void Constructor_StartingUnversioned_KeepsExtensionOfUnversionedVersion()
    {
        var schema = new ResolvedRecordSchema<TestRecord>(
            RecordSchema
                .StartWith(null, JsonCodec.CreateFormat(TestsJsonContext.Default.TestRecord))
                .UpgradeTo(
                    1,
                    record => record,
                    new AlternativeJsonFormat<TestRecord>(TestsJsonContext.Default.TestRecord))
                .Build(),
            new RecordCodecRegistry([new JsonCodec(), new AlternativeJsonCodec()]));

        Assert.Equivalent(new[] { ".json", ".alt" }, schema.FileExtensions, strict: true);
        Assert.True(schema.TryGetVersion(null, out var unversioned));
        Assert.Null(unversioned.SchemaVersion);
        Assert.Equal(".json", unversioned.Codec.FileExtension);
    }
}
