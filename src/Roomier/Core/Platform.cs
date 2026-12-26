using System.Diagnostics;
using System.Security.Principal;

namespace Roomier.Core;

public static class Admin
{
    public static bool IsElevated { get; } = Check();

    static bool Check()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    /// <summary>Relaunches Roomier elevated. Returns false if the user said no to UAC.</summary>
    public static bool RestartElevated(string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = args,
            });
            return true;
        }
        catch { return false; }
    }
}

public static class Shell
{
    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch { }
    }

    /// <summary>
    /// Opens a file the way a double-click in File Explorer does: started from its own folder, and with
    /// "How do you want to open this?" when no app is set for its type.
    /// </summary>
    public static void OpenFile(string path)
    {
        const int noAppForThisType = 1155; // ERROR_NO_ASSOCIATION
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == noAppForThisType)
        {
            // Takes the rest of the command line as the path, so no quotes.
            try { Process.Start(Path.Combine(Environment.SystemDirectory, "rundll32.exe"), $"shell32.dll,OpenAs_RunDLL {path}")?.Dispose(); }
            catch { }
        }
        catch { }
    }

    /// <summary>Shows a file or folder selected in the folder it's in.</summary>
    public static void Select(string path)
    {
        try
        {
            if (Path.GetPathRoot(path) == path) Open(path); // a drive isn't in any folder
            else if (FileOps.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        catch { }
    }

    public static void Reveal(string path)
    {
        try
        {
            if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                Process.Start("explorer.exe", path);
            else if (File.Exists(path))
                Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(path))
                Process.Start("explorer.exe", $"\"{path}\"");
        }
        catch { }
    }
}
