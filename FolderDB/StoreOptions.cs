using System;
using System.Collections.Generic;
using System.IO;
using FolderDB.Codecs;
using FolderDB.FileStorage;
using FolderDB.Infrastructure.Helpers;
using FolderDB.Retry;
using Microsoft.Extensions.Logging;

namespace FolderDB;

/// <summary>
/// Provides options to be used with <see cref="FolderStore"/>.
/// </summary>
public sealed class StoreOptions
{
    private TimeSpan _indexAutoSaveInterval = TimeSpan.FromSeconds(10);
    private static readonly IReadOnlyList<TimeSpan> _defaultReconciliationDelays = [
        TimeSpan.FromMilliseconds(100),
        TimeSpan.FromMilliseconds(200),
        TimeSpan.FromMilliseconds(400),
        TimeSpan.FromMilliseconds(800),
        TimeSpan.FromSeconds(1)
    ];
    private IReadOnlyList<TimeSpan> _reconciliationRetryDelays = _defaultReconciliationDelays;
    private static readonly IReadOnlyList<IRecordCodec> _defaultCodecs = [new JsonCodec()];
    private IReadOnlyList<IRecordCodec> _codecs = _defaultCodecs;
    private string _serviceDirectory = ".folderdb";

    /// <summary>
    /// Gets or sets the factory used to create loggers for the store.
    /// </summary>
    /// <returns>
    /// The logger factory. The default is <see langword="null"/>, which indicates that nothing is
    /// logged.
    /// </returns>
    public ILoggerFactory? LoggerFactory { get; set; }

    /// <summary>
    /// Gets or sets the time a change to a collection's in-memory index waits before the index
    /// file is written.
    /// </summary>
    /// <remarks>
    /// The timer starts when the index changes and is not restarted by further changes while it is
    /// already running, so a burst of changes costs one write rather than one per change. An index
    /// that does not change is never written.
    /// </remarks>
    /// <returns>The time a change waits before it is written. The default is 10 seconds.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value is less than or equal to zero.
    /// </exception>
    public TimeSpan IndexAutoSaveInterval
    {
        get => _indexAutoSaveInterval;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            _indexAutoSaveInterval = value;
        }
    }

    /// <summary>
    /// Gets or sets the file store used to access files.
    /// </summary>
    /// <remarks>
    /// Set this property to customize low-level file access behavior, including how file access
    /// errors are classified as transient or permanent.
    /// </remarks>
    /// <returns>
    /// The file store. The default is <see langword="null"/>, which indicates that
    /// <see cref="FileStorage.FileStore"/> is used.
    /// </returns>
    public IFileStore? FileStore { get; set; }

    /// <summary>
    /// Gets the retry delays for store operations.
    /// </summary>
    /// <returns>
    /// The retry delays of reads and of writes.
    /// </returns>
    public OperationRetryDelays OperationRetryDelays { get; } = new();

    /// <summary>
    /// Gets or sets the retry delays for index reconciliation.
    /// </summary>
    /// <remarks>
    /// The first delay is the base interval; each later delay is rounded to the nearest
    /// multiple of it. The last delay repeats until reconciliation succeeds. The delays
    /// must be greater than zero and no greater than one day.
    /// </remarks>
    /// <returns>
    /// The delay before each attempt. The default is 100, 200, 400, 800 and 1000 milliseconds.
    /// </returns>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The value is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A delay is zero or negative or greater than one day.
    /// </exception>
    public IReadOnlyList<TimeSpan> ReconciliationRetryDelays
    {
        get => _reconciliationRetryDelays;
        set => _reconciliationRetryDelays = RetryDelaysHelper.CopyChecked(value, allowEmpty: false);
    }

    /// <summary>
    /// Gets or sets the codecs that convert records to and from files.
    /// </summary>
    /// <remarks>
    /// The first codec is the default codec, which is used for records without a format. Each codec
    /// handles the files with its <see cref="IRecordCodec.FileExtension"/>, so no two codecs can have
    /// the same extension; extensions are compared case-insensitively.
    /// </remarks>
    /// <returns>
    /// The codecs. The default is a single <see cref="JsonCodec"/> with the default options.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The value is <see langword="null"/> or contains a <see langword="null"/> codec.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The value is empty.
    ///
    /// -or-
    ///
    /// A codec has a file extension that does not meet the requirements of
    /// <see cref="IRecordCodec.FileExtension"/>.
    ///
    /// -or-
    ///
    /// Two codecs have the same file extension.
    /// </exception>
    public IReadOnlyList<IRecordCodec> Codecs
    {
        get => _codecs;
        set => _codecs = CopyCheckedCodecs(value);
    }

    /// <summary>
    /// Gets or sets the directory where the store keeps its service files, such as indexes.
    /// </summary>
    /// <remarks>
    /// A relative path is resolved against the store directory.
    /// </remarks>
    /// <returns>
    /// The relative or absolute path of the directory. The default is ".folderdb".
    /// </returns>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The value is a zero-length string, contains only white space, or contains one or more of the
    /// invalid characters defined in <see cref="Path.GetInvalidPathChars"/>.
    /// </exception>
    public string ServiceDirectory
    {
        get => _serviceDirectory;
        set
        {
            PathHelper.ThrowIfInvalidPath(value, nameof(value));
            _serviceDirectory = value;
        }
    }

    private static IReadOnlyList<IRecordCodec> CopyCheckedCodecs(IReadOnlyList<IRecordCodec> value)
    {
        ArgumentNullException.ThrowIfNull(value);

        IReadOnlyList<IRecordCodec> codecs = [.. value];
        if (codecs.Count == 0)
        {
            throw new ArgumentException("The list of codecs must not be empty.", nameof(value));
        }

        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < codecs.Count; i++)
        {
            var codec = codecs[i]
                ?? throw new ArgumentNullException(nameof(value), $"The codec at index {i} is null.");

            var extension = codec.FileExtension;
            if (!PathHelper.IsValidFileExtension(extension))
            {
                throw new ArgumentException(
                    $"Codec file extension is not valid: index={i} codecType={codec.GetType().Name} extension=\"{extension}\". " +
                    "The extension must be a period followed by at least one character, with no other period, " +
                    "no character that is not valid in a file name and no trailing space.",
                    nameof(value));
            }

            if (string.Equals(extension, FileStorage.FileStore.TempFileExtension, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"Codec file extension is reserved for temporary files: index={i} codecType={codec.GetType().Name} extension=\"{extension}\".",
                    nameof(value));
            }

            if (!extensions.Add(extension))
            {
                throw new ArgumentException(
                    $"Multiple codecs have the same file extension: index={i} codecType={codec.GetType().Name} extension=\"{extension}\".",
                    nameof(value));
            }
        }

        return codecs;
    }
}
