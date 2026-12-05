using System;
using System.IO;

namespace FolderDB.Infrastructure.Helpers;

internal static class PathHelper
{
    public static readonly StringComparer OSDependedPathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly char[] _invalidFileNameChars = Path.GetInvalidFileNameChars();
    private static readonly char[] _invalidPathChars = Path.GetInvalidPathChars();

    public static string SanitizeFileName(string name)
    {
        return string.Create(name.Length, name, (span, original) =>
        {
            int i = original.Length - 1;

            if (OperatingSystem.IsWindows())
            {
                for (; i >= 0; i--)
                {
                    if (original[i] is not (' ' or '.')) break;

                    span[i] = '_';
                }
            }

            for (; i >= 0; i--)
            {
                char c = original[i];
                span[i] = _invalidFileNameChars.AsSpan().Contains(c) ? '_' : c;
            }
        });
    }

    public static bool IsValidFileExtension(string? extension)
    {
        // Path.GetExtension returns the part from the last period as a slice of its argument, so it
        // covers the whole extension only when that is a single leading period followed by at least
        // one character and no directory separator. A trailing space is rejected on every OS:
        // Windows drops it from file names, so the files would get another extension.
        var span = extension.AsSpan();
        return !span.IsEmpty
            && Path.GetExtension(span).Length == span.Length
            && span.IndexOfAny(_invalidFileNameChars) < 0
            && span[^1] != ' ';
    }

    /// <remarks>
    /// Also exceptions from:
    /// <see cref="Path.GetFullPath(string)"/>.
    /// </remarks>
    public static string GetFullDirectoryPath(string path)
    {
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The value is a zero-length string, contains only white space, or contains one or more of the
    /// invalid characters defined in <see cref="Path.GetInvalidPathChars"/>.
    /// </exception>
    public static void ThrowIfInvalidPath(string value, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);

        var index = value.IndexOfAny(_invalidPathChars);
        if (index >= 0)
        {
            throw new ArgumentException(
                $"The path contains an invalid character U+{(int)value[index]:X4} at index {index}.",
                paramName);
        }
    }
}