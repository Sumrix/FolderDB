using System;
using FolderDB.FileStorage;
using FolderDB.Indexing.State;
using FolderDB.Infrastructure.Helpers;

namespace FolderDB.Indexing.Reconciliation;

internal class FileUpdateDecisionMaker<TKey, TRecord, TProjection>(int currentSchemaVersion)
{
    public FileUpdateIntent MakePreReadIntent(
        string fileName,
        FileFingerprintResult fingerprintResult,
        IReadOnlyFileIndexState<TKey, TProjection>? indexedState)
    {
        if (!fingerprintResult.IsSuccess || !fingerprintResult.Fingerprint.Value.Exists)
        {
            return FileUpdateIntent.DoNothing;
        }

        if (indexedState is null ||
            indexedState.ErrorInfo is not null ||
            indexedState.Fingerprint != fingerprintResult.Fingerprint.Value)
        {
            return FileUpdateIntent.ReadFile;
        }

        var isCurrentFile = PathHelper.OSDependedPathComparer.Equals(
            fileName,
            indexedState.Record.CurrentFile.FileName);
        return indexedState.SchemaVersion != currentSchemaVersion && isCurrentFile
            ? FileUpdateIntent.ReadFile
            : FileUpdateIntent.DoNothing;
    }

    public FileUpdateIntent MakePostReadIntent(
        FileReadResult<RecordReadResult<TRecord>> readResult)
    {
        return readResult.IsSuccess &&
               readResult.Value.SourceSchemaVersion != readResult.Value.TargetSchemaVersion
            ? FileUpdateIntent.UpdateIfCurrentFile
            : FileUpdateIntent.DoNothing;
    }

    public FileUpdateDecision MakeDecision(FileUpdateIntent intent, bool isCurrentFile)
    {
        return intent switch
        {
            FileUpdateIntent.DoNothing => FileUpdateDecision.DoNothing,
            FileUpdateIntent.UpdateIfCurrentFile when isCurrentFile => FileUpdateDecision.UpdateFile,
            FileUpdateIntent.UpdateIfCurrentFile => FileUpdateDecision.DoNothing,
            FileUpdateIntent.ReadFile => throw new ArgumentOutOfRangeException(
                nameof(intent),
                intent,
                "A read intent must be resolved before making a file update decision."),
            _ => throw new ArgumentOutOfRangeException(nameof(intent), intent, null)
        };
    }
}
