using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FolderDB.FileStorage;
using FolderDB.Indexing.Scopes;
using FolderDB.Indexing.State;
using FolderDB.Infrastructure.Exceptions;
using FolderDB.Infrastructure.Helpers;
using Microsoft.Extensions.Logging;

namespace FolderDB.Runtime;

// Writes and deletes record files together with their index state. Every method runs inside the
// key lock already held by the caller through the passed RecordScope.
internal class IndexedRecordWriter<TKey, TRecord, TProjection>(
    string collectionPath,
    CollectionContext<TKey, TRecord, TProjection> context,
    RecordStore<TKey, TRecord> store,
    ILogger<IndexedRecordWriter<TKey, TRecord, TProjection>> logger)
    where TRecord : class
    where TKey : notnull
{
    /// <exception cref="FileNameGenerationException">
    /// The configured <see cref="CollectionDefinition{TKey, TRecord}.FileNames"/> threw.
    ///
    /// -or-
    ///
    /// The generator produced a candidate that is <see langword="null"/>, empty, or consists only of white-space characters,
    /// too long, or contains one or more of the invalid characters defined in <see cref="Path.GetInvalidFileNameChars"/>.
    ///
    /// -or-
    ///
    /// The generator ran out of candidates.
    ///
    /// -or-
    ///
    /// The generator repeated a candidate.
    /// </exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public async Task<OperationResult> UpsertAsync(
        RecordScope<TKey, TRecord, TProjection> recordScope,
        TRecord record,
        CancellationToken cancellationToken)
    {
        if (!recordScope.TryGetState(out var recordState))
        {
            return await InsertAsync(recordScope, record, cancellationToken);
        }

        var fileName = recordState.CurrentFileName;
        if (!string.Equals(Path.GetExtension(fileName), store.CurrentFileExtension, StringComparison.OrdinalIgnoreCase))
        {
            var insertResult = await InsertAsync(recordScope, record, cancellationToken);
            if (!insertResult.IsSuccess)
            {
                return insertResult;
            }

            var deleteResult = await DeleteFileAsync(recordScope, fileName, cancellationToken);
            if (!deleteResult.IsSuccess)
            {
                logger.LogWarning(
                    "Upsert applied to new format file, old file not deleted: key={Key} oldFile=\"{OldFile}\" file=\"{File}\" errorReason={ErrorReason} errorPersistence={ErrorPersistence}",
                    recordScope.Key,
                    fileName,
                    insertResult.FileName,
                    deleteResult.Error!.Reason,
                    deleteResult.Error.Persistence);
                return insertResult;
            }

            logger.LogDebug(
                "Upsert moved record to current format: key={Key} oldFile=\"{OldFile}\" file=\"{File}\"",
                recordScope.Key,
                fileName,
                insertResult.FileName);
            return insertResult;
        }

        var currentPath = Path.Combine(collectionPath, fileName);
        var writeResult = await store.WriteAsync(currentPath, record, cancellationToken);

        if (writeResult.Error != null)
        {
            logger.LogWarning(
                "Upsert write failed: key={Key} file=\"{File}\" errorReason={ErrorReason} errorPersistence={ErrorPersistence}",
                recordScope.Key,
                fileName,
                writeResult.Error.Reason,
                writeResult.Error.Persistence);
            return new OperationResult(writeResult.Error, fileName);
        }

        var upsertResult = recordScope.Upsert(
            fileName,
            writeResult.Fingerprint!.Value,
            context.Schema.CurrentSchemaVersion,
            record);
        if (upsertResult == IndexOperationResult.BlockedByAnotherKey)
        {
            // Impossible scenario since the file is locked
            throw new InvalidOperationException($"Failed to upsert record key '{recordScope.Key}' to existing file '{fileName}'.");
        }

        logger.LogDebug("Upsert applied to current file: key={Key} file=\"{File}\"", recordScope.Key, fileName);
        return new OperationResult(null, fileName);
    }

    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public async Task<OperationResult> DeleteAsync(
        RecordScope<TKey, TRecord, TProjection> recordScope,
        CancellationToken cancellationToken)
    {
        var key = recordScope.Key;
        if (!recordScope.TryGetState(out var recordState))
        {
            logger.LogTrace("Delete miss in index: key={Key}", key);
            return OperationResult.Success;
        }

        // The current file goes last: if a delete fails midway, the record keeps its current state
        // instead of falling back to an older duplicate file.
        var currentFileName = recordState.CurrentFileName;
        var fileNames = recordState.Files.Keys
            .Where(fileName => !PathHelper.OSDependedPathComparer.Equals(fileName, currentFileName))
            .Append(currentFileName)
            .ToArray();
        foreach (var fileName in fileNames)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var deleteResult = await DeleteFileAsync(recordScope, fileName, cancellationToken);
            if (!deleteResult.IsSuccess)
            {
                logger.LogError(
                    "Delete failed: key={Key} file=\"{File}\" errorReason={ErrorReason} errorPersistence={ErrorPersistence}",
                    key,
                    fileName,
                    deleteResult.Error.Reason,
                    deleteResult.Error.Persistence);
                return deleteResult;
            }
        }

        logger.LogDebug("Delete applied: key={Key} files={Files}", key, fileNames.Length);
        return new OperationResult(null, currentFileName);
    }

    /// <exception cref="FileNameGenerationException">
    /// The configured <see cref="CollectionDefinition{TKey, TRecord}.FileNames"/> threw.
    ///
    /// -or-
    ///
    /// The generator produced a candidate that is <see langword="null"/>, empty, or consists only of white-space characters,
    /// too long, or contains one or more of the invalid characters defined in <see cref="Path.GetInvalidFileNameChars"/>.
    ///
    /// -or-
    ///
    /// The generator ran out of candidates.
    ///
    /// -or-
    ///
    /// The generator repeated a candidate.
    /// </exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    private async Task<OperationResult> InsertAsync(
        RecordScope<TKey, TRecord, TProjection> recordScope,
        TRecord record,
        CancellationToken cancellationToken)
    {
        HashSet<string>? triedFileNames = null;
        using var iterator = CreateFileNameIterator(recordScope.Key, record);
        for (var attempt = 1; ; attempt++)
        {
            if (!MoveNextFileNameCandidate(recordScope.Key, iterator))
            {
                throw new FileNameGenerationException($"Unable to reserve a file name for record key '{recordScope.Key}'.");
            }

            var reservedFileName = BuildFileName(recordScope.Key, iterator.Current);
            if (!recordScope.TryReserveFileName(reservedFileName))
            {
                triedFileNames ??= new HashSet<string>(PathHelper.OSDependedPathComparer);
                if (!triedFileNames.Add(reservedFileName))
                {
                    throw new FileNameGenerationException(
                        $"Unable to reserve a file name for record key '{recordScope.Key}': the generator repeated " +
                        $"the file name '{reservedFileName}' at candidate {attempt}.");
                }

                continue;
            }

            try
            {
                var reservedPath = Path.Combine(collectionPath, reservedFileName);

                // This can overwrite a disk-only file with the same name, which is acceptable because
                // the file system is not lockable by FolderDB and can change at any time.
                var writeResult = await store.WriteAsync(reservedPath, record, cancellationToken);
                if (writeResult.Error != null)
                {
                    recordScope.DeleteFile(reservedFileName);
                    logger.LogWarning(
                        "Upsert write failed: key={Key} file=\"{File}\" errorReason={ErrorReason} errorPersistence={ErrorPersistence}",
                        recordScope.Key,
                        reservedFileName,
                        writeResult.Error.Reason,
                        writeResult.Error.Persistence);
                    return new OperationResult(writeResult.Error, reservedFileName);
                }

                if (!recordScope.CommitReservedFileName(reservedFileName, writeResult.Fingerprint!.Value, record))
                {
                    // Impossible scenario since the file is reserved
                    throw new InvalidOperationException($"Failed to commit reserved file name for record key '{recordScope.Key}'.");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                recordScope.DeleteFile(reservedFileName);
                throw;
            }
            catch (Exception)
            {
                // Just in case of unexpected exceptions
                recordScope.DeleteFile(reservedFileName);
                throw;
            }

            logger.LogDebug("Upsert applied to reserved file: key={Key} file=\"{File}\"", recordScope.Key, reservedFileName);
            return new OperationResult(null, reservedFileName);
        }
    }

    private async Task<OperationResult> DeleteFileAsync(
        RecordScope<TKey, TRecord, TProjection> recordScope,
        string fileName,
        CancellationToken cancellationToken)
    {
        var filePath = Path.Combine(collectionPath, fileName);
        var deleteResult = await store.DeleteAsync(filePath, cancellationToken);
        if (deleteResult.Error != null)
        {
            return new OperationResult(deleteResult.Error, fileName);
        }

        var deleteFileResult = recordScope.DeleteFile(fileName);
        if (deleteFileResult == IndexOperationResult.BlockedByAnotherKey)
        {
            // Impossible scenario since the file is locked
            throw new InvalidOperationException($"Failed to delete file '{fileName}' for record key '{recordScope.Key}'.");
        }

        logger.LogDebug(
            "Deleted file: key={Key} file=\"{File}\" indexDeleteResult={IndexDeleteResult}",
            recordScope.Key,
            fileName,
            deleteFileResult);
        return new OperationResult(null, fileName);
    }

    /// <exception cref="FileNameGenerationException">
    /// The configured <see cref="CollectionDefinition{TKey, TRecord}.FileNames"/> threw while
    /// starting generation.
    /// </exception>
    private IEnumerator<string> CreateFileNameIterator(TKey key, TRecord record)
    {
        try
        {
            return context.FileNameGenerator(record).GetEnumerator();
        }
        catch (Exception ex)
        {
            throw new FileNameGenerationException(
                $"Failed to start file-name generation for record key '{key}'.", ex);
        }
    }

    /// <exception cref="FileNameGenerationException">
    /// The configured <see cref="CollectionDefinition{TKey, TRecord}.FileNames"/> threw while
    /// producing the next candidate.
    /// </exception>
    private static bool MoveNextFileNameCandidate(TKey key, IEnumerator<string> iterator)
    {
        try
        {
            return iterator.MoveNext();
        }
        catch (Exception ex)
        {
            throw new FileNameGenerationException(
                $"Failed to generate file name for record key '{key}'.", ex);
        }
    }

    /// <exception cref="FileNameGenerationException">
    /// The candidate is <see langword="null"/>, empty, or consists only of white-space characters
    ///
    /// -or-
    ///
    /// The candidate contains one or more of the invalid characters defined in
    /// <see cref="Path.GetInvalidFileNameChars"/>.
    ///
    /// -or-
    ///
    /// The candidate is too long for a file name.
    /// </exception>
    private string BuildFileName(TKey key, string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            throw new FileNameGenerationException(
                $"File-name generator produced an empty candidate for record key '{key}'.");
        }

        if (candidate.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new FileNameGenerationException(
                $"File-name generator produced a candidate with invalid file-name characters for record key '{key}'.");
        }

        var extension = store.CurrentFileExtension;
        const int maxFileNameLength = 255;
        if (candidate.Length > maxFileNameLength - extension.Length)
        {
            throw new FileNameGenerationException(
                $"File-name generator produced a candidate that is too long for record key '{key}'.");
        }

        return candidate + extension;
    }
}
