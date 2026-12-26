using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Roomier.Core;

/// <param name="Content">Where the deleted file or folder is now ($R…), next to the note about where it was ($I…).</param>
public sealed record BinItem(string OriginalPath, long Size, DateTime Deleted, string Content, string Note, bool IsFolder);

/// <summary>What's in the current user's Recycle Bin, item by item.</summary>
public static class RecycleBin
{
    [DllImport("shell32.dll")] static extern int SHUpdateRecycleBinIcon();

    static IEnumerable<string> Folders()
    {
        if (WindowsIdentity.GetCurrent().User?.Value is not { } user) yield break;
        foreach (var d in DriveInfo.GetDrives())
            if (d is { DriveType: DriveType.Fixed or DriveType.Removable, IsReady: true }) yield return Path.Combine(d.Name, "$Recycle.Bin", user);
    }

    public static List<BinItem> Read() => Folders().SelectMany(Read).OrderByDescending(i => i.Size).ToList();

    internal static List<BinItem> Read(string folder)
    {
        var items = new List<BinItem>();
        string[] notes;
        try { notes = Directory.GetFiles(folder, "$I*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return items; }
        foreach (var note in notes)
        {
            try
            {
                var content = Path.Combine(folder, "$R" + Path.GetFileName(note)[2..]);
                if (Parse(File.ReadAllBytes(note)) is not { } n || !FileOps.Exists(content)) continue;
                items.Add(new(n.Path, n.Size, n.Deleted, content, note, Directory.Exists(content)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return items;
    }

    /// <summary>A note: version, size, time, then the path. Version 1 (before Windows 10) has a fixed 260 characters for it.</summary>
    internal static (string Path, long Size, DateTime Deleted)? Parse(byte[] b)
    {
        if (b.Length < 28) return null;
        long version = BitConverter.ToInt64(b, 0), size = BitConverter.ToInt64(b, 8), time = BitConverter.ToInt64(b, 16);
        int start = version == 2 ? 28 : 24, length = version == 2 ? BitConverter.ToInt32(b, 24) * 2 : b.Length - 24;
        if (version is not (1 or 2) || length <= 0 || length > b.Length - start || time < 0 || time > DateTime.MaxValue.ToFileTimeUtc()) return null;
        var path = Encoding.Unicode.GetString(b, start, length).Split('\0')[0];
        return Path.IsPathFullyQualified(path) ? (path, size, DateTime.FromFileTimeUtc(time).ToLocalTime()) : null;
    }

    /// <summary>Puts an item back where it was. False when something else is there now, which is never overwritten.</summary>
    public static bool Restore(BinItem i)
    {
        if (FileOps.Exists(i.OriginalPath) || !FileOps.Exists(i.Content)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(i.OriginalPath)!);
        if (i.IsFolder) Directory.Move(i.Content, i.OriginalPath);
        else File.Move(i.Content, i.OriginalPath, overwrite: false);
        Forget(i);
        return true;
    }

    public static bool Delete(BinItem i)
    {
        FileOps.Delete(i.Content, null);
        if (i.IsFolder) FileOps.RemoveIfEmpty(i.Content);
        if (FileOps.Exists(i.Content)) return false;
        Forget(i);
        return true;
    }

    static void Forget(BinItem i)
    {
        SafeFs.Delete(i.Note, Path.GetDirectoryName(i.Note)!);
        SHUpdateRecycleBinIcon();
    }

    public static bool Empty()
    {
        Native.SHEmptyRecycleBin(IntPtr.Zero, null, Native.SHERB_NOCONFIRMATION | Native.SHERB_NOPROGRESSUI | Native.SHERB_NOSOUND);
        return Native.QueryRecycleBin().Items == 0;
    }
}
