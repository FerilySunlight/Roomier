using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Roomier.Core;

public sealed record FileUser(int ProcessId, string Name);

/// <summary>Asks Windows' Restart Manager which programs have a file open. The same source installers use.</summary>
public static class FileLocks
{
    /// <summary>Enough for any app folder, and still answered in moments.</summary>
    const int MaxFiles = 5000;

    [StructLayout(LayoutKind.Sequential)]
    struct UniqueProcess { public int Id; public System.Runtime.InteropServices.ComTypes.FILETIME Started; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessInfo
    {
        public UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceName;
        public int Type, Status, SessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint session, int flags, StringBuilder key);
    [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint session);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmRegisterResources(uint session, uint files, string[] names, uint apps, IntPtr app, uint services, IntPtr service);
    [DllImport("rstrtmgr.dll")]
    static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] ProcessInfo[]? list, ref uint reasons);

    public static List<FileUser> WhoUses(string path)
    {
        string[] files = File.Exists(path) ? [path] : Directory.EnumerateFiles(path, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
        }).Take(MaxFiles).ToArray();
        if (files.Length == 0) return [];

        Check(RmStartSession(out var session, 0, new StringBuilder(33)));
        try
        {
            Check(RmRegisterResources(session, (uint)files.Length, files, 0, IntPtr.Zero, 0, IntPtr.Zero));
            uint count = 0, reasons = 0;
            const int moreData = 234;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                var list = count == 0 ? null : new ProcessInfo[count];
                int result = RmGetList(session, out var needed, ref count, list, ref reasons);
                if (result == moreData) { count = needed + 4; continue; } // more started meanwhile
                Check(result);
                return (list ?? []).Take((int)count).Select(p => new FileUser(p.Process.Id, p.AppName)).DistinctBy(p => p.ProcessId).ToList();
            }
            return [];
        }
        finally { RmEndSession(session); }
    }

    static void Check(int error) { if (error != 0) throw new Win32Exception(error); }
}
