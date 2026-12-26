using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using Microsoft.Win32;
using Roomier.Localization;

namespace Roomier.Core;

public enum DeepGroup { Caches, Windows, History }

/// <summary>One checkbox on the Deep Clean tab. Its texts are the strings "Deep{Id}" and "Deep{Id}Desc".</summary>
public sealed record DeepTarget(string Id, DeepGroup Group)
{
    /// <summary>Files, and folders whose contents are cleaned. Looked up when needed: they change between scans.</summary>
    public Func<IEnumerable<string>> Paths { get; init; } = () => [];
    /// <summary>Keys under HKEY_CURRENT_USER that are emptied. The keys themselves stay.</summary>
    public IReadOnlyList<string> RegistryKeys { get; init; } = [];
    /// <summary>A value under HKEY_CURRENT_USER set to 1, which tells Windows to rebuild a cache itself.</summary>
    public (string Key, string Name)? ResetFlag { get; init; }
    public IReadOnlyList<string> EventLogs { get; init; } = [];
    public TimeSpan? MinAge { get; init; }
    public bool NeedsAdmin { get; init; }
    /// <summary>Ticked from the start: only caches that rebuild themselves and need no admin rights.</summary>
    public bool Recommended { get; init; }

    public string Title => Loc.Get("Deep" + Id);
    public string Description => Loc.Get($"Deep{Id}Desc");
}

public readonly record struct DeepSize(long Bytes, int Entries);

/// <param name="Declined">The admin prompt was turned down or failed, so the items that need it were skipped.</param>
public sealed record DeepResult(long Freed, int Entries, bool Declined = false);

/// <summary>
/// The Deep Clean targets: a fixed list, drawn up from a Process Monitor log of a Windows cleanup tool. Only places that
/// rebuild themselves or hold logs and history are here. That tool also removed parts of Windows (language files in
/// System32 and Boot, the WebView2 runtime, the installer's patch cache); those must never be added.
/// </summary>
public static class DeepClean
{
    public const string Argument = "--deep-clean";
    static readonly TimeSpan OneDay = TimeSpan.FromDays(1);
    const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer\";

    static IEnumerable<string> Files(string dir, string pattern, bool deep = false)
    {
        try
        {
            return Directory.EnumerateFiles(dir, pattern, new EnumerationOptions
            {
                RecurseSubdirectories = deep, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
            }).ToList();
        }
        catch { return []; }
    }

    static IEnumerable<string> ElectronCaches(string root) =>
        new[] { "Cache", "Code Cache", "GPUCache" }.Select(c => Path.Combine(root, c));

    static IEnumerable<string> SteamPaths(params string[] parts) =>
        Steam.Root() is { } root ? parts.Select(p => Path.Combine(root, p)) : [];

    static IEnumerable<string> Browsers()
    {
        string[] profiles =
        [
            Env.L("Google", "Chrome", "User Data"), Env.L("Google", "Chrome Beta", "User Data"), Env.L("Chromium", "User Data"),
            Env.L("Microsoft", "Edge", "User Data"), Env.L("BraveSoftware", "Brave-Browser", "User Data"), Env.L("Vivaldi", "User Data"),
            Env.L("Yandex", "YandexBrowser", "User Data"), Env.L("CentBrowser", "User Data"), Env.L("Mail.Ru", "Atom", "User Data"),
        ];
        foreach (var cache in profiles.SelectMany(CacheFinder.ChromiumProfileCaches)) yield return cache;
        yield return Env.L("Opera Software", "Opera Stable", "Cache");
        string[] firefox;
        try { firefox = Directory.GetDirectories(Env.L("Mozilla", "Firefox", "Profiles")); }
        catch { yield break; }
        foreach (var p in firefox) yield return Path.Combine(p, "cache2");
    }

