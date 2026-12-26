namespace Roomier.Core;

/// <summary>Totals over a scanned drive: how much each kind of file takes, and every file from 10 MB up.</summary>
public sealed record SpaceSummary(IReadOnlyList<long> ByKind, long Unseen, IReadOnlyList<SpaceRef> BigFiles)
{
    public const long BigFrom = 10L << 20;

    public static SpaceSummary Of(SpaceNode root)
    {
        var kinds = new long[FileKinds.Count];
        var big = new List<SpaceRef>();
        var todo = new Stack<SpaceNode>([root]);
        while (todo.TryPop(out var n))
        {
            foreach (var g in n.SmallFiles) kinds[(int)g.Kind] += g.Bytes;
            foreach (var f in n.Files)
            {
                kinds[(int)f.Kind] += f.Size;
                if (f.Size >= BigFrom) big.Add(new(n, SpaceRefType.File, f));
            }
            foreach (var c in n.Children) todo.Push(c);
        }
        big.Sort((a, b) => b.Size.CompareTo(a.Size));
        return new(kinds, root.Unseen, big);
    }

    /// <summary>Finds a file or folder in the tree by its path.</summary>
    public static SpaceRef? Find(SpaceNode root, string path)
    {
        var node = root;
        while (true)
        {
            if (node.Files.FirstOrDefault(f => string.Equals(Path.Combine(node.FullPath, f.Name), path, StringComparison.OrdinalIgnoreCase)) is { } file)
                return new(node, SpaceRefType.File, file);
            if (node.Children.FirstOrDefault(c => SafeFs.IsInside(path, c.FullPath)) is not { } next) return null;
            if (next.FullPath.Length == path.Length) return new(next);
            node = next;
        }
    }
}
