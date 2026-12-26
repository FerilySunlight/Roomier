using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Roomier.Core;

namespace Roomier.Tests;

public sealed class ToolsTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "RoomierTests", Guid.NewGuid().ToString("N"));
    public ToolsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool CreateHardLinkW(string link, string existing, IntPtr security);

    string Make(string name, int size, byte fill = 1, int change = -1)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = Enumerable.Repeat(fill, size).ToArray();
        if (change >= 0) data[change] ^= 0xFF;
        File.WriteAllBytes(path, data);
        return path;
    }

    static string[] Names(DuplicateGroup g) => g.Files.Select(f => Path.GetFileName(f.Path)).ToArray();

    // ---------- duplicates ----------

    [Theory]
    [InlineData("photo (1)", "photo", true)]
    [InlineData("photo(12)", "photo", true)]
    [InlineData("photo (1) (2)", "photo", true)]
    [InlineData("photo - Copy", "photo", true)]
    [InlineData("фото — копия (3)", "фото", true)]
    [InlineData("Film (2019)", "Film (2019)", false)]
    [InlineData("photo", "photo", false)]
    [InlineData("(1)", "(1)", false)]
    public void CopyNamesAreRecognized(string name, string original, bool copy) => Assert.Equal((original, copy), DuplicateFinder.SplitName(name));

    [Fact]
    public void OnlyIdenticalContentCounts()
    {
        const int big = 400_000;
        Make("a.bin", big);
        Make(@"sub\other name.bin", big);
        Make("middle differs.bin", big, change: big / 2); // same size, same start and end
        Make("end differs.bin", big, change: big - 1);
        Make("shorter.bin", big - 1);

        var g = Assert.Single(DuplicateFinder.Find([_dir], copiesOnly: false, 1));
        Assert.Equal(["a.bin", "other name.bin"], Names(g).Order());
        Assert.Equal(big, g.Extra);
    }

    [Fact]
    public void NumberedCopiesAreCheckedByContentAndTheOriginalComesFirst()
    {
        Make("photo (2).jpg", 5000);
        Make("photo (1).jpg", 5000);
        Make("photo.jpg", 5000);
        Make("cat.jpg", 5000, 7);
        Make("cat (1).jpg", 5000, 8);            // a different picture that got a number
        Make("same as photo.jpg", 5000);          // identical, but not named as a copy

        var g = Assert.Single(DuplicateFinder.Find([_dir], copiesOnly: true, 1));
        Assert.Equal("photo.jpg", Names(g)[0]);
        Assert.Equal(["photo (1).jpg", "photo (2).jpg"], Names(g).Skip(1).Order());
    }

    [Fact]
    public void HardLinksAndProjectFoldersAreNotDuplicates()
    {
        var a = Make("a.bin", 5000);
        Assert.True(CreateHardLinkW(Path.Combine(_dir, "link.bin"), a, IntPtr.Zero));
        Make(@"node_modules\x\a.bin", 5000);
        Make(@".cache\a.bin", 5000);
        Assert.Empty(DuplicateFinder.Find([_dir], copiesOnly: false, 1));
    }

    [Fact]
    public void ACopyIsOnlyRemovableWhileBothFilesAreUnchanged()
    {
        Make("a.bin", 5000);
        var copy = Make("a (1).bin", 5000);
        var g = Assert.Single(DuplicateFinder.Find([_dir], copiesOnly: true, 1));
        Assert.True(DuplicateFinder.StillSame(g.Files[0], g.Files[1]));
        Assert.False(DuplicateFinder.StillSame(g.Files[0], g.Files[0]));
        File.AppendAllText(copy, "edited");
        Assert.False(DuplicateFinder.StillSame(g.Files[0], g.Files[1]));
        Assert.False(DuplicateFinder.StillSame(g.Files[1], g.Files[0]));
    }

    // ---------- developer caches ----------

    [Fact]
    public void BuildFoldersNeedTheirProjectFile()
    {
        Make(@"web\package.json", 10); Make(@"web\node_modules\m\i.js", 2_000_000);
        Make(@"app\app.csproj", 10); Make(@"app\bin\a.dll", 2_000_000); Make(@"app\src\bin\tool.exe", 2_000_000);
        Make(@"game\Assets\a.txt", 1); Make(@"game\ProjectSettings\p.txt", 1); Make(@"game\Library\l", 2_000_000);
        Make(@"photos\Library\mine.jpg", 2_000_000); Make(@"photos\bin\mine.jpg", 2_000_000);

        var found = DevCaches.FindProjects(_dir).Select(i => Path.GetRelativePath(_dir, i.Path)).Order().ToArray();
        Assert.Equal([@"app\bin", @"game\Library", @"web\node_modules"], found);
    }

    [Fact]
    public void AnOpenProjectIsLeftAlone()
    {
        Make(@"app\app.csproj", 10);
        var dll = Make(@"app\bin\a.dll", 1000);
        string project = Path.Combine(_dir, "app"), bin = Path.Combine(project, "bin");
        Assert.False(DevCaches.IsOpen(project, bin));
        using (File.Open(dll, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.True(DevCaches.IsOpen(project, bin));
        Make(@"app\Temp\UnityLockfile", 0);
        Assert.True(DevCaches.IsOpen(project, bin));
    }

    // ---------- downloads ----------

    [Fact]
    public void DownloadsListsLooseFilesFoldersAsOneAndTelegramFileByFile()
    {
        Make("movie.mp4", 3000);
        Make(@"album\1.mp3", 1000); Make(@"album\cover.jpg", 100);
        Make(@"Telegram Desktop\doc.pdf", 500);
        var list = DownloadsList.Read(_dir);
        Assert.Equal(["movie.mp4", "album", "doc.pdf"], list.Select(e => Path.GetFileName(e.Path)));
        Assert.Equal((true, 1100L, FileKind.Audio), (list[1].IsFolder, list[1].Size, list[1].Kind));
    }

    // ---------- programs ----------

    [Theory]
    [InlineData("\"C:\\Program Files\\A\\un.exe\" /S", @"C:\Program Files\A\un.exe", "/S")]
    [InlineData(@"C:\Program Files\A b\un.exe /S x", @"C:\Program Files\A b\un.exe", "/S x")]
    [InlineData("MsiExec.exe /I{1234}", "MsiExec.exe", "/X{1234}")]
    [InlineData("MsiExec.exe /X{1234}", "MsiExec.exe", "/X{1234}")]
    public void UninstallCommandsAreSplit(string command, string file, string arguments) => Assert.Equal((file, arguments), InstalledApps.Split(command));

    [Fact]
    public void LeftoversMatchTheExactNameAndNothingStillInstalled()
    {
        foreach (var d in new[] { "FooEdit", "FooEdit Pro", "Foo", "Microsoft", "SharedThing" }) Directory.CreateDirectory(Path.Combine(_dir, d));
        InstalledApp App(string name) => new(name, "", 0, null, "x", null, RegistryHive.CurrentUser, RegistryView.Default, name);
        List<string> For(string name, params string[] installed) =>
            InstalledApps.Leftovers(App(name), [], installed.ToHashSet(), [_dir]).Select(p => Path.GetFileName(p)!).ToList();
        Assert.Equal(["FooEdit"], For("Foo-Edit"));
        Assert.Empty(For("Microsoft"));
        Assert.Empty(For("SharedThing", "sharedthing"));
    }

    // ---------- history ----------

    static SpaceSnapshot Snap(DateTime when, params (string Path, long Mb)[] f) => new(when, @"C:\", false, f.ToDictionary(x => x.Path, x => x.Mb << 20));

    [Fact]
    public void GrowthNamesTheDeepestFolderThatExplainsIt()
    {
        var before = Snap(default, (@"C:\U", 1000), (@"C:\U\App", 500), (@"C:\U\App\Cache", 100), (@"C:\U\Old", 300), (@"C:\Same", 900));
        var now = Snap(default, (@"C:\U", 1700), (@"C:\U\App", 1500), (@"C:\U\App\Cache", 1090), (@"C:\U\New", 80), (@"C:\Same", 910));
        var g = SpaceHistory.Compare(before, now).ToDictionary(x => x.Path, x => x.Change >> 20);
        Assert.Equal(990, g[@"C:\U\App\Cache"]);
        Assert.Equal(-300, g[@"C:\U\Old"]);
        Assert.Equal(80, g[@"C:\U\New"]);
        Assert.Equal(3, g.Count);                                        // not the parents, not the 10 MB change
    }

    [Fact]
    public void SnapshotsSurviveSavingAndOldOnesAreThinnedOut()
    {
        var history = new SpaceHistory(_dir);
        var today = new DateTime(2026, 12, 26, 9, 0, 0);
        foreach (var d in new[] { -70, -3, -1 }) history.Save(Snap(today.AddDays(d), (@"C:\U", 100)));
        for (int h = 0; h < 8; h++) history.Save(Snap(today.AddHours(h), (@"C:\Папка", 100 + h)));
        history.Save(Snap(today.AddDays(-3).AddHours(5), (@"C:\U", 1)) with { Admin = true });

        var list = history.List(@"C:\", admin: false);
        Assert.Equal(5, list.Count(s => s.When.Date == today.Date));
        Assert.Equal(2, list.Count(s => s.When.Date != today.Date));     // the one from 70 days ago is gone
        Assert.Equal(107L << 20, SpaceHistory.Load(list[0])!.Folders[@"c:\папка"]);
        Assert.Single(history.List(@"C:\", admin: true));
        Assert.Empty(history.List(@"D:\", admin: false));
        File.WriteAllText(list[0].File, "broken");
        Assert.Null(SpaceHistory.Load(list[0]));
    }

    // ---------- startup ----------

    [Fact]
    public void SwitchingStartupOffKeepsTheEntry()
    {
        var root = @"Software\RoomierTests\" + Guid.NewGuid().ToString("N");
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(root + @"\Run")) k.SetValue("Demo", "demo.exe --x");
            var startup = new StartupApps(root + @"\Run", root + @"\Approved");
            StartupApp Demo() => startup.Read().Single(s => s.Name == "Demo");
            Assert.True(Demo().Enabled);
            startup.SetEnabled(Demo(), false);
            Assert.False(Demo().Enabled);
            Assert.Equal("demo.exe --x", Demo().Command);
            startup.SetEnabled(Demo(), true);
            Assert.True(Demo().Enabled);
            Assert.Throws<InvalidOperationException>(() => startup.SetEnabled(Demo() with { ForEveryone = true }, false));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false); }
    }

    // ---------- locks ----------

    [Fact]
    public void WhoUsesFindsTheProcessHoldingAFile()
    {
        var path = Make(@"folder\held.txt", 10);
        Assert.Empty(FileLocks.WhoUses(path));
        using var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.Contains(FileLocks.WhoUses(path), u => u.ProcessId == Environment.ProcessId);
        Assert.Contains(FileLocks.WhoUses(Path.GetDirectoryName(path)!), u => u.ProcessId == Environment.ProcessId);
    }
}
