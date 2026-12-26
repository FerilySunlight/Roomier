using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Roomier.Controls;
using Roomier.Core;
using Roomier.Localization;

namespace Roomier.ViewModels;

/// <summary>One visible line of the folder tree. The tree is a flat list, so only the lines on screen cost anything.</summary>
public sealed class SpaceRowVM : ObservableObject
{
    public SpaceRowVM(SpaceRef target, int depth, Action<SpaceRowVM> toggle)
    {
        Ref = target;
        Depth = depth;
        ToggleCommand = new RelayCommand(() => toggle(this));
    }

    public SpaceRef Ref { get; }
    public int Depth { get; }
    public ICommand ToggleCommand { get; }

    public string Name => NameOf(Ref);
    public string FullPath => Ref.FullPath;
    public string SizeText => Format.Bytes(Ref.Size);
    public string PercentText => $"{Ref.Fraction * 100:0.0}%";
    public string FilesText => Ref.Type == SpaceRefType.Unseen ? "" : Ref.FileCount.ToString("N0");
    public string AccessibleName => $"{Name}, {SizeText}, {PercentText}";
    public Thickness Indent => new(Math.Min(Depth, 14) * 12, 0, 0, 0);

    public bool CanExpand => Ref is { Type: SpaceRefType.Folder, Node: var n } && (n.Children.Count > 0 || n.FileCount > 0 || n.Unseen > 0);
    bool _expanded;
    public bool IsExpanded
    {
        get => _expanded;
        set { if (Set(ref _expanded, value)) Raise(nameof(Chevron)); }
    }
    public string Chevron => IsExpanded ? G.ChevronDown : G.ChevronRight;

    public string Glyph => Ref.Type switch { SpaceRefType.Folder => G.Folder, SpaceRefType.Unseen => G.Shield, _ => G.Document };
    public Brush GlyphBrush => Ref switch
    {
        { Type: SpaceRefType.Folder } => Res.Brush("Accent2Brush"),
        { File: { } f } => KindColors.Of(f.Kind),
        _ => Res.Brush("FaintBrush"),
    };

    /// <summary>Sizes changed: update everything shown.</summary>
    public void Refresh() => RaiseAll();

    public static string NameOf(SpaceRef r) => r.Type switch
    {
        SpaceRefType.File => r.File!.Name,
        SpaceRefType.SmallFiles => Loc.Format("SmallerFiles", r.Node.SmallCount.ToString("N0")),
        SpaceRefType.Unseen => S.LockedSystemFiles,
        _ => r.Node.Name,
    };

    /// <summary>The tooltip line of a map tile: size, share of its folder, and what it is.</summary>
    public static string Facts(TreemapCell cell)
    {
        var r = cell.Ref;
        var text = $"{Format.Bytes(r.Size)} · {r.Fraction * 100:0.0}%";
        return r.Type switch
        {
            SpaceRefType.File => $"{text} · {KindName(cell.Kind)}",
            SpaceRefType.Unseen => text,
            _ => $"{text} · {r.FileCount:N0} {Loc.Files(r.FileCount)}",
        };
    }

    public static string KindName(FileKind kind) => Loc.Get("Kind" + kind);
}

/// <summary>A legend entry. Clicking it dims every other kind on the map.</summary>
public sealed class KindVM(FileKind kind, Action<KindVM> toggle) : ObservableObject
{
    public FileKind Kind { get; } = kind;
    public string Name => SpaceRowVM.KindName(Kind);
    public Brush Brush => KindColors.Of(Kind);
    public ICommand ToggleCommand => new RelayCommand(() => toggle(this));
    bool _active;
    public bool IsActive { get => _active; set => Set(ref _active, value); }
}

/// <summary>Adds or removes a folder's lines in one step: some folders hold tens of thousands.</summary>
public sealed class RowCollection : ObservableCollection<SpaceRowVM>
{
    const int OneByOne = 60;

    public void InsertMany(int index, IReadOnlyList<SpaceRowVM> rows)
    {
        if (rows.Count <= OneByOne)
        {
            for (int i = 0; i < rows.Count; i++) Insert(index + i, rows[i]);
            return;
        }
        ((List<SpaceRowVM>)Items).InsertRange(index, rows);
        Reset();
    }

    public void RemoveMany(int index, int count)
    {
        if (count <= OneByOne)
        {
            for (int i = 0; i < count; i++) RemoveAt(index);
            return;
        }
        ((List<SpaceRowVM>)Items).RemoveRange(index, count);
        Reset();
    }

    void Reset()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
