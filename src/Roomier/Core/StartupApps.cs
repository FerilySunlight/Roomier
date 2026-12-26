using Microsoft.Win32;

namespace Roomier.Core;

/// <param name="ForEveryone">Set up for all users: changing it takes admin rights.</param>
public sealed record StartupApp(string Name, string Command, bool Enabled, bool ForEveryone, string Switch);

/// <summary>
/// Apps that start with Windows. Turning one off sets the same mark Task Manager does, so nothing is deleted and it can
/// be turned on again in either place.
/// </summary>
public sealed class StartupApps(string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run", string approvedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved")
{
    public List<StartupApp> Read()
    {
        var list = new List<StartupApp>();
        AddKey(RegistryHive.CurrentUser, RegistryView.Registry64, "Run");
        AddKey(RegistryHive.LocalMachine, RegistryView.Registry64, "Run");
        AddKey(RegistryHive.LocalMachine, RegistryView.Registry32, "Run32");
        AddFolder(Environment.SpecialFolder.Startup, RegistryHive.CurrentUser);
        AddFolder(Environment.SpecialFolder.CommonStartup, RegistryHive.LocalMachine);
        return list.OrderByDescending(s => s.Enabled).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        void AddKey(RegistryHive hive, RegistryView view, string part)
        {
            try
            {
                using var key = RegistryKey.OpenBaseKey(hive, view).OpenSubKey(runKey);
                foreach (var name in key?.GetValueNames() ?? [])
                    if (name.Length > 0 && key!.GetValue(name) is string command)
                        list.Add(new(name, command, IsEnabled(hive, part, name), hive == RegistryHive.LocalMachine, $@"{part}\{name}"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }

        void AddFolder(Environment.SpecialFolder where, RegistryHive hive)
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(Environment.GetFolderPath(where)))
                    if (Path.GetFileName(f) is var name && !name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                        list.Add(new(Path.GetFileNameWithoutExtension(f), f, IsEnabled(hive, "StartupFolder", name), hive == RegistryHive.LocalMachine, $@"StartupFolder\{name}"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
    }

    bool IsEnabled(RegistryHive hive, string part, string name)
    {
        using var key = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64).OpenSubKey($@"{approvedKey}\{part}");
        return key?.GetValue(name) is not byte[] { Length: > 0 } mark || (mark[0] & 1) == 0; // odd means off
    }

    /// <summary>For the current user's entries only.</summary>
    public void SetEnabled(StartupApp app, bool enabled)
    {
        if (app.ForEveryone) throw new InvalidOperationException("Entries for all users are changed in Windows Settings.");
        var cut = app.Switch.IndexOf('\\');
        using var key = Registry.CurrentUser.CreateSubKey($@"{approvedKey}\{app.Switch[..cut]}");
        var mark = new byte[12];
        mark[0] = (byte)(enabled ? 2 : 3);
        if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(mark, 4);
        key.SetValue(app.Switch[(cut + 1)..], mark, RegistryValueKind.Binary);
    }
}
