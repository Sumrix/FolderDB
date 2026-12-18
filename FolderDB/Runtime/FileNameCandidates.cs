using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using FolderDB.Infrastructure.Helpers;

namespace FolderDB.Runtime;

internal class FileNameCandidates<TKey, TRecord>(
    Func<TRecord, IEnumerable<string>> generator,
    TKey key,
    TRecord record,
    string extension) : IEnumerable<string>
{
    /// <exception cref="FileNameGenerationException">
    /// The generator threw, produced an invalid candidate, repeated a candidate, or ran out of candidates.
    /// </exception>
    public IEnumerator<string> GetEnumerator()
    {
        var fileNames = new HashSet<string>(PathHelper.OSDependedPathComparer);
        var attempt = 0;
        using var iterator = StartGenerator();
        while (MoveNext(iterator))
        {
            attempt++;
            var fileName = BuildFileName(iterator.Current);
            if (!fileNames.Add(fileName))
            {
                throw new FileNameGenerationException(
                    $"Unable to reserve a file name for record key '{key}': the generator repeated " +
                    $"the file name '{fileName}' at candidate {attempt}.");
            }

            yield return fileName;
        }

        throw new FileNameGenerationException(
            $"Unable to reserve a file name for record key '{key}': the generator ran out of candidates " +
            $"after {attempt} attempts.");
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <exception cref="FileNameGenerationException">
    /// The configured <see cref="CollectionDefinition{TKey, TRecord}.FileNames"/> threw while
    /// starting generation.
    /// </exception>
    private IEnumerator<string> StartGenerator()
    {
        try
        {
            return generator(record).GetEnumerator();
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
    private bool MoveNext(IEnumerator<string> iterator)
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
    private string BuildFileName(string? candidate)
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

        const int maxFileNameLength = 255;
        if (candidate.Length > maxFileNameLength - extension.Length)
        {
            throw new FileNameGenerationException(
                $"File-name generator produced a candidate that is too long for record key '{key}'.");
        }

        return candidate + extension;
    }
}
