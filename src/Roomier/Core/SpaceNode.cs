namespace Roomier.Core;

/// <summary>A file big enough to be listed on its own.</summary>
public sealed record SpaceFile(string Name, long Size, FileKind Kind);

/// <summary>A folder's small files of one kind, added together. Keeps memory low on drives with millions of files.</summary>
public readonly record struct SmallFileGroup(FileKind Kind, long Bytes, int Count);

public sealed class SpaceNode
{
    public required string Name { get; set; }
    public required string FullPath { get; init; }
    public SpaceNode? Parent { get; init; }
    /// <summary>The folder's own files, not the subtree.</summary>
    public long FileBytes { get; set; }
    public int FileCount { get; set; }
    /// <summary>Everything in the folder and below it.</summary>
    public long Size { get; set; }
    public long TotalFiles { get; set; }
    /// <summary>Drive root only: used space the scan could not see into.</summary>
    public long Unseen { get; set; }
    public long FullSize => Size + Unseen;
    /// <summary>Biggest first.</summary>
    public List<SpaceNode> Children { get; set; } = [];
    /// <summary>The folder's own bigger files, biggest first.</summary>
    public List<SpaceFile> Files { get; set; } = [];
    public IReadOnlyList<SmallFileGroup> SmallFiles { get; set; } = [];
    public long SmallBytes => SmallFiles.Sum(g => g.Bytes);
    public int SmallCount => SmallFiles.Sum(g => g.Count);

    /// <summary>True for <paramref name="folder"/> itself and everything below it.</summary>
    public bool IsWithin(SpaceNode folder)
    {
        for (var n = this; n != null; n = n.Parent) if (n == folder) return true;
        return false;
    }

    /// <summary>The kind of the biggest thing inside, for folders drawn too small to show their contents.</summary>
    public FileKind DominantKind()
    {
        var n = this;
        while (true)
        {
            long child = n.Children.Count > 0 ? n.Children[0].Size : 0, file = n.Files.Count > 0 ? n.Files[0].Size : 0;
            var small = n.SmallFiles.Count > 0 ? n.SmallFiles.MaxBy(g => g.Bytes) : default;
            if (child > 0 && child >= file && child >= small.Bytes) { n = n.Children[0]; continue; }
            if (file > 0 && file >= small.Bytes) return n.Files[0].Kind;
            return small.Bytes > 0 ? small.Kind : FileKind.Other;
        }
    }

    /// <summary>Takes a folder or file that is gone from the disk out of the tree and corrects every total above it.</summary>
    public static bool Remove(SpaceRef gone)
    {
        long bytes, files;
        SpaceNode? holder;
        if (gone.Type == SpaceRefType.Folder)
        {
            holder = gone.Node.Parent;
            if (holder is null || !holder.Children.Remove(gone.Node)) return false;
            (bytes, files) = (gone.Node.Size, gone.Node.TotalFiles);
        }
        else if (gone is { Type: SpaceRefType.File, File: { } file })
        {
            holder = gone.Node;
            if (!holder.Files.Remove(file)) return false;
            (bytes, files) = (file.Size, 1);
            holder.FileBytes -= bytes;
            holder.FileCount--;
        }
        else return false;

        for (var n = holder; n != null; n = n.Parent)
        {
            n.Size -= bytes;
            n.TotalFiles -= files;
            n.Parent?.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
        }
        return true;
    }
}

public enum SpaceRefType { Folder, File, SmallFiles, Unseen }

/// <summary>
/// One thing shown in both the folder tree and the map, so a selection means the same in each.
/// For files, <paramref name="Node"/> is the folder they are in.
/// </summary>
public sealed record SpaceRef(SpaceNode Node, SpaceRefType Type = SpaceRefType.Folder, SpaceFile? File = null)
{
    public long Size => Type switch
    {
        SpaceRefType.File => File!.Size,
        SpaceRefType.SmallFiles => Node.SmallBytes,
        SpaceRefType.Unseen => Node.Unseen,
        _ => Node.FullSize,
    };

    public long FileCount => Type switch
    {
        SpaceRefType.File => 1,
        SpaceRefType.SmallFiles => Node.SmallCount,
        SpaceRefType.Unseen => 0,
        _ => Node.TotalFiles,
    };

    /// <summary>The folder that holds this, or null for the drive itself.</summary>
    public SpaceNode? Container => Type == SpaceRefType.Folder ? Node.Parent : Node;

    /// <summary>Share of the containing folder, 0 to 1.</summary>
    public double Fraction => Container is not { } c ? 1 : c.FullSize > 0 ? (double)Size / c.FullSize : 0;

    public string FullPath => Type == SpaceRefType.File ? Path.Combine(Node.FullPath, File!.Name) : Node.FullPath;
}
