using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Imouto.BooruParser;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Misaki;
using Pixeval.Download;
using Pixeval.Models.Database;
using Pixeval.Models.Download;
using Pixeval.Models.Download.Tasks;

namespace Pixeval.Tests;

[TestClass]
public sealed class DownloadExportHelperTest
{
    [TestMethod]
    public void CollectExportableFiles_CollectsDeduplicatesAndExpandsDirectories()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pixeval_export_collect_{Guid.NewGuid():N}");
        var subDir = Path.Combine(tempDir, "ugoira");
        var fileA = Path.Combine(tempDir, "a.png");
        var fileB = Path.Combine(subDir, "frame_0.jpg");
        var fileC = Path.Combine(subDir, "frame_1.jpg");
        var missing = Path.Combine(tempDir, "does_not_exist.png");

        _ = Directory.CreateDirectory(subDir);
        File.WriteAllText(fileA, "A");
        File.WriteAllText(fileB, "B");
        File.WriteAllText(fileC, "C");

        try
        {
            var tasks = new IDownloadTaskGroup[]
            {
                new StubDownloadTaskGroup(fileA, "1"),
                new StubDownloadTaskGroup(fileA, "1-dup"),
                new StubDownloadTaskGroup(subDir, "2"),
                new StubDownloadTaskGroup(missing, "3")
            };

            var collected = DownloadExportHelper.CollectExportableFiles(tasks);

            CollectionAssert.AreEquivalent(
                new[] { Path.GetFullPath(fileA), Path.GetFullPath(fileB), Path.GetFullPath(fileC) },
                collected.ToArray());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task CreateZipArchiveAsync_DisambiguatesDuplicateFileNamesAndPreservesBytes()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pixeval_export_zip_{Guid.NewGuid():N}");
        var dir1 = Path.Combine(tempDir, "dir1");
        var dir2 = Path.Combine(tempDir, "dir2");
        var dir3 = Path.Combine(tempDir, "dir3");
        _ = Directory.CreateDirectory(dir1);
        _ = Directory.CreateDirectory(dir2);
        _ = Directory.CreateDirectory(dir3);

        var p1 = Path.Combine(dir1, "image.png");
        var p2 = Path.Combine(dir2, "image.png");
        var p3 = Path.Combine(dir3, "image.png");
        var zipPath = Path.Combine(tempDir, "out", "bundle.zip");

        await File.WriteAllBytesAsync(p1, [1, 2, 3]);
        await File.WriteAllBytesAsync(p2, [4, 5, 6]);
        await File.WriteAllBytesAsync(p3, [7, 8, 9]);

        try
        {
            var packed = await DownloadExportHelper.CreateZipArchiveAsync([p1, p2, p3], zipPath);
            Assert.AreEqual(3, packed);
            Assert.IsTrue(File.Exists(zipPath));

            await using var zipStream = File.OpenRead(zipPath);
            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);
            CollectionAssert.AreEquivalent(
                new[] { "image.png", "image_1.png", "image_2.png" },
                archive.Entries.Select(static e => e.FullName).ToArray());

            await using var memStream = new MemoryStream();
            var streamPacked = await DownloadExportHelper.CreateZipArchiveAsync([p1, p2], memStream);
            Assert.AreEqual(2, streamPacked);
            memStream.Position = 0;
            using var streamArchive = new ZipArchive(memStream, ZipArchiveMode.Read);
            Assert.HasCount(2, streamArchive.Entries);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class StubDownloadTaskGroup(string destination, string id) : IDownloadTaskGroup
    {
        public DownloadHistoryEntryBase DatabaseEntry { get; } =
            DownloadHistoryEntryBase.Create(destination, CreatePost(id));

        public string Id => DatabaseEntry.Entry.Id;

        public double ProgressPercentage => 100;

        public DownloadState CurrentState => DownloadState.Completed;

        public string Destination => DatabaseEntry.Destination;

        public string? ErrorMessage => null;

        public string OpenLocalDestination => Destination;

        public bool IsProcessing => false;

        public int ActiveCount => 0;

        public int CompletedCount => 1;

        public int ErrorCount => 0;

        public int Count => 0;

        event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
        {
            add { }
            remove { }
        }

        event PropertyChangingEventHandler? INotifyPropertyChanging.PropertyChanging
        {
            add { }
            remove { }
        }

        public ValueTask InitializeTaskGroupAsync() => ValueTask.CompletedTask;

        public void SubscribeProgress(ChannelWriter<DownloadToken> writer) { }

        public DownloadToken GetToken() => new(this, CancellationToken.None);

        public void Reset() { }

        public void Pause() { }

        public void Resume() { }

        public void Cancel() { }

        public void Delete() { }

        public void Dispose() { }

        public IEnumerator<ISingleDownloadTaskBase> GetEnumerator() =>
            ((IEnumerable<ISingleDownloadTaskBase>) []).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private static Post CreatePost(string postId) => new(
            new(postId, $"hash-{postId}", PlatformType.Danbooru),
            $"https://example.com/{postId}.png",
            null,
            null,
            ExistState.Exist,
            DateTimeOffset.UtcNow,
            new("1", "author", PlatformType.Danbooru),
            null,
            new(100, 100),
            0,
            SafeRating.General,
            [],
            null);
    }
}
