using Roomier.Core;
using Roomier.Localization;

namespace Roomier.ViewModels;

/// <summary>Every big file on a drive, from the same scan as Space map.</summary>
public sealed class BigFilesTool : ToolVM
{
    static readonly long[] Sizes = [10L << 20, 100L << 20, 1L << 30];
    const int MaxRows = 3000;
    long _from = Sizes[1];
    FileKind? _kind;
    bool _loaded;

    public BigFilesTool(MainVM main) : base(main, "BigFiles", "\uE7C3")
    {
        Offer(Choices, Sizes.Select(s => Loc.Format("BigFrom", Format.Bytes(s))), 1, i => { _from = Sizes[i]; ShowFiles(); });
        Offer(MoreChoices, Enum.GetValues<FileKind>().Select(SpaceRowVM.KindName).Prepend(S.BigAllTypes), 0, i => { _kind = i == 0 ? null : (FileKind)(i - 1); ShowFiles(); });
    }

    protected override string StartText => S.ToolRefresh;
    protected override bool RunsWhenOpened => true;
    public override string ApplyLabel => S.MoveToBin;

    /// <summary>Shows one type of file, as picked on the Overview.</summary>
    public void Filter(FileKind? kind)
    {
        Choices[kind is null ? 1 : 0].PickCommand.Execute(null);
        MoreChoices[kind is null ? 0 : (int)kind + 1].PickCommand.Execute(null);
    }

    protected override async Task LoadAsync(CancellationToken ct)
    {
        var map = Main.SpaceMap;
        // The first time the scan that's already there will do. After that the button means "look again".
        if (_loaded || map.Root is null) map.Rescan();
        while (map.IsScanning)
        {
            ct.ThrowIfCancellationRequested();
            Status = map.ProgressText;
            await Task.Delay(120, CancellationToken.None);
        }
        _loaded = true;
        ShowFiles();
    }

    void ShowFiles()
    {
        if (Main.SpaceMap.Summary is not { } all) return;
        var files = all.BigFiles.Where(f => f.Size >= _from && (_kind is null || f.File!.Kind == _kind)).ToList();
        Show(files.Take(MaxRows).Select(f => Item(f.FullPath, f.Size))
            .Prepend(ToolRowVM.Header($"{Main.SpaceMap.MappedDrive?.Title} · {files.Count:N0} {Loc.Files(files.Count)}", Format.Bytes(files.Sum(f => f.Size))))
            .Where(r => r.IsItem || files.Count > 0));
    }

    protected override void Removed(IReadOnlyList<ToolRowVM> rows) => Main.SpaceMap.Forget(rows.Select(r => r.Path!));
    protected override IEnumerable<ToolRowVM> WithoutEmptyHeaders(List<ToolRowVM> rows) { ShowFiles(); return Rows.ToList(); }

    protected override IEnumerable<ToolRowVM> Demo() => throw new NotSupportedException();
    protected override bool HasDemo => false; // the map's made-up drive is used
}

public sealed class RecycleBinTool(MainVM main) : ToolVM(main, "Bin", G.Delete)
{
    List<BinItem> _items = [];
    protected override string StartText => S.ToolRefresh;
    protected override bool RunsWhenOpened => true;
    public override bool HasTickAll => true;
    public override string TickAllLabel => S.BinTickAll;
    public override string ApplyLabel => S.DeletePermanently;
    protected override string ConfirmTitle => S.DeleteTheseForGood;
    protected override string ConfirmBody => S.DeepConfirmBody;

    protected override async Task LoadAsync(CancellationToken ct)
    {
        _items = await Task.Run(RecycleBin.Read, ct);
        ShowItems();
    }

    void ShowItems() => Show(_items.Select(i => new ToolRowVM
    {
        Name = Path.GetFileName(i.OriginalPath), Detail = $"{Loc.Format("BinDeleted", Format.Ago(i.Deleted))} · {Path.GetDirectoryName(i.OriginalPath)}",
        Glyph = i.IsFolder ? G.Folder : G.Document, Size = i.Size, Value = Format.Bytes(i.Size), HasCheck = true, Data = i,
        ActionText = S.BinRestore, Action = new RelayCommand(() => _ = RestoreAsync(i)),
    }), S.BinEmpty);

    async Task RestoreAsync(BinItem i)
    {
        if (IsBusy) return;
        try
        {
            if (!Main.IsDemo && !await Task.Run(() => RecycleBin.Restore(i))) { Main.ShowToast(Loc.Format("BinOccupied", Path.GetFileName(i.OriginalPath))); return; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Main.ShowToast(ex.Message); return; }
        _items.Remove(i);
        ShowItems();
        Main.ShowToast(Loc.Format("BinRestored", i.OriginalPath));
    }

    protected override void TickAll() { foreach (var r in Rows) r.IsSelected = true; }
    protected override bool Remove(ToolRowVM row) => RecycleBin.Delete((BinItem)row.Data!);
    protected override void Removed(IReadOnlyList<ToolRowVM> rows)
    {
        _items.RemoveAll(i => rows.Any(r => ReferenceEquals(r.Data, i)));
        Main.AddToLifetime(rows.Sum(r => r.Size));
    }

    protected override IEnumerable<ToolRowVM> Demo()
    {
        _items = DemoData.Bin();
        ShowItems();
        return Rows.ToList();
    }
}
