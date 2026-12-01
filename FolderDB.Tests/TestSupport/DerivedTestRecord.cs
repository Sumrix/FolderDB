namespace FolderDB.Tests.TestSupport;

public sealed record DerivedTestRecord(string Id, string Value) : PolymorphicTestRecord(Id);
