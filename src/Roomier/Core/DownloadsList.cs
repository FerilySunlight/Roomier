using System.IO.Enumeration;

namespace Roomier.Core;

public sealed record DownloadEntry(string Path, bool IsFolder, long Size, FileKind Kind, DateTime Changed);

/// <summary>What lies in Downloads: loose files, and each folder as one thing. Telegram's folder is listed file by file.</summary>
public static class DownloadsList
{
    public static List<DownloadEntry> Read(string downloads, CancellationToken ct = default)
    {
        var list = new List<DownloadEntry>();
        Add(downloads);
        return list.OrderByDescending(e => e.Size).ToList();

        void Add(string dir)
        {
            try
            {
                foreach (var i in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System }))
                {
                    ct.ThrowIfCancellationRequested();
                    // A copied file keeps its old change date, so when it arrived counts too.
                    if (i is FileInfo f) list.Add(new(f.FullName, false, f.Length, FileKinds.Of(f.Name), Later(f.LastWriteTime, f.CreationTime)));
                    else if (i.Name == "Telegram Desktop") Add(i.FullName);
                    else list.Add(Folder(i.FullName, i.CreationTime, ct));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;

    static DownloadEntry Folder(string path, DateTime created, CancellationToken ct)
    {
        var kinds = new long[FileKinds.Count];
        var changed = created;
        foreach (var (kind, size, mod) in new FileSystemEnumerable<(FileKind, long, DateTime)>(path,
                     (ref FileSystemEntry e) => (FileKinds.Of(e.FileName), e.Length, e.LastWriteTimeUtc.LocalDateTime),
                     new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                 { ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory })
        {
            ct.ThrowIfCancellationRequested();
            kinds[(int)kind] += size;
            changed = Later(changed, mod);
        }
        return new(path, true, kinds.Sum(), (FileKind)Array.IndexOf(kinds, kinds.Max()), changed);
    }
}
