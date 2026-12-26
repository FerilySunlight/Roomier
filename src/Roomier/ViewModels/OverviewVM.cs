using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Media;
using Roomier.Controls;
using Roomier.Core;
using Roomier.Localization;

namespace Roomier.ViewModels;

public sealed record OverviewLine(string Name, string Detail, string Value, string Glyph, Brush Color);
public sealed record KindTotal(string Name, string Value, long Size, Brush Color, RelayCommand? Open);

/// <summary>A card: a total, its three biggest items, and a way to the full list.</summary>
public sealed class OverviewCardVM(string title, string hint, Action more, string? action = null, Action? act = null) : ObservableObject
{
    public string Title { get; } = title;
    public string Hint { get; } = hint;
    public RelayCommand MoreCommand { get; } = new(more);
    public string ActionText { get; } = action ?? "";
    public RelayCommand ActionCommand { get; } = new(act ?? (() => { }));
    public bool HasAction => act != null && _hasItems;

    bool _hasItems;
    string _value = "";
    public string Value { get => _value; private set => Set(ref _value, value); }
    IReadOnlyList<OverviewLine> _lines = [];
    public IReadOnlyList<OverviewLine> Lines { get => _lines; private set => Set(ref _lines, value); }
    bool _loading = true;
    public bool IsLoading { get => _loading; set { if (Set(ref _loading, value)) Raise(nameof(IsEmpty)); } }
    public bool IsEmpty => !IsLoading && Lines.Count == 0;

    public void Show(long total, IEnumerable<OverviewLine> lines)
    {
        Lines = lines.Take(3).ToList();
        _hasItems = Lines.Count > 0;
        Value = Format.Bytes(total);
        IsLoading = false;
        Raise(nameof(IsEmpty));
        Raise(nameof(HasAction));
    }

    /// <summary>Fills the card. A failure leaves it empty: it's a summary, and the full list will say what's wrong.</summary>
    public async Task LoadAsync<T>(Func<T> read, Action<T> show)
    {
        try { show(await Task.Run(read)); }
        catch (Exception) { Show(0, []); }
    }
}

/// <summary>The Overview tab: everything at a glance, each part leading to the tab or tool behind it.</summary>
public sealed class OverviewVM : ObservableObject
{
    readonly MainVM _main;
    readonly OverviewCardVM _cache, _big, _downloads, _programs, _bin, _copies;
    bool _copiesLoaded;

    public OverviewVM(MainVM main)
    {
        _main = main;
        _cache = new(S.OverCache, S.OverCacheHint, () => main.IsCleanupTab = true);
        _big = new(S.ToolBigFiles, S.OverBigHint, () => OpenBig(null));
        _downloads = new(S.ToolDownloads, S.OverDownloadsHint, () => main.OpenTool<DownloadsTool>());
        _programs = new(S.ToolPrograms, S.OverProgramsHint, () => main.OpenTool<ProgramsTool>());
        _bin = new(S.ToolBin, S.OverBinHint, () => main.OpenTool<RecycleBinTool>(), S.OverEmptyBin, () => _ = EmptyBinAsync());
        _copies = new(S.OverCopies, S.OverCopiesHint, () => main.OpenTool<DuplicatesTool>()?.ShowCopies());
        Cards = [_cache, _big, _downloads, _programs, _bin, _copies];
        MapCommand = new RelayCommand(() => main.IsSpaceTab = true);
        main.SpaceMap.PropertyChanged += OnMapChanged;
    }

    public IReadOnlyList<OverviewCardVM> Cards { get; }
    public SpaceMapVM Map => _main.SpaceMap;
    public RelayCommand MapCommand { get; }
    public ObservableCollection<KindTotal> Kinds { get; } = [];
    public DriveVM? Drive => Map.MappedDrive ?? _main.SystemDrive;

    void OpenBig(FileKind? kind) => _main.OpenTool<BigFilesTool>()?.Filter(kind);

    internal void Opened()
    {
        Map.EnsureScanned();
        ShowCache();
        ShowDrive();
        _ = LoadAsync();
    }

