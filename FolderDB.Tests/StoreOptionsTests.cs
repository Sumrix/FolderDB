using System;
using FolderDB.Encoding;
using FolderDB.Tests.TestSupport;

namespace FolderDB.Tests;

public sealed class StoreOptionsTests
{
    [Fact]
    public void Codecs_Default_IsSingleJsonCodec()
    {
        var options = new StoreOptions();

        var codec = Assert.Single(options.Codecs);
        Assert.IsType<JsonCodec>(codec);
    }

    [Fact]
    public void Codecs_Set_CopiesList()
    {
        var json = new JsonCodec();
        IRecordCodec[] codecs = [json];
        var options = new StoreOptions { Codecs = codecs };

        codecs[0] = new AlternativeJsonCodec();

        Assert.Same(json, Assert.Single(options.Codecs));
    }

    [Theory]
    [InlineData(".json")]
    [InlineData(".a")]
    [InlineData(".json5")]
    public void Codecs_SetValidExtension_Accepts(string extension)
    {
        var codec = new ExtensionCodec(extension);
        var options = new StoreOptions { Codecs = [codec] };

        Assert.Same(codec, Assert.Single(options.Codecs));
    }

    [Fact]
    public void Codecs_SetNull_ThrowsArgumentNullException()
    {
        var options = new StoreOptions();

        Assert.Throws<ArgumentNullException>(() => options.Codecs = null!);
    }

    [Fact]
    public void Codecs_SetWithNullCodec_ThrowsArgumentNullException()
    {
        var options = new StoreOptions();

        Assert.Throws<ArgumentNullException>(() => options.Codecs = [new JsonCodec(), null!]);
    }

    [Fact]
    public void Codecs_SetEmpty_ThrowsArgumentException()
    {
        var options = new StoreOptions();

        Assert.Throws<ArgumentException>(() => options.Codecs = []);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("json")]
    [InlineData(".")]
    [InlineData(".tar.gz")]
    [InlineData("./a")]
    [InlineData(".a/b")]
    [InlineData(".a\0b")]
    [InlineData(".json ")]
    [InlineData(".tmp")]
    [InlineData(".TMP")]
    public void Codecs_SetInvalidExtension_ThrowsArgumentException(string? extension)
    {
        var options = new StoreOptions();

        Assert.Throws<ArgumentException>(() => options.Codecs = [new ExtensionCodec(extension)]);
    }

    [Fact]
    public void Codecs_SetDuplicateExtension_ThrowsArgumentException()
    {
        var options = new StoreOptions();

        Assert.Throws<ArgumentException>(() => options.Codecs = [new JsonCodec(), new ExtensionCodec(".JSON")]);
    }

    [Fact]
    public void Codecs_SetInvalid_KeepsPreviousValue()
    {
        var json = new JsonCodec();
        var options = new StoreOptions { Codecs = [json] };

        Assert.Throws<ArgumentException>(() => options.Codecs = [new ExtensionCodec(".tmp")]);

        Assert.Same(json, Assert.Single(options.Codecs));
    }
}
