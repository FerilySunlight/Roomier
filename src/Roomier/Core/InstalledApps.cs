using Microsoft.Win32;

namespace Roomier.Core;

public sealed record InstalledApp(string Name, string Publisher, long Size, DateTime? Installed, string UninstallCommand, string? Folder,
    RegistryHive Hive, RegistryView View, string KeyName);

/// <summary>Apps with an entry in Windows' own list. Removing one is left to the app's uninstaller.</summary>
public static class InstalledApps
{
    const string Root = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    public static List<InstalledApp> Read()
    {
        var apps = new List<InstalledApp>();
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view).OpenSubKey(Root);
                foreach (var name in root?.GetSubKeyNames() ?? [])
                {
                    using var k = root!.OpenSubKey(name);
                    // The same entries Windows Settings leaves out: parts of other apps, and updates.
                    if (k?.GetValue("DisplayName") is not string title || title.Trim().Length == 0 || k.GetValue("UninstallString") is not string command || command.Length == 0) continue;
                    if (k.GetValue("SystemComponent") is 1 || k.GetValue("ParentKeyName") != null) continue;
                    DateTime? date = DateTime.TryParseExact(k.GetValue("InstallDate") as string, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
                    long size = k.GetValue("EstimatedSize") is int kb ? (uint)kb * 1024L : 0;
                    var folder = (k.GetValue("InstallLocation") as string)?.Trim('"', ' ').TrimEnd('\\');
                    apps.Add(new(title.Trim(), k.GetValue("Publisher") as string ?? "", size, date, command, folder is { Length: > 3 } ? folder : null, hive, view, name));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return apps.DistinctBy(a => (a.Name, a.UninstallCommand)).OrderByDescending(a => a.Size).ThenBy(a => a.Name).ToList();
    }

    public static bool IsInstalled(InstalledApp a)
    {
        try { using var k = RegistryKey.OpenBaseKey(a.Hive, a.View).OpenSubKey($@"{Root}\{a.KeyName}"); return k != null; }
        catch { return true; }
    }

    /// <summary>Splits an uninstall command into program and arguments. Paths with spaces are often written without quotes.</summary>
    public static (string File, string Arguments) Split(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        (string, string) result;
        if (command.StartsWith('"') && command.IndexOf('"', 1) is > 0 and var end) result = (command[1..end], command[(end + 1)..].Trim());
        else if (command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) is >= 0 and var exe) result = (command[..(exe + 4)], command[(exe + 4)..].Trim());
        else result = command.Split(' ', 2) is [var f, var rest] ? (f, rest) : (command, "");
        // "/I" opens the repair dialog of an MSI package; "/X" is the one that removes it.
        if (Path.GetFileNameWithoutExtension(result.Item1).Equals("msiexec", StringComparison.OrdinalIgnoreCase) && result.Item2.StartsWith("/I", StringComparison.OrdinalIgnoreCase))
            result.Item2 = "/X" + result.Item2[2..];
        return result;
    }

    /// <summary>
    /// What an app that is gone left behind: its own program folder, and AppData folders named exactly like it. Nothing that
    /// another installed app could still be using.
    /// </summary>
    public static List<string> Leftovers(InstalledApp gone, IReadOnlyList<InstalledApp> remaining, IReadOnlySet<string> installedNames, IEnumerable<string> dataRoots)
    {
        var found = new List<string>();
        var names = new HashSet<string> { LeftoverFinder.Norm(gone.Name) };
        if (gone.Folder is { } folder)
        {
            names.Add(LeftoverFinder.Norm(Path.GetFileName(folder)));
            bool ours = new[] { Env.ProgramFiles, Env.ProgramFilesX86, Env.L("Programs") }.Any(r => SafeFs.IsInside(folder, r) && folder.Length > r.Length + 1);
            bool shared = remaining.Any(a => a.Folder is { } other && (SafeFs.IsInside(other, folder) || SafeFs.IsInside(folder, other)));
            if (ours && !shared && Directory.Exists(folder)) found.Add(folder);
        }
        foreach (var root in dataRoots)
        {
            string[] dirs;
            try { dirs = Directory.GetDirectories(root); }
            catch { continue; }
            found.AddRange(dirs.Where(d => Path.GetFileName(d) is var n && names.Contains(LeftoverFinder.Norm(n)) && !LeftoverFinder.IsShared(n) && !LeftoverFinder.BelongsToInstalled(n, installedNames)));
        }
        return found.Where(FileOps.CanRecycle).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
