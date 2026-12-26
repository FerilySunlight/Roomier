namespace Roomier.Core;

public readonly record struct MapRect(double X, double Y, double W, double H)
{
    public double Area => W * H;
    public bool Contains(double x, double y) => x >= X && x < X + W && y >= Y && y < Y + H;
}

/// <param name="IsFrame">A folder drawn as a frame around its contents. Everything else is a solid tile.</param>
/// <param name="HasHeader">The frame has room for the folder's name.</param>
public sealed record TreemapCell(SpaceRef Ref, FileKind Kind, MapRect Rect, int Depth, bool IsFrame, bool HasHeader);

/// <summary>
/// Squarified treemap (Bruls, Huizing, van Wijk). Pure math, no UI. Anything too small to see is merged,
/// so the number of cells depends on the size of the map and not on the number of files.
/// </summary>
public static class TreemapLayout
{
    public const double HeaderHeight = 18, MinCellArea = 20;

    /// <summary>
    /// Fills <paramref name="bounds"/> with one rectangle per size, in order, each with an area proportional to its size.
    /// Sizes must be positive; sorted biggest first gives the squarest result.
    /// </summary>
    public static MapRect[] Squarify(IReadOnlyList<double> sizes, MapRect bounds)
    {
        var result = new MapRect[sizes.Count];
        double total = sizes.Sum();
        if (total <= 0 || bounds.W <= 0 || bounds.H <= 0) return result;
        double scale = bounds.Area / total;
        double x = bounds.X, y = bounds.Y, w = bounds.W, h = bounds.H;

        for (int start = 0; start < sizes.Count;)
        {
            double side = Math.Max(Math.Min(w, h), 1e-9), sum = 0, min = double.MaxValue, max = 0, worst = double.MaxValue;
            int end = start;
            for (; end < sizes.Count; end++)
            {
                double a = sizes[end] * scale, s = sum + a, lo = Math.Min(min, a), hi = Math.Max(max, a);
                double ratio = Math.Max(side * side * hi / (s * s), s * s / (side * side * lo));
                if (ratio > worst) break;
                (sum, min, max, worst) = (s, lo, hi, ratio);
            }

            bool column = w >= h; // the strip runs along the shorter side
            double thick = end == sizes.Count ? (column ? w : h) : Math.Min(sum / side, column ? w : h);
            double pos = column ? y : x;
            for (int i = start; i < end; i++)
            {
                double len = sizes[i] * scale / sum * (column ? h : w);
                result[i] = column ? new(x, pos, thick, len) : new(pos, y, len, thick);
                pos += len;
            }
            if (column) { x += thick; w = Math.Max(0, w - thick); }
            else { y += thick; h = Math.Max(0, h - thick); }
            start = end;
        }
        return result;
    }

    /// <summary>Cells for everything inside <paramref name="folder"/>. A frame always comes before what it contains.</summary>
    public static List<TreemapCell> Build(SpaceNode folder, double width, double height)
    {
        var cells = new List<TreemapCell>();
        if (width > 0 && height > 0) Fill(folder, new(0, 0, width, height), 0, cells);
        return cells;
    }

    /// <summary>The innermost cell at a point.</summary>
    public static TreemapCell? HitTest(IReadOnlyList<TreemapCell> cells, double x, double y)
    {
        for (int i = cells.Count - 1; i >= 0; i--)
            if (cells[i].Rect.Contains(x, y)) return cells[i];
        return null;
    }

    static bool Fill(SpaceNode node, MapRect area, int depth, List<TreemapCell> cells)
    {
        long total = node.FullSize;
        if (total <= 0) return false;
        double scale = area.Area / total;

        var parts = new List<(SpaceRef Ref, FileKind Kind, long Size)>();
        // Both lists are sorted, so stop at the first entry too small to see.
        foreach (var c in node.Children)
        {
            if (c.Size * scale < MinCellArea) break;
            parts.Add((new(c), FileKind.Other, c.Size));
        }
        foreach (var f in node.Files)
        {
            if (f.Size * scale < MinCellArea) break;
            parts.Add((new(node, SpaceRefType.File, f), f.Kind, f.Size));
        }
        foreach (var g in node.SmallFiles)
            if (g.Bytes * scale >= MinCellArea) parts.Add((new(node, SpaceRefType.SmallFiles), g.Kind, g.Bytes));
        if (node.Unseen * scale >= MinCellArea)
            parts.Add((new(node, SpaceRefType.Unseen), FileKind.Other, node.Unseen));
        if (parts.Count == 0) return false;

        parts.Sort((a, b) => b.Size.CompareTo(a.Size));
        long rest = total - parts.Sum(p => p.Size);
        if (rest * scale >= MinCellArea) parts.Add((new(node), node.DominantKind(), rest));

        var rects = Squarify(parts.Select(p => (double)p.Size).ToList(), area);
        for (int i = 0; i < parts.Count; i++)
        {
            var (r, kind, _) = parts[i];
            var rect = rects[i];
            if (r.Type != SpaceRefType.Folder || r.Node == node)
            {
                cells.Add(new(r, kind, rect, depth, false, false));
                continue;
            }

            bool header = rect.W >= 60 && rect.H >= 44;
            double pad = header ? 3 : rect.W >= 14 && rect.H >= 14 ? 1 : 0, top = header ? HeaderHeight : pad;
            var inner = new MapRect(rect.X + pad, rect.Y + top, rect.W - 2 * pad, rect.H - top - pad);
            int at = cells.Count;
            cells.Add(new(r, kind, rect, depth, true, header));
            if (inner.W < 3 || inner.H < 3 || !Fill(r.Node, inner, depth + 1, cells))
                cells[at] = new(r, r.Node.DominantKind(), rect, depth, false, false);
        }
        return true;
    }
}
