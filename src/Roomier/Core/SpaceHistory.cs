using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace Roomier.Core;

/// <param name="Admin">Taken with admin rights. Those see more folders, so only like is compared with like.</param>
public sealed record SpaceSnapshot(DateTime When, string Root, bool Admin, Dictionary<string, long> Folders);
public sealed record SnapshotInfo(string File, DateTime When);
public sealed record Growth(string Path, long Before, long Now) { public long Change => Now - Before; }

/// <summary>Remembers folder sizes from each scan of a drive, to tell later what grew. Stays on this PC.</summary>
public sealed class SpaceHistory(string folder)
{
    public static string DefaultFolder => Env.L("Roomier", "history");
    /// <summary>Smaller folders aren't kept, so a change below this can go unseen.</summary>
    public const long MinFolder = 10L << 20, MinChange = 50L << 20;

    public static SpaceSnapshot Take(SpaceNode root, string drive, DateTime when, bool admin)
    {
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        void Add(SpaceNode n)
        {
            foreach (var c in n.Children)
            {
                if (c.Size < MinFolder) break; // biggest first
                sizes[c.FullPath] = c.Size;
                Add(c);
            }
        }
        Add(root);
        return new(when, drive, admin, sizes);
    }

    static string Prefix(string drive, bool admin) => $"{char.ToUpperInvariant(drive[0])}{(admin ? "-admin" : "")}_";

    public void Save(SpaceSnapshot s)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, Prefix(s.Root, s.Admin) + s.When.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".json.gz");
        using (var zip = new GZipStream(File.Create(file), CompressionLevel.Fastest)) JsonSerializer.Serialize(zip, s);
        foreach (var old in Surplus(List(s.Root, s.Admin), s.When)) try { File.Delete(old.File); } catch (IOException) { }
    }

    /// <summary>Newest first.</summary>
    public List<SnapshotInfo> List(string drive, bool admin)
    {
        var prefix = Prefix(drive, admin);
        if (!Directory.Exists(folder)) return [];
        return Directory.GetFiles(folder, prefix + "*.json.gz")
            .Select(f => DateTime.TryParseExact(Path.GetFileName(f)[prefix.Length..^8], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? new SnapshotInfo(f, t) : null)
            .OfType<SnapshotInfo>().OrderByDescending(s => s.When).ToList();
    }

    /// <summary>Keeps the last five of today and the first of every other day, for two months.</summary>
    internal static IEnumerable<SnapshotInfo> Surplus(IReadOnlyList<SnapshotInfo> all, DateTime now)
    {
        var keep = all.Where(s => s.When.Date == now.Date).Take(5)
            .Concat(all.Where(s => s.When.Date != now.Date && s.When > now.AddDays(-60)).GroupBy(s => s.When.Date).Select(d => d.MinBy(s => s.When)!)).ToHashSet();
        return all.Where(s => !keep.Contains(s));
    }

    public static SpaceSnapshot? Load(SnapshotInfo info)
    {
        try
        {
            using var zip = new GZipStream(File.OpenRead(info.File), CompressionMode.Decompress);
            var s = JsonSerializer.Deserialize<SpaceSnapshot>(zip);
            return s is null ? null : s with { Folders = new(s.Folders, StringComparer.OrdinalIgnoreCase) };
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The folders that changed most, as deep as possible: a parent is left out when a single folder inside explains
    /// nearly all of its change.
    /// </summary>
    public static List<Growth> Compare(SpaceSnapshot before, SpaceSnapshot now, long minChange = MinChange)
    {
        var changed = before.Folders.Keys.Union(now.Folders.Keys, StringComparer.OrdinalIgnoreCase)
            .Select(p => new Growth(p, before.Folders.GetValueOrDefault(p), now.Folders.GetValueOrDefault(p)))
            .Where(g => Math.Abs(g.Change) >= minChange).ToList();
        var inside = changed.ToLookup(g => Path.GetDirectoryName(g.Path) ?? "", StringComparer.OrdinalIgnoreCase);
        return changed.Where(g => !inside[g.Path].Any(c => Math.Sign(c.Change) == Math.Sign(g.Change) && Math.Abs(c.Change) >= 0.8 * Math.Abs(g.Change)))
            .OrderByDescending(g => Math.Abs(g.Change)).ToList();
    }
}
