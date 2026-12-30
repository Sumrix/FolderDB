using System;
using FolderDB.FileStorage;
using FolderDB.Indexing.State;

namespace FolderDB.Tests;

public class RecordIndexStateTests
{
    [Fact]
    public void CurrentFile_WhenCommittedAndNewerErrorInfoFilesExist_PrefersCommittedFile()
    {
        var record = new RecordIndexState<string, string> { Key = "id-1" };
        AddFile(
            record,
            "committed.json",
            FileIndexStatus.Committed,
            new DateTime(2025, 01, 01, 0, 0, 0, DateTimeKind.Utc));
        AddFile(
            record,
            "unavailable.json",
            FileErrorReason.Unavailable,
            new DateTime(2025, 01, 01, 0, 0, 2, DateTimeKind.Utc));
        AddFile(
            record,
            "invalid.json",
            FileErrorReason.Invalid,
            new DateTime(2025, 01, 01, 0, 0, 3, DateTimeKind.Utc));

        Assert.Equal("committed.json", record.CurrentFile.FileName);
    }

    [Fact]
    public void CurrentFile_WhenOnlyErrorInfoFilesExist_PrefersUnavailableOverInvalid()
    {
        var record = new RecordIndexState<string, string> { Key = "id-1" };
        AddFile(
            record,
            "invalid.json",
            FileErrorReason.Invalid,
            new DateTime(2025, 01, 01, 0, 0, 3, DateTimeKind.Utc));
        AddFile(
            record,
            "unavailable.json",
            FileErrorReason.Unavailable,
            new DateTime(2025, 01, 01, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal("unavailable.json", record.CurrentFile.FileName);
    }

    [Fact]
    public void CurrentFile_WhenNewestFileHasTransientError_KeepsItCurrent()
    {
        var record = new RecordIndexState<string, string> { Key = "id-1" };
        AddFile(
            record,
            "older.json",
            FileIndexStatus.Committed,
            new DateTime(2025, 01, 01, 0, 0, 0, DateTimeKind.Utc));
        AddFile(
            record,
            "newest.json",
            FileErrorReason.Unavailable,
            new DateTime(2025, 01, 01, 0, 0, 1, DateTimeKind.Utc),
            FileErrorPersistence.Transient);

        Assert.Equal("newest.json", record.CurrentFile.FileName);
    }

    [Fact]
    public void CurrentFile_WhenStatusAndWriteTimeMatch_PrefersFirstFileName()
    {
        var record = new RecordIndexState<string, string> { Key = "id-1" };
        var timestamp = new DateTime(2025, 01, 01, 0, 0, 0, DateTimeKind.Utc);
        AddFile(record, "b.json", FileIndexStatus.Committed, timestamp);
        AddFile(record, "a.json", FileIndexStatus.Committed, timestamp);

        Assert.Equal("a.json", record.CurrentFile.FileName);
    }

    [Fact]
    public void RemoveFile_WhenFileIsLast_KeepsCurrentFile()
    {
        var record = new RecordIndexState<string, string> { Key = "id-1" };
        AddFile(record, "a.json", FileIndexStatus.Committed, DateTime.UnixEpoch);

        record.RemoveFile("a.json");

        Assert.Empty(record.Files);
        Assert.Equal("a.json", record.CurrentFile.FileName);
    }

    private static void AddFile(
        RecordIndexState<string, string> record,
        string fileName,
        FileIndexStatus status,
        DateTime lastWriteUtc)
    {
        record.SetFile(new FileIndexState<string, string>
        {
            RecordKey = record.Key,
            FileName = fileName,
            Status = status,
            Projection = status == FileIndexStatus.Committed ? fileName : null,
            Fingerprint = new FileFingerprint(lastWriteUtc, 1, true)
        });
    }

    private static void AddFile(
        RecordIndexState<string, string> record,
        string fileName,
        FileErrorReason errorReason,
        DateTime lastWriteUtc,
        FileErrorPersistence errorPersistence = FileErrorPersistence.Persistent)
    {
        record.SetFile(new FileIndexState<string, string>
        {
            RecordKey = record.Key,
            FileName = fileName,
            Status = FileIndexStatus.Committed,
            ErrorInfo = new FileErrorInfo(
                errorReason,
                errorPersistence,
                typeof(InvalidOperationException).FullName!,
                "ErrorInfo",
                0),
            Projection = null,
            Fingerprint = new FileFingerprint(lastWriteUtc, 1, true)
        });
    }
}
