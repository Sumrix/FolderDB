using System.Text.Json.Serialization;
using FolderDB.Runtime;

namespace FolderDB.Tests.TestSupport;

[JsonSerializable(typeof(TestRecord))]
[JsonSerializable(typeof(PlainTestRecord))]
[JsonSerializable(typeof(PolymorphicTestRecord))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(NoProjection))]
internal partial class TestsJsonContext : JsonSerializerContext;
