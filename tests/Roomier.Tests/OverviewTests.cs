using System.Text;
using Roomier.Core;

namespace Roomier.Tests;

public sealed class OverviewTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "RoomierTests", Guid.NewGuid().ToString("N"));
    public OverviewTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    [Fact]
    public void KindTotalsAddUpToTheWholeScan()
    {
        void Make(string name, long size)
        {
            var p = Path.Combine(_dir, name);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            using var f = File.Create(p);
            f.SetLength(size);
        }
        Make("a.mp4", 30L << 20);
        Make(@"x\b.mkv", 11L << 20);
        Make(@"x\y\c.jpg", 5000);
        Make(@"x\y\d.zip", 9L << 20);
        var root = new SpaceScanner().Scan(_dir);
        var s = SpaceSummary.Of(root);

        Assert.Equal(41L << 20, s.ByKind[(int)FileKind.Video]);
        Assert.Equal(5000, s.ByKind[(int)FileKind.Image]);
        Assert.Equal(root.Size, s.ByKind.Sum());
        Assert.Equal(["a.mp4", "b.mkv"], s.BigFiles.Select(f => f.File!.Name));

        Assert.Equal("b.mkv", SpaceSummary.Find(root, Path.Combine(_dir, "X", "B.mkv"))?.File?.Name);
        Assert.Equal("y", SpaceSummary.Find(root, Path.Combine(_dir, "x", "y"))?.Node.Name);
        Assert.Null(SpaceSummary.Find(root, Path.Combine(_dir, "x", "gone.mkv")));
    }

    // ---------- recycle bin: a made-up bin folder, never the real one ----------

    static byte[] Note(long version, string path, long size, DateTime when)
    {
        using var m = new MemoryStream();
        using var w = new BinaryWriter(m);
        w.Write(version);
        w.Write(size);
        w.Write(when.ToFileTimeUtc());
        if (version == 2) { w.Write(path.Length + 1); w.Write(Encoding.Unicode.GetBytes(path + "\0")); }
        else w.Write(Encoding.Unicode.GetBytes(path.PadRight(260, '\0')));
        return m.ToArray();
    }

    BinItem InBin(string id, string original, bool folder = false)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_dir, "bin")).FullName;
        var content = Path.Combine(bin, "$R" + id);
        if (folder) { Directory.CreateDirectory(Path.Combine(content, "sub")); File.WriteAllText(Path.Combine(content, "sub", "f.txt"), "inside"); }
        else File.WriteAllText(content, "content of " + id);
        File.WriteAllBytes(Path.Combine(bin, "$I" + id), Note(2, original, 14, DateTime.UtcNow.AddDays(-2)));
        return RecycleBin.Read(bin).Single(i => i.Content == content);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void NotesOfBothVersionsAreRead(long version)
    {
        var when = new DateTime(2026, 5, 4, 3, 2, 1, DateTimeKind.Utc);
        var n = RecycleBin.Parse(Note(version, @"C:\Папка\file.txt", 1234, when));
        Assert.Equal((@"C:\Папка\file.txt", 1234L, when.ToLocalTime()), n);
    }

    [Fact]
    public void DamagedNotesAreIgnored()
    {
        var good = Note(2, @"C:\a.txt", 1, DateTime.UtcNow);
        Assert.Null(RecycleBin.Parse([]));
        Assert.Null(RecycleBin.Parse(good[..30]));
        Assert.Null(RecycleBin.Parse(Note(3, @"C:\a.txt", 1, DateTime.UtcNow)));
        Assert.Null(RecycleBin.Parse(Note(2, @"..\a.txt", 1, DateTime.UtcNow)));
    }

    [Fact]
    public void RestoringPutsFilesAndFoldersBack()
    {
        var file = InBin("AAA.txt", Path.Combine(_dir, "home", "a.txt"));
        var folder = InBin("BBB", Path.Combine(_dir, "home", "b"), folder: true);
        Assert.True(folder.IsFolder);
        Assert.True(RecycleBin.Restore(file));
        Assert.True(RecycleBin.Restore(folder));
        Assert.Equal("content of AAA.txt", File.ReadAllText(file.OriginalPath));
        Assert.Equal("inside", File.ReadAllText(Path.Combine(folder.OriginalPath, "sub", "f.txt")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_dir, "bin")));
    }

    [Fact]
    public void RestoringNeverOverwrites()
    {
        var item = InBin("AAA.txt", Path.Combine(_dir, "a.txt"));
        File.WriteAllText(item.OriginalPath, "newer");
        Assert.False(RecycleBin.Restore(item));
        Assert.Equal("newer", File.ReadAllText(item.OriginalPath));
        Assert.True(File.Exists(item.Content) && File.Exists(item.Note));
    }

    [Fact]
    public void DeletingRemovesTheContentAndItsNote()
    {
        var file = InBin("AAA.txt", @"C:\x\a.txt");
        var folder = InBin("BBB", @"C:\x\b", folder: true);
        Assert.True(RecycleBin.Delete(file));
        Assert.True(RecycleBin.Delete(folder));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_dir, "bin")));
    }
}
