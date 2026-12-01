using System.Text.Json.Serialization;

namespace FolderDB.Tests.TestSupport;

[JsonPolymorphic]
[JsonDerivedType(typeof(DerivedTestRecord), "derived")]
public record PolymorphicTestRecord(string Id);
