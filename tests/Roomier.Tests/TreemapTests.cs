using Roomier.Core;

namespace Roomier.Tests;

/// <summary>The disk map's math, and the folder tree it's drawn from.</summary>
public sealed class TreemapTests
{
    const long MB = 1024L * 1024;

    static SpaceNode Folder(string name, SpaceNode? parent, params long[] files)
    {
        var n = new SpaceNode { Name = name, FullPath = parent is null ? @"X:\" : Path.Combine(parent.FullPath, name), Parent = parent };
        n.Files = files.OrderByDescending(f => f).Select((f, i) => new SpaceFile($"{name}{i}.mp4", f, FileKind.Video)).ToList();
        n.FileBytes = files.Sum();
        n.FileCount = files.Length;
        n.Size = n.FileBytes;
        n.TotalFiles = files.Length;
        parent?.Children.Add(n);
        for (var p = parent; p != null; p = p.Parent) { p.Size += n.Size; p.TotalFiles += n.TotalFiles; }
        for (var p = parent; p != null; p = p.Parent) p.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
        return n;
    }

    [Fact]
    public void SquarifyMatchesThePaperExample()
    {
        // Bruls et al.: 6,6,4,3,2,2,1 in a 6x4 rectangle. The first strip holds the two sixes, stacked.
        var r = TreemapLayout.Squarify([6, 6, 4, 3, 2, 2, 1], new(0, 0, 6, 4));
        Assert.Equal(3, r[0].W, 6);
        Assert.Equal(2, r[0].H, 6);
        Assert.Equal(0, r[1].X, 6);
        Assert.Equal(2, r[1].Y, 6);
        Assert.Equal(3, r[2].X, 6);
    }

    [Theory]
    [InlineData(800, 500)]
    [InlineData(120, 900)]
    [InlineData(1, 1)]
    public void SquarifyFillsTheAreaInProportionWithoutOverlap(double w, double h)
    {
        var random = new Random(7);
        var sizes = Enumerable.Range(0, 150).Select(_ => Math.Pow(random.NextDouble(), 4) * 1e12 + 1).OrderByDescending(x => x).ToList();
        var r = TreemapLayout.Squarify(sizes, new(0, 0, w, h));
        double total = sizes.Sum(), eps = 1e-6 * Math.Max(w, h);
        for (int i = 0; i < r.Length; i++)
        {
            Assert.Equal(sizes[i] / total * w * h, r[i].Area, 3);
            Assert.True(r[i].X >= -eps && r[i].Y >= -eps && r[i].X + r[i].W <= w + eps && r[i].Y + r[i].H <= h + eps);
            for (int j = 0; j < i; j++)
            {
                double ox = Math.Min(r[i].X + r[i].W, r[j].X + r[j].W) - Math.Max(r[i].X, r[j].X);
                double oy = Math.Min(r[i].Y + r[i].H, r[j].Y + r[j].H) - Math.Max(r[i].Y, r[j].Y);
                Assert.True(ox <= eps || oy <= eps, $"{i} overlaps {j}");
            }
        }
    }

    [Fact]
    public void NothingToShowMeansNoCells()
    {
        Assert.Empty(TreemapLayout.Build(Folder("root", null), 500, 400));
        Assert.Empty(TreemapLayout.Build(Folder("root", null, MB), 0, 400));
        Assert.Empty(TreemapLayout.Squarify([], new(0, 0, 10, 10)));
    }

    [Fact]
    public void TheNumberOfTilesFollowsTheMapSizeNotTheFileCount()
    {
        var root = Folder("root", null);
        for (int i = 0; i < 40; i++) Folder("d" + i, root, Enumerable.Repeat(2 * MB, 2500).ToArray());
        Assert.Equal(100_000, root.TotalFiles);
        var cells = TreemapLayout.Build(root, 600, 400);
        Assert.NotEmpty(cells);
        Assert.True(cells.Count <= 600 * 400 / TreemapLayout.MinCellArea, $"{cells.Count} cells");
    }

    [Fact]
    public void HitTestFindsTheInnermostTile()
    {
        var root = Folder("root", null);
        var sub = Folder("sub", root, 60 * MB, 40 * MB);
        var cells = TreemapLayout.Build(root, 600, 400);
        Assert.Equal(new SpaceRef(sub), TreemapLayout.HitTest(cells, 300, 5)?.Ref);       // the folder's title strip
        Assert.Equal(new SpaceRef(sub, SpaceRefType.File, sub.Files[0]), TreemapLayout.HitTest(cells, 20, 200)?.Ref);
        Assert.Null(TreemapLayout.HitTest(cells, 700, 5));
    }

    [Fact]
    public void RemovingAFileOrFolderCorrectsEveryTotalAndTheOrder()
    {
        var root = Folder("root", null);
        var a = Folder("a", root, 10 * MB);
        var deep = Folder("deep", a, 50 * MB, 20 * MB);
        var b = Folder("b", root, 40 * MB);
        Assert.Equal([a, b], root.Children);

        Assert.True(SpaceNode.Remove(new(deep, SpaceRefType.File, deep.Files[0])));
        Assert.Equal((20 * MB, 1L), (deep.Size, deep.TotalFiles));
        Assert.Equal((20 * MB, 1), (deep.FileBytes, deep.FileCount));
        Assert.Equal((70 * MB, 3L), (root.Size, root.TotalFiles));
        Assert.Equal([b, a], root.Children);

        Assert.True(SpaceNode.Remove(new(deep)));
        Assert.Empty(a.Children);
        Assert.Equal((50 * MB, 2L), (root.Size, root.TotalFiles));

        Assert.False(SpaceNode.Remove(new(deep)));                       // already gone
        Assert.False(SpaceNode.Remove(new(root)));                       // the drive itself
        Assert.False(SpaceNode.Remove(new(b, SpaceRefType.SmallFiles)));
        Assert.Equal(50 * MB, root.Size);
    }

    [Theory]
    [InlineData("Movie.MKV", FileKind.Video)]
    [InlineData("archive.tar.gz", FileKind.Archive)]
    [InlineData("disk.vhdx", FileKind.Data)]
    [InlineData("no-extension", FileKind.Other)]
    [InlineData("trailing.", FileKind.Other)]
    [InlineData("strange.xyz123", FileKind.Other)]
    public void KindsComeFromTheExtension(string name, FileKind kind) => Assert.Equal(kind, FileKinds.Of(name));

    [Fact]
    public void ScanListsBigFilesAndGroupsSmallOnes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "RoomierTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        try
        {
            void Make(string name, long size) { using var f = File.Create(Path.Combine(dir, name)); f.SetLength(size); }
            Make("a.mp4", 3 * MB);
            Make("b.zip", 5 * MB);
            Make("x.jpg", 1000);
            Make("y.png", 500);
            Make("z.cs", 200);
            Make(@"sub\c.mp3", 2 * MB);

            var root = new SpaceScanner().Scan(dir);

            Assert.Equal(["b.zip", "a.mp4"], root.Files.Select(f => f.Name));
            Assert.Equal((5, 6L), (root.FileCount, root.TotalFiles));
            Assert.Equal([new(FileKind.Image, 1500, 2), new(FileKind.Code, 200, 1)], root.SmallFiles);
            Assert.Equal(root.FileBytes, root.Files.Sum(f => f.Size) + root.SmallBytes);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void OnlyOrdinaryPathsCanBeRecycledByHand()
    {
        foreach (var p in new[]
                 {
                     Env.SystemRoot, Env.Windows, Env.W("System32", "drivers"), Env.W("WinSxS"), Env.UserProfile, Env.Local, Env.Downloads,
                     Env.ProgramFiles, Path.Combine(Env.ProgramFiles, "WindowsApps", "SomeApp"),
                     Path.GetDirectoryName(Env.Local)!,                                    // AppData: protected folders inside it
                     Env.SystemRoot + "pagefile.sys", Env.SystemRoot + "$Recycle.Bin", @"D:\System Volume Information\x", Env.SystemRoot + "Windows.old",
                 })
            Assert.False(FileOps.CanRecycle(p), p);

        foreach (var p in new[] { Path.Combine(Env.Downloads, "big.iso"), Env.L("SomeApp"), @"D:\Games\Old", Env.SystemRoot + "WindowsBackup" })
            Assert.True(FileOps.CanRecycle(p), p);
    }
}
