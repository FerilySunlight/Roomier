using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Roomier.Core;
using Roomier.ViewModels;

namespace Roomier.Controls;

/// <summary>One fixed color per kind of file, used by the map, its legend and the folder tree.</summary>
public static class KindColors
{
    // In FileKind order. Programs and data fill most drives and sit side by side, so they get the most different pair.
    static readonly Brush[] Brushes = new[]
    {
        "#9887EF", "#E76624", "#E24D8B", "#D28E05", "#338CED", "#0AAC23", "#00A888", "#EB6263", "#8A8A93",
    }.Select(Frozen).ToArray();

    public static Brush Of(FileKind kind) => Brushes[(int)kind];

    internal static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}

/// <summary>
/// The disk map. Thousands of tiles are drawn into a single DrawingVisual, and hover, selection and highlighting live in
/// their own layers above it, so moving the mouse never redraws the tiles.
/// </summary>
public sealed class TreemapView : FrameworkElement
{
    static DependencyProperty Register(string name, Type type, object? value, Action<TreemapView> changed, bool twoWay = false) =>
        DependencyProperty.Register(name, type, typeof(TreemapView), new FrameworkPropertyMetadata(value,
            twoWay ? FrameworkPropertyMetadataOptions.BindsTwoWayByDefault : FrameworkPropertyMetadataOptions.None,
            (d, _) => changed((TreemapView)d)));

    public static readonly DependencyProperty FolderProperty = Register(nameof(Folder), typeof(SpaceNode), null, v => v.Rebuild());
    public static readonly DependencyProperty RevisionProperty = Register(nameof(Revision), typeof(int), 0, v => v.Rebuild());
    public static readonly DependencyProperty SelectedProperty = Register(nameof(Selected), typeof(SpaceRef), null, v => v.DrawSelection(), twoWay: true);
    public static readonly DependencyProperty HighlightProperty = Register(nameof(Highlight), typeof(FileKind?), null, v => v.DrawHighlight());
    public static readonly DependencyProperty OpenCommandProperty = Register(nameof(OpenCommand), typeof(ICommand), null, _ => { });
    public static readonly DependencyProperty UpCommandProperty = Register(nameof(UpCommand), typeof(ICommand), null, _ => { });

    public SpaceNode? Folder { get => (SpaceNode?)GetValue(FolderProperty); set => SetValue(FolderProperty, value); }
    /// <summary>Changes when the folder's contents changed, to lay the map out again.</summary>
    public int Revision { get => (int)GetValue(RevisionProperty); set => SetValue(RevisionProperty, value); }
    public SpaceRef? Selected { get => (SpaceRef?)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }
    /// <summary>Dims every other kind of file.</summary>
    public FileKind? Highlight { get => (FileKind?)GetValue(HighlightProperty); set => SetValue(HighlightProperty, value); }
    /// <summary>Runs with the <see cref="SpaceRef"/> that was double-clicked.</summary>
    public ICommand? OpenCommand { get => (ICommand?)GetValue(OpenCommandProperty); set => SetValue(OpenCommandProperty, value); }
    public ICommand? UpCommand { get => (ICommand?)GetValue(UpCommandProperty); set => SetValue(UpCommandProperty, value); }

    static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Brush[] Frames = [KindColors.Frozen("#2A2A2F"), KindColors.Frozen("#34343A")];
    static readonly Brush UnseenFill = KindColors.Frozen("#45454D"), HeaderText = KindColors.Frozen("#D4D4DA"), TileText = KindColors.Frozen("#111113"),
        Dim = KindColors.Frozen("#CC18181B"), HoverFill = KindColors.Frozen("#26FFFFFF");
    static readonly Pen HoverPen = MakePen("#B0FFFFFF", 1), SelectPen = MakePen("#FFFFFFFF", 2), SelectEdge = MakePen("#FF111113", 4);

    static Pen MakePen(string color, double width)
    {
        var p = new Pen(KindColors.Frozen(color), width);
        p.Freeze();
        return p;
    }

