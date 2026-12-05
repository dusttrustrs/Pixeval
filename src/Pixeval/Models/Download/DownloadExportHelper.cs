// Copyright (c) Pixeval.
// Licensed under the GPL-3.0 License.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Pixeval.Download;
using Pixeval.Models.Download.Tasks;

namespace Pixeval.Models.Download;

/// <summary>
/// Collects downloaded artwork files and packages them into ZIP archives for batch export.
/// </summary>
public static class DownloadExportHelper
{
    private static readonly StringComparer _PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly HashSet<string> _PrecompressedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg",
        ".jpeg",
        ".png",
        ".webp",
        ".gif",
        ".avif",
        ".jxl",
        ".heic",
        ".heif",
        ".zip",
        ".mp4",
        ".webm"
    };

    public static IReadOnlyList<string> CollectExportableFiles(IEnumerable<IDownloadTaskGroup> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);

        var seen = new HashSet<string>(_PathComparer);
        var files = new List<string>();

        foreach (var task in tasks)
        {
            if (task is DownloadTaskGroup group)
                foreach (var destination in group.Destinations)
                    AddTargetPath(destination, seen, files);

            AddTargetPath(task.OpenLocalDestination, seen, files);
        }

        return files;
    }

    public static async Task<int> CreateZipArchiveAsync(
        IReadOnlyList<string> filePaths,
        string zipPath,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);

        if (Path.GetDirectoryName(zipPath) is { Length: > 0 } parent)
            _ = Directory.CreateDirectory(parent);

        await using var stream = new FileStream(
            zipPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 65536,
            useAsync: true);
        return await CreateZipArchiveAsync(filePaths, stream, token).ConfigureAwait(false);
    }

    public static Task<int> CreateZipArchiveAsync(
        IReadOnlyList<string> filePaths,
        Stream destinationStream,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(destinationStream);

        return Task.Run(() =>
        {
            var packed = 0;
            var usedEntryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var archive = new ZipArchive(destinationStream, ZipArchiveMode.Create, leaveOpen: true);

            foreach (var filePath in filePaths)
            {
                token.ThrowIfCancellationRequested();
                if (!File.Exists(filePath))
                    continue;

                var entryName = GetUniqueEntryName(Path.GetFileName(filePath), usedEntryNames);
                var compressionLevel = _PrecompressedExtensions.Contains(Path.GetExtension(filePath))
                    ? CompressionLevel.NoCompression
                    : CompressionLevel.Fastest;
                _ = archive.CreateEntryFromFile(filePath, entryName, compressionLevel);
                packed++;
            }

            return packed;
        }, token);
    }

    private static void AddTargetPath(string? targetPath, HashSet<string> seen, List<string> files)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return;

        if (File.Exists(targetPath))
        {
            var fullPath = Path.GetFullPath(targetPath);
            if (seen.Add(fullPath))
                files.Add(fullPath);
            return;
        }

        if (!Directory.Exists(targetPath))
            return;

        try
        {
            foreach (var file in Directory.EnumerateFiles(targetPath, "*", SearchOption.AllDirectories))
            {
                var fullPath = Path.GetFullPath(file);
                if (seen.Add(fullPath))
                    files.Add(fullPath);
            }
        }
        catch
        {
            // Ignore unreadable directory subtrees
        }
    }

    private static string GetUniqueEntryName(string fileName, HashSet<string> usedEntryNames)
    {
        var safeName = string.IsNullOrWhiteSpace(fileName) ? "image.bin" : fileName;
        if (usedEntryNames.Add(safeName))
            return safeName;

        var stem = Path.GetFileNameWithoutExtension(safeName);
        var ext = Path.GetExtension(safeName);
        for (var i = 1; ; i++)
        {
            var candidate = $"{stem}_{i}{ext}";
            if (usedEntryNames.Add(candidate))
                return candidate;
        }
    }
}
