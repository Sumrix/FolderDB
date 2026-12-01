namespace FolderDB.Tests.TestSupport;

public sealed record TestRecord(string Id, string Value) : IRecord<string>;