    public static readonly IReadOnlyList<DeepTarget> Targets =
    [
        new("Temp", DeepGroup.Caches) { Recommended = true, MinAge = OneDay, Paths = () => [Env.Temp] },
        new("Browsers", DeepGroup.Caches) { Recommended = true, Paths = Browsers },
        new("Shaders", DeepGroup.Caches)
        {
            Recommended = true,
            Paths = () =>
            [
                Env.L("D3DSCache"), Env.L("NVIDIA", "DXCache"), Env.L("NVIDIA", "GLCache"), Env.L("NVIDIA", "OptixCache"),
                Env.R("NVIDIA", "ComputeCache"), Env.L("AMD", "DxCache"), Env.L("AMD", "DxcCache"), Env.L("AMD", "GLCache"),
            ],
        },
        // Not appcache\stats: it can hold achievements earned offline that Steam hasn't sent yet.
        new("Steam", DeepGroup.Caches)
        {
            Recommended = true,
            Paths = () => SteamPaths(@"appcache\httpcache", @"appcache\librarycache", @"appcache\avatarcache", "logs", "dumps")
                .Concat(CacheFinder.ChromiumProfileCaches(Env.L("Steam", "htmlcache"))),
        },
        new("Apps", DeepGroup.Caches)
        {
            Recommended = true,
            Paths = () => ElectronCaches(Env.R("discord")).Append(Env.R("discord", "Crashpad", "reports"))
                .Concat([Env.L("Origin", "Web Cache"), Env.R("Origin", "CatalogCache"), Env.R("Origin", "ConsolidatedCache"), Env.R("Origin", "NucleusCache")])
                .Concat(CacheFinder.ChromiumCachesUnder(Env.L("CEF"))),
        },
        new("Internet", DeepGroup.Caches)
        {
            Recommended = true,
            Paths = () =>
            [
                Env.L("Microsoft", "Windows", "INetCache"),
                Path.Combine(Env.UserProfile, "AppData", "LocalLow", "Microsoft", "CryptnetUrlCache", "Content"),
                Path.Combine(Env.UserProfile, "AppData", "LocalLow", "Microsoft", "CryptnetUrlCache", "MetaData"),
            ],
        },
        new("Thumbnails", DeepGroup.Caches)
        {
            Paths = () => Files(Env.L("Microsoft", "Windows", "Explorer"), "thumbcache_*.db")
                .Concat(Files(Env.L("Microsoft", "Windows", "Explorer"), "iconcache_*.db")).Append(Env.L("IconCache.db")),
        },
        new("Tiles", DeepGroup.Caches) { ResetFlag = (@"Software\Microsoft\Windows\CurrentVersion\ImmersiveShell\StateStore", "ResetCache") },
        new("AppLogs", DeepGroup.Caches)
        {
            Recommended = true,
            Paths = () =>
            [
                Env.L("Microsoft", "CLR_v4.0", "UsageLogs"), Env.L("Microsoft", "CLR_v4.0_32", "UsageLogs"),
                Env.L("CrashRpt"), Path.Combine(Env.UserProfile, "Tracing"),
            ],
        },

        new("WindowsTemp", DeepGroup.Windows) { NeedsAdmin = true, MinAge = OneDay, Paths = () => [Env.W("Temp")] },
        new("Updates", DeepGroup.Windows) { NeedsAdmin = true, Paths = () => [Env.W("SoftwareDistribution", "Download")] },
        new("Delivery", DeepGroup.Windows)
        {
            NeedsAdmin = true,
            Paths = () => new[] { "Cache", "Logs" }.Select(d =>
                Env.W("ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", d)),
        },
        new("WindowsLogs", DeepGroup.Windows)
        {
            NeedsAdmin = true,
            Paths = () => Files(Env.W("Logs"), "*.log", deep: true)
                .Concat(new[] { "SoftwareDistribution", "debug", "Performance", "Microsoft.NET", @"System32\LogFiles" }.SelectMany(d => Files(Env.W(d), "*.log"))),
        },
        // By file type only: Panther also holds setup answer files. Not LogFiles\WMI, where traces are being recorded.
        new("Diagnostics", DeepGroup.Windows)
        {
            NeedsAdmin = true,
            Paths = () => Files(Env.W("Panther"), "*.log", deep: true)
                .Concat(new[] { "Panther", "Logs", @"appcompat\appraiser\Telemetry" }.SelectMany(d => Files(Env.W(d), "*.etl", deep: true)))
                .Append(Env.PD("Microsoft", "Diagnosis", "ETLLogs")),
        },
        new("Dumps", DeepGroup.Windows)
        {
            NeedsAdmin = true,
            Paths = () =>
            [
                Env.W("Minidump"), Env.W("LiveKernelReports"),
                Env.PD("Microsoft", "Windows", "WER", "ReportArchive"), Env.PD("Microsoft", "Windows", "WER", "ReportQueue"),
            ],
        },
        new("Drivers", DeepGroup.Windows)
        {
            NeedsAdmin = true,
            Paths = () => [Env.SystemRoot + "AMD", Env.SystemRoot + "NVIDIA", Env.SystemRoot + "Intel", Env.PD("NVIDIA Corporation", "umdlogs")],
        },
        new("WindowsSetup", DeepGroup.Windows)
        {
            NeedsAdmin = true, Paths = () => [Env.SystemRoot + "$Windows.~BT", Env.SystemRoot + "$Windows.~WS"],
        },
        new("Prefetch", DeepGroup.Windows) { NeedsAdmin = true, Paths = () => [Env.W("Prefetch")] },
        // The Security log stays: it is an audit trail, not clutter.
        new("EventLogs", DeepGroup.Windows) { NeedsAdmin = true, EventLogs = ["Application", "System", "Windows PowerShell"] },

        // Only the shortcuts directly in Recent. Its subfolders also hold what is pinned to jump lists and Quick access.
        new("Recent", DeepGroup.History)
        {
            Paths = () => Files(Env.R("Microsoft", "Windows", "Recent"), "*.lnk"),
            RegistryKeys = [Explorer + "RecentDocs"],
        },
        new("RunSearch", DeepGroup.History) { RegistryKeys = [Explorer + "RunMRU", Explorer + "WordWheelQuery"] },
        new("AppUsage", DeepGroup.History)
        {
            RegistryKeys =
            [
                Explorer + @"UserAssist\{F4E57C4B-2036-45F0-A9AB-443BCFE33D9F}\Count",
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache",
                @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store",
            ],
        },
    ];

