using Microsoft.Win32;
using Roomier.Core;

namespace Roomier.Tests;

/// <summary>Pins what Deep Clean may touch. Nothing here cleans real data.</summary>
public sealed class DeepCleanTests
{
    [Fact]
    public void NoTargetReachesPartsOfWindowsOrInstalledPrograms()
    {
        string[] offLimits =
        [
            Env.W("System32", "Microsoft-Edge-WebView"), Env.W("Boot"), Env.W("Installer"), Env.W("WinSxS"), Env.W("System32", "config"),
            Env.W("System32", "winevt"), Env.W("System32", "DriverStore"), Env.W("System32", "de-DE"), Env.PD("Package Cache"),
            Env.PD("Microsoft", "Network", "Downloader"), Env.ProgramFiles, Env.Downloads, Env.L("ConnectedDevicesPlatform"),
        ];
        foreach (var t in DeepClean.Targets)
            foreach (var p in t.Paths())
                foreach (var bad in offLimits)
                {
                    Assert.False(SafeFs.IsInside(p, bad), $"{t.Id}: {p}");
                    // A folder is cleaned with everything in it, so it must not hold an off-limits one either.
                    Assert.False(SafeFs.IsInside(bad, p), $"{t.Id}: {p} contains {bad}");
                }
    }

    [Fact]
    public void WindowsAndProgramDataAlwaysNeedAdminAndAreNeverPreselected()
    {
        foreach (var t in DeepClean.Targets)
        {
            bool system = t.EventLogs.Count > 0 || t.Paths().Any(p => SafeFs.IsInside(p, Env.Windows) || SafeFs.IsInside(p, Env.ProgramData));
            if (system) Assert.True(t.NeedsAdmin, t.Id);
            if (t.NeedsAdmin || t.RegistryKeys.Count > 0) Assert.False(t.Recommended, t.Id);
        }
    }

    [Fact]
    public void EveryTargetHasATitleAndADescription()
    {
        Assert.Equal(DeepClean.Targets.Count, DeepClean.Targets.Select(t => t.Id).Distinct().Count());
        foreach (var t in DeepClean.Targets)
        {
            Assert.NotEqual("Deep" + t.Id, t.Title);
            Assert.NotEqual($"Deep{t.Id}Desc", t.Description);
        }
    }

    [Fact]
    public void TheElevatedSideOnlyTakesKnownAdminTargets()
    {
        Assert.Equal(["Prefetch"], DeepClean.AdminTargets(@"Prefetch,Temp,C:\Windows,,prefetch").Select(t => t.Id));
        Assert.Empty(DeepClean.AdminTargets(""));
    }

    [Fact]
    public void ClearingAKeyEmptiesItButKeepsItAndItsNeighbors()
    {
        var root = @"Software\RoomierTests\" + Guid.NewGuid().ToString("N");
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(root + @"\Target\Sub")) k.SetValue("c", 3);
            using (var k = Registry.CurrentUser.CreateSubKey(root + @"\Target")) { k.SetValue("a", 1); k.SetValue("", "default"); }
            using (var k = Registry.CurrentUser.CreateSubKey(root + @"\Neighbor")) k.SetValue("keep", 1);

            Assert.Equal(3, DeepClean.ClearKey(root + @"\Target"));
            Assert.Equal(0, DeepClean.ClearKey(root + @"\Missing"));

            using var target = Registry.CurrentUser.OpenSubKey(root + @"\Target")!;
            Assert.Equal((0, 0), (target.ValueCount, target.SubKeyCount));
            using var neighbor = Registry.CurrentUser.OpenSubKey(root + @"\Neighbor")!;
            Assert.Equal(1, neighbor.GetValue("keep"));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(@"Software\RoomierTests", throwOnMissingSubKey: false); }
    }

    [Fact]
    public void ResetFlagsAreOnlySetWhereWindowsHasTheKey()
    {
        var root = @"Software\RoomierTests\" + Guid.NewGuid().ToString("N");
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(root)) k.SetValue("ResetCache", 0);
            var t = new DeepTarget("Test", DeepGroup.Caches) { ResetFlag = (root, "ResetCache") };

            Assert.Equal(1, DeepClean.Measure(t).Entries);
            Assert.Equal(1, DeepClean.Run([t]).Entries);
            using (var k = Registry.CurrentUser.OpenSubKey(root)!) Assert.Equal(1, k.GetValue("ResetCache"));
            Assert.Equal(0, DeepClean.Measure(t).Entries);              // already waiting for Windows

            Assert.False(DeepClean.SetFlag(root + @"\Missing", "ResetCache"));
            Assert.Null(Registry.CurrentUser.OpenSubKey(root + @"\Missing"));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(@"Software\RoomierTests", throwOnMissingSubKey: false); }
    }

    [Fact]
    public void DiagnosticsOnlyPicksLogsAndTraces()
    {
        var t = DeepClean.Targets.Single(t => t.Id == "Diagnostics");
        foreach (var p in t.Paths().Where(p => SafeFs.IsInside(p, Env.Windows)))
            Assert.Contains(Path.GetExtension(p).ToLowerInvariant(), new[] { ".log", ".etl" });
    }

    [Fact]
    public void RunDeletesTheContentsOfATargetAndHonorsItsMinimumAge()
    {
        var dir = Path.Combine(Path.GetTempPath(), "RoomierTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string old = Path.Combine(dir, "old.log"), fresh = Path.Combine(dir, "fresh.log");
            File.WriteAllBytes(old, new byte[2048]);
            File.WriteAllBytes(fresh, new byte[1024]);
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-3));
            var t = new DeepTarget("Test", DeepGroup.Caches) { MinAge = TimeSpan.FromDays(1), Paths = () => [dir] };

            Assert.Equal(2048, DeepClean.Measure(t).Bytes);
            Assert.Equal(2048, DeepClean.Run([t]).Freed);
            Assert.False(File.Exists(old));
            Assert.True(File.Exists(fresh));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
