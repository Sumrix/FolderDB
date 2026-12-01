using System.Text.Json;
using FolderDB.Infrastructure.Exceptions;

namespace FolderDB.Encoding;

internal class JsonRecordDocument(JsonDocument document, JsonCodec codec) : IRecordDocument
{
    public int? ReadSchemaVersion()
    {
        var root = document.RootElement;
        return root.ValueKind == JsonValueKind.Object &&
               root.TryGetProperty(JsonCodec.SchemaVersionPropertyName, out var element) &&
               element.ValueKind == JsonValueKind.Number &&
               element.TryGetInt32(out var version)
            ? version
            : null;
    }

    /// <exception cref="RecordConversionException">The document cannot be converted to <typeparamref name="T"/>.</exception>
    public T ReadRecord<T>(IRecordFormat<T>? format)
    {
        return codec.Deserialize(document, format);
    }

    public void Dispose()
    {
        document.Dispose();
    }
}