    readonly VisualCollection _layers;
    readonly DrawingVisual _tiles = new(), _highlight = new(), _selection = new(), _hover = new();
    readonly TextBlock _tipName = new() { FontWeight = FontWeights.SemiBold, FontSize = 13, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _tipFacts = new() { Margin = new(0, 3, 0, 0) };
    readonly TextBlock _tipPath = new() { Margin = new(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap, Foreground = Res.Brush("MutedBrush") };
    readonly ToolTip _tip;
    List<TreemapCell> _cells = [];
    TreemapCell? _over;

    public TreemapView()
    {
        Focusable = true;
        ClipToBounds = true;
        // Crisp tile edges, and much cheaper than anti-aliasing thousands of rectangles. Text stays smooth.
        foreach (var v in new[] { _tiles, _highlight }) RenderOptions.SetEdgeMode(v, EdgeMode.Aliased);
        _layers = new VisualCollection(this) { _tiles, _highlight, _selection, _hover };
        _tip = new ToolTip
        {
            PlacementTarget = this, Placement = PlacementMode.Relative, IsHitTestVisible = false,
            Content = new StackPanel { MaxWidth = 380, Children = { _tipName, _tipFacts, _tipPath } },
        };
        SizeChanged += (_, _) => Rebuild();
        IsVisibleChanged += (_, _) => { if (IsVisible) Rebuild(); else SetHover(null); };
        ContextMenuOpening += (_, _) => SetHover(null);
    }

    protected override int VisualChildrenCount => _layers.Count;
    protected override Visual GetVisualChild(int index) => _layers[index];
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    // Transparent, but makes the gaps between tiles clickable.
    protected override void OnRender(DrawingContext dc) => dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Rebuild();
    }

    // ---------- drawing ----------

    void Rebuild()
    {
        if (!IsVisible) return;
        SetHover(null);
        _cells = Folder is null ? [] : TreemapLayout.Build(Folder, ActualWidth, ActualHeight);
        DrawTiles();
        DrawHighlight();
        DrawSelection();
    }

    /// <summary>The visible part of a tile: a small gap separates it from its neighbors unless it's tiny.</summary>
    static Rect Inset(MapRect r)
    {
        double gx = r.W > 4 ? 0.5 : 0, gy = r.H > 4 ? 0.5 : 0;
        return new(r.X + gx, r.Y + gy, Math.Max(0, r.W - 2 * gx), Math.Max(0, r.H - 2 * gy));
    }

    void DrawTiles()
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        using var dc = _tiles.RenderOpen();
        foreach (var c in _cells)
        {
            var r = Inset(c.Rect);
            var fill = c.IsFrame ? Frames[c.Depth % 2] : c.Ref.Type == SpaceRefType.Unseen ? UnseenFill : KindColors.Of(c.Kind);
            dc.DrawRectangle(fill, null, r);
            bool label = c.IsFrame ? c.HasHeader : r.Width >= 54 && r.Height >= 20;
            if (!label) continue;
            var text = new FormattedText(SpaceRowVM.NameOf(c.Ref), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 11,
                c.IsFrame || c.Ref.Type == SpaceRefType.Unseen ? HeaderText : TileText, dpi)
            {
                MaxTextWidth = r.Width - 10, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
            };
            dc.DrawText(text, new Point(r.X + 5, r.Y + (c.IsFrame ? 1 : 3)));
            if (c.IsFrame || r.Height < 38) continue;
            // Several tiles can stand for one group of small files, so only whole items show a size.
            if (c.Ref.Type is SpaceRefType.File or SpaceRefType.Unseen)
                dc.DrawText(new FormattedText(Format.Bytes(c.Ref.Size), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 10.5,
                    c.Ref.Type == SpaceRefType.Unseen ? HeaderText : TileText, dpi) { MaxTextWidth = r.Width - 10, MaxLineCount = 1 },
                    new Point(r.X + 5, r.Y + 18));
        }
    }

    void DrawHighlight()
    {
        using var dc = _highlight.RenderOpen();
        if (Highlight is not { } kind) return;
        foreach (var c in _cells)
            if (!c.IsFrame && (c.Kind != kind || c.Ref.Type == SpaceRefType.Unseen)) dc.DrawRectangle(Dim, null, Inset(c.Rect));
    }

    void DrawSelection()
    {
        using var dc = _selection.RenderOpen();
        if (Selected is not { } selected) return;
        foreach (var c in CellsFor(selected))
        {
            var r = Inset(c.Rect);
            r.Inflate(-Math.Min(1, r.Width / 2), -Math.Min(1, r.Height / 2));
            dc.DrawRectangle(null, SelectEdge, r);
            dc.DrawRectangle(null, SelectPen, r);
        }
    }

    /// <summary>The tiles of an item or, when it's too small to be drawn, of the closest folder around it.</summary>
    List<TreemapCell> CellsFor(SpaceRef target)
    {
        for (var r = target; r != null && !(r.Type == SpaceRefType.Folder && r.Node == Folder);
             r = r.Container is { } c ? new SpaceRef(c) : null)
        {
            var found = _cells.Where(x => x.Ref == r).ToList();
            // A folder's frame already surrounds the leftovers tile that points to the same folder.
            if (found.Count > 0) return r.Type == SpaceRefType.Folder ? [found[0]] : found;
        }
        return [];
    }

    // ---------- mouse and keyboard ----------

    void SetHover(TreemapCell? cell)
    {
        if (cell == _over) return;
        _over = cell;
        using (var dc = _hover.RenderOpen())
            if (cell != null) dc.DrawRectangle(cell.IsFrame ? null : HoverFill, HoverPen, Inset(cell.Rect));
        if (cell is null) { _tip.IsOpen = false; return; }
        _tipName.Text = SpaceRowVM.NameOf(cell.Ref);
        _tipFacts.Text = SpaceRowVM.Facts(cell);
        _tipPath.Text = cell.Ref.FullPath;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        SetHover(TreemapLayout.HitTest(_cells, p.X, p.Y));
        if (_over is null) return;
        _tip.HorizontalOffset = p.X + 16;
        _tip.VerticalOffset = p.Y + 18;
        _tip.IsOpen = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SetHover(null);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton == MouseButton.XButton1)
        {
            UpCommand?.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
        Focus();
        var p = e.GetPosition(this);
        if (TreemapLayout.HitTest(_cells, p.X, p.Y) is not { } cell) return;
        if (e is { ChangedButton: MouseButton.Left, ClickCount: 2 }) OpenCommand?.Execute(cell.Ref);
        else SetCurrentValue(SelectedProperty, cell.Ref);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Back) UpCommand?.Execute(null);
        else if (e.Key == Key.Enter && Selected is { } s) OpenCommand?.Execute(s);
        else return;
        e.Handled = true;
    }
}