    /// <summary>What a target would remove now. Folders that need admin rights can read as empty without them.</summary>
    public static DeepSize Measure(DeepTarget t)
    {
        long bytes = t.Paths().Sum(p => FileOps.Measure(p, t.MinAge).Bytes);
        foreach (var log in t.EventLogs)
            try { bytes += EventLogSession.GlobalSession.GetLogInformation(log, PathType.LogName).FileSize ?? 0; }
            catch { /* not readable without admin rights */ }
        return new(bytes, t.RegistryKeys.Sum(CountEntries) + (t.ResetFlag is { } f && CanSetFlag(f.Key, f.Name) ? 1 : 0));
    }

    /// <summary>Cleans in this process. What is in use or not allowed is skipped, never forced.</summary>
    public static DeepResult Run(IEnumerable<DeepTarget> targets)
    {
        long freed = 0;
        int entries = 0;
        foreach (var t in targets)
        {
            foreach (var p in t.Paths())
                try { freed += FileOps.Delete(p, t.MinAge).Freed; }
                catch (InvalidOperationException) { /* protected by FileOps.Guard */ }
            foreach (var key in t.RegistryKeys) entries += ClearKey(key);
            if (t.ResetFlag is { } flag && SetFlag(flag.Key, flag.Name)) entries++;
            foreach (var log in t.EventLogs)
                try
                {
                    long before = EventLogSession.GlobalSession.GetLogInformation(log, PathType.LogName).FileSize ?? 0;
                    EventLogSession.GlobalSession.ClearLog(log);
                    freed += Math.Max(0, before - (EventLogSession.GlobalSession.GetLogInformation(log, PathType.LogName).FileSize ?? 0));
                }
                catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException) { }
        }
        return new(freed, entries);
    }

    /// <summary>Cleans everything picked. Items that need admin rights go to a second, elevated Roomier, so Windows asks once.</summary>
    public static async Task<DeepResult> ApplyAsync(IReadOnlyCollection<DeepTarget> targets)
    {
        var elevated = Admin.IsElevated ? [] : targets.Where(t => t.NeedsAdmin).ToList();
        // Ask first: a "no" should come before the long part, not after it.
        var admin = elevated.Count > 0 ? RunElevatedAsync(elevated) : Task.FromResult<long?>(0);
        var own = await Task.Run(() => Run(targets.Except(elevated)));
        var freed = await admin;
        return own with { Freed = own.Freed + (freed ?? 0), Declined = freed is null };
    }

    static async Task<long?> RunElevatedAsync(IEnumerable<DeepTarget> targets)
    {
        try
        {
            using var p = await Task.Run(() => Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true, Verb = "runas", Arguments = $"{Argument} {string.Join(',', targets.Select(t => t.Id))}",
            }));
            if (p is null) return null;
            await p.WaitForExitAsync();
            return p.ExitCode >= 0 ? p.ExitCode * 1024L : null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// The elevated side. It only takes names from the list above, never paths, and answers with its exit code:
    /// the kilobytes freed, or -1 if it could not run.
    /// </summary>
    public static int RunFromCommandLine(string ids)
    {
        if (!Admin.IsElevated) return -1;
        return (int)Math.Min(int.MaxValue, Run(AdminTargets(ids)).Freed / 1024);
    }

    internal static List<DeepTarget> AdminTargets(string ids)
    {
        var wanted = ids.Split(',');
        return Targets.Where(t => t.NeedsAdmin && wanted.Contains(t.Id)).ToList();
    }

    // ---------- registry ----------

    static int CountEntries(string path)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(path);
            return key is null ? 0 : key.ValueCount + key.GetSubKeyNames().Sum(n => CountEntries($@"{path}\{n}"));
        }
        catch { return 0; }
    }

    /// <summary>True when Windows has the key and the reset isn't already waiting.</summary>
    static bool CanSetFlag(string path, string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(path);
            return key != null && key.GetValue(name) is not 1;
        }
        catch { return false; }
    }

    internal static bool SetFlag(string path, string name)
    {
        if (!CanSetFlag(path, name)) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(path, writable: true);
            key?.SetValue(name, 1, RegistryValueKind.DWord);
            return key != null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { return false; }
    }

    /// <summary>Removes everything in a key of the current user, but not the key.</summary>
    internal static int ClearKey(string path)
    {
        int before = CountEntries(path);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(path, writable: true);
            if (key is null) return 0;
            foreach (var name in key.GetSubKeyNames()) key.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
            foreach (var name in key.GetValueNames()) key.DeleteValue(name, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or ArgumentException) { }
        return Math.Max(0, before - CountEntries(path));
    }
}