    async Task LoadAsync()
    {
        bool demo = _main.IsDemo;
        OverviewLine Line(string path, long size, string detail, bool folder = false) => new(Path.GetFileName(path), detail, Format.Bytes(size),
            folder ? G.Folder : G.Document, folder ? Res.Brush("Accent2Brush") : KindColors.Of(FileKinds.Of(path)));

        var tasks = new List<Task>
        {
            _programs.LoadAsync(() => demo ? DemoData.Apps() : InstalledApps.Read(), apps => _programs.Show(apps.Sum(a => a.Size),
                apps.Where(a => a.Size > 0).Select(a => new OverviewLine(a.Name, a.Publisher, Format.Bytes(a.Size), G.Apps, Res.Brush("Accent2Brush"))))),
            LoadBinAsync(),
            _downloads.LoadAsync(() => demo ? DemoData.Downloads() : DownloadsList.Read(Env.Downloads), all => _downloads.Show(all.Sum(e => e.Size),
                all.Select(e => Line(e.Path, e.Size, Format.Ago(e.Changed), e.IsFolder)))),
        };
        if (!_copiesLoaded)
        {
            _copiesLoaded = true;
            tasks.Add(_copies.LoadAsync(() => demo ? DemoData.Copies() : DuplicateFinder.Find([Env.UserProfile], copiesOnly: true, 1), groups => _copies.Show(groups.Sum(g => g.Extra),
                groups.Select(g => Line(g.Files[1].Path, g.Extra, Path.GetDirectoryName(g.Files[1].Path) ?? "")))));
        }
        await Task.WhenAll(tasks);
    }

    Task LoadBinAsync() => _bin.LoadAsync(() => _main.IsDemo ? DemoData.Bin() : RecycleBin.Read(), items => _bin.Show(items.Sum(i => i.Size), items.Select(i =>
        new OverviewLine(Path.GetFileName(i.OriginalPath), Path.GetDirectoryName(i.OriginalPath) ?? "", Format.Bytes(i.Size), i.IsFolder ? G.Folder : G.Document,
            i.IsFolder ? Res.Brush("Accent2Brush") : KindColors.Of(FileKinds.Of(i.OriginalPath))))));

    async Task EmptyBinAsync()
    {
        if (_main.IsBusy || !await _main.ConfirmAsync(S.OverEmptyBinConfirm, S.DeepConfirmBody, S.OverEmptyBin) || _main.IsBusy) return;
        if (_main.IsDemo) { _bin.Show(0, []); return; }
        _main.IsBusy = true;
        _bin.IsLoading = true;
        try
        {
            var before = await Task.Run(Native.QueryRecycleBin);
            await Task.Run(RecycleBin.Empty);
            var freed = Math.Max(0, before.Size - (await Task.Run(Native.QueryRecycleBin)).Size);
            _main.AddToLifetime(freed);
            _main.RefreshDrives();
            _main.ShowToast(Loc.Format("DeepDone", Format.Bytes(freed)));
        }
        finally { _main.IsBusy = false; }
        await LoadBinAsync();
    }

    // The Recycle Bin has its own card.
    void ShowCache()
    {
        var safe = _main.Categories.Where(c => c.IsSafe && c.CanSelect && c.Model.Id != "recycle").ToList();
        _cache.Show(safe.Sum(c => c.Size), safe.OrderByDescending(c => c.Size)
            .Select(c => new OverviewLine(c.Title, "", Format.Bytes(c.Size), c.Glyph, Res.Brush("Accent2Brush"))));
    }

    void OnMapChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SpaceMapVM.HasData) or nameof(SpaceMapVM.IsScanning) or nameof(SpaceMapVM.Revision)) ShowDrive();
    }

    void ShowDrive()
    {
        Raise(nameof(Drive));
        Kinds.Clear();
        if (!Map.HasData || Map.Summary is not { } s) { _big.IsLoading = Map.IsScanning; return; }
        foreach (var (kind, size) in s.ByKind.Select((size, i) => ((FileKind)i, size)).Where(k => k.size > 0).OrderByDescending(k => k.size))
            Kinds.Add(new(SpaceRowVM.KindName(kind), Format.Bytes(size), size, KindColors.Of(kind), new RelayCommand(() => OpenBig(kind))));
        if (s.Unseen > 0) Kinds.Add(new(S.OverSystem, Format.Bytes(s.Unseen), s.Unseen, Res.Brush("FaintBrush"), null));
        _big.Show(s.BigFiles.TakeWhile(f => f.Size >= 100L << 20).Sum(f => f.Size), s.BigFiles.Select(f =>
            new OverviewLine(f.File!.Name, f.Node.FullPath, Format.Bytes(f.Size), G.Document, KindColors.Of(f.File.Kind))));
    }
}
