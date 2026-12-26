using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Roomier.Core;

public sealed record DuplicateFile(string Path, long Size, DateTime ModifiedUtc, DateTime CreatedUtc);

/// <param name="Files">Identical files. The first is the one worth keeping.</param>
public sealed record DuplicateGroup(IReadOnlyList<DuplicateFile> Files)
{
    public long Size => Files[0].Size;
    public long Extra => Size * (Files.Count - 1);
}

/// <summary>
/// Finds files with the same content. Names only narrow the search: "photo (1).jpg" is often a different photo, so
/// nothing is called a duplicate before every byte was compared by hash. Read-only.
/// </summary>
public static partial class DuplicateFinder
{
    const int Sample = 64 * 1024;
    const FileAttributes RecallOnOpen = (FileAttributes)0x40000, RecallOnRead = (FileAttributes)0x400000;

    /// <summary>Folders that belong to a program or project. The same file in two of them is there on purpose.</summary>
    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", "Library", "AppData", "$Recycle.Bin", "System Volume Information",
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "steamapps", "venv", "site-packages",
        "Miniconda3", "Anaconda3", "miniforge3",
    };

    [GeneratedRegex(@"^(?<base>.*\S)(?:\s*\(\d{1,2}\)|\s*[-–—]\s*(?:copy|копия|cópia|copia|kopie|copie|副本|bản sao)(?:\s*\(\d{1,2}\))?)$", RegexOptions.IgnoreCase)]
    private static partial Regex CopySuffix();

    /// <summary>"photo (2)" and "photo - Copy" are copies of "photo". Years as in "Film (2019)" don't count.</summary>
    public static (string Base, bool IsCopy) SplitName(string nameWithoutExtension)
    {
        var name = nameWithoutExtension;
        while (CopySuffix().Match(name) is { Success: true } m) name = m.Groups["base"].Value;
        return (name, name != nameWithoutExtension);
    }

    static bool IsCopy(DuplicateFile f) => SplitName(Path.GetFileNameWithoutExtension(f.Path)).IsCopy;

    public static List<DuplicateGroup> Find(IEnumerable<string> roots, bool copiesOnly, long minSize, IProgress<(int Files, long Read)>? progress = null, CancellationToken ct = default)
    {
        var files = new Dictionary<string, DuplicateFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (SafeFs.TrustedPath(root) is not { } real || !Directory.Exists(real)) continue;
            foreach (var f in List(real, Math.Max(1, minSize)))
            {
                ct.ThrowIfCancellationRequested();
                files.TryAdd(f.Path, f);
                if (files.Count % 2000 == 0) progress?.Report((files.Count, 0));
            }
        }

        var candidates = copiesOnly
            ? files.Values.GroupBy(f => (SplitName(Path.GetFileNameWithoutExtension(f.Path)).Base.ToUpperInvariant() + Path.GetExtension(f.Path).ToUpperInvariant(), f.Size))
                .Where(g => g.Count() > 1 && g.Any(IsCopy)).Select(g => g.ToList())
            : files.Values.GroupBy(f => f.Size).Where(g => g.Count() > 1).Select(g => g.ToList());

        long read = 0;
        var found = new List<DuplicateGroup>();
        foreach (var sameSize in candidates.OrderByDescending(g => g[0].Size))
        {
            // Hard links are one file under two names: removing one frees nothing.
            var distinct = sameSize.DistinctBy(f => FileId(f.Path) is { } id ? id.ToString() : f.Path).ToList();
            foreach (var alike in By(distinct, f => Hash(f, sampleOnly: true)))
                foreach (var same in sameSize[0].Size <= 2 * Sample ? [alike] : By(alike, f => Hash(f, sampleOnly: false)))
                    found.Add(new(same.OrderBy(IsCopy).ThenBy(f => f.CreatedUtc).ThenBy(f => f.Path.Length).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList()));
        }
        return found.OrderByDescending(g => g.Extra).ToList();

        List<List<DuplicateFile>> By(List<DuplicateFile> list, Func<DuplicateFile, string?> key) => list.Count < 2 ? []
            : list.Select(f => (File: f, Key: key(f))).Where(x => x.Key != null).GroupBy(x => x.Key).Where(g => g.Count() > 1)
                .Select(g => g.Select(x => x.File).ToList()).ToList();

        string? Hash(DuplicateFile f, bool sampleOnly)
        {
            try
            {
                using var s = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
                if (s.Length != f.Size) return null;
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[sampleOnly ? Sample : 1024 * 1024];
                if (sampleOnly)
                {
                    sha.AppendData(buffer, 0, s.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false));
                    if (f.Size > Sample) s.Seek(-Math.Min(Sample, f.Size - Sample), SeekOrigin.End);
                }
                for (int n; (n = s.Read(buffer)) > 0;)
                {
                    ct.ThrowIfCancellationRequested();
                    sha.AppendData(buffer, 0, n);
                    read += n;
                    if (!sampleOnly) progress?.Report((files.Count, read));
                }
                return Convert.ToHexString(sha.GetHashAndReset());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    static IEnumerable<DuplicateFile> List(string root, long minSize) =>
        new FileSystemEnumerable<DuplicateFile>(root,
            (ref FileSystemEntry e) => new(e.ToFullPath(), e.Length, e.LastWriteTimeUtc.UtcDateTime, e.CreationTimeUtc.UtcDateTime),
            // Not files that only live in the cloud: reading one would download it.
            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Offline | RecallOnOpen | RecallOnRead })
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory && e.Length >= minSize,
            ShouldRecursePredicate = (ref FileSystemEntry e) => (e.Attributes & FileAttributes.Hidden) == 0 && e.FileName[0] != '.' && !Skip.Contains(e.FileName.ToString()),
        };

    /// <summary>Right before removing a copy: both files are still the ones that were compared.</summary>
    public static bool StillSame(DuplicateFile keep, DuplicateFile copy) => !string.Equals(keep.Path, copy.Path, StringComparison.OrdinalIgnoreCase) && Unchanged(keep) && Unchanged(copy);

    static bool Unchanged(DuplicateFile f)
    {
        try { var i = new FileInfo(f.Path); return i.Exists && i.Length == f.Size && i.LastWriteTimeUtc == f.ModifiedUtc; }
        catch { return false; }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, [Out] byte[] info);

    static (uint Volume, ulong Index)? FileId(string path)
    {
        try
        {
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var b = new byte[52]; // BY_HANDLE_FILE_INFORMATION: volume at 28, file index at 44 (high) and 48 (low)
            if (!GetFileInformationByHandle(h, b)) return null;
            return (BitConverter.ToUInt32(b, 28), (ulong)BitConverter.ToUInt32(b, 44) << 32 | BitConverter.ToUInt32(b, 48));
        }
        catch { return null; }
    }
}
