using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Roomier.Core;
using Roomier.Localization;

namespace Roomier.ViewModels;

public sealed class SpaceMapVM : ObservableObject
{
    readonly MainVM _main;
    SpaceNode? _root, _current;
    bool _recycling;
    DriveVM? _drive, _mapped; // _mapped: the drive the map on screen belongs to

    public SpaceMapVM(MainVM main)
    {
        _main = main;
        ScanCommand = new RelayCommand(() => _ = ScanAsync());
        SelectDriveCommand = new RelayCommand<DriveVM>(d =>
        {
            if (d is null || IsScanning) return;
            Select(d);
            _ = ScanAsync();
        });
        UpCommand = new RelayCommand(() => { if (_current?.Parent is { } p) Open(p); });
        OpenFile = main.IsDemo ? _ => { } : Shell.OpenFile;
        TreeOpenCommand = new RelayCommand<SpaceRef>(r => Activate(r, fromMap: false));
        MapOpenCommand = new RelayCommand<SpaceRef>(r => Activate(r, fromMap: true));
        RevealSelectedCommand = new RelayCommand(RevealSelected, () => Selected is { Type: not SpaceRefType.Unseen });
        CopySelectedCommand = new RelayCommand(() => { if (Selected is { } r) CopyPath(r.FullPath); }, () => Selected is { Type: not SpaceRefType.Unseen });
        RecycleCommand = new RelayCommand(() => _ = RecycleAsync(), () => CanRecycle(Selected));
        Kinds = Enum.GetValues<FileKind>().Select(k => new KindVM(k, ToggleKind)).ToList();
        OpenCurrentCommand = new RelayCommand(() => { if (CurrentPath is { } p) Shell.Open(p); });
        CopyCurrentCommand = new RelayCommand(() => { if (CurrentPath is { } p) CopyPath(p); });
        ExportCommand = new RelayCommand(Export);
    }

    /// <summary>The real folder behind the current view (the drive root when at the top).</summary>
    string? CurrentPath => _current is null ? null : _current.Parent is null ? _drive?.Root : _current.FullPath;

    void CopyPath(string path)
    {
        try { Clipboard.SetText(path); _main.ShowToast(S.PathCopied); }
        catch { }
    }

    void Export()
    {
        if (_root is null || _drive is null) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"roomier-space-report-{_drive.Letter.TrimEnd(':')}-{DateTime.Now:yyyy-MM-dd}.txt",
            DefaultExt = ".txt",
            Filter = "Text file (*.txt)|*.txt",
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var text = SpaceReport.Build(_root, _drive.Root, BigFiles.Select(b => b.Model), _drive.Total, _drive.Free,
                DateTime.Now, S.ReportTitle, S.ReportFolders, S.ReportFiles);
            File.WriteAllText(dialog.FileName, text);
            _main.ShowToast(S.ReportSaved);
            Shell.Reveal(dialog.FileName);
        }
        catch (Exception ex)
        {
            _main.ShowToast(S.CantSaveReport + ex.Message);
        }
    }

    public ObservableCollection<DriveVM> Drives => _main.Drives;
    /// <summary>The visible lines of the folder tree, top to bottom.</summary>
    public RowCollection Rows { get; } = [];
    public IReadOnlyList<KindVM> Kinds { get; }
    public ObservableCollection<CrumbVM> Crumbs { get; } = [];
    public ObservableCollection<BigFileVM> BigFiles { get; } = [];

    bool _scanning;
    public bool IsScanning
    {
        get => _scanning;
        private set
        {
            if (!Set(ref _scanning, value)) return;
            Raise(nameof(ShowEmpty));
            RecycleCommand.RaiseCanExecuteChanged();
        }
    }

    bool _hasData;
    public bool HasData
    {
        get => _hasData;
        private set
        {
            if (!Set(ref _hasData, value)) return;
            Raise(nameof(ShowEmpty));
            Raise(nameof(ScanButtonText));
        }
    }

    public bool ShowEmpty => !IsScanning && !HasData;
    public string ScanButtonText => HasData ? S.Rescan : S.Scan;

    string _progress = "";
    public string ProgressText { get => _progress; private set => Set(ref _progress, value); }

    string _currentSize = "";
    public string CurrentSizeText { get => _currentSize; private set => Set(ref _currentSize, value); }

    public bool CanGoUp => _current?.Parent != null;

    public ICommand ScanCommand { get; }
    public ICommand SelectDriveCommand { get; }
    public ICommand UpCommand { get; }
    public ICommand OpenCurrentCommand { get; }
    public ICommand CopyCurrentCommand { get; }
    public ICommand ExportCommand { get; }
    /// <summary>A double-click or Enter on a <see cref="SpaceRef"/>: folders are zoomed into, files are opened.</summary>
    public ICommand TreeOpenCommand { get; }
    public ICommand MapOpenCommand { get; }
    /// <summary>Opens a file by its path. Does nothing in demo mode, where the files are made up.</summary>
    public Action<string> OpenFile { get; set; }
    public RelayCommand RevealSelectedCommand { get; }
    public RelayCommand CopySelectedCommand { get; }
    public RelayCommand RecycleCommand { get; }

    bool _showBigFiles;
    public bool ShowBigFiles
    {
        get => _showBigFiles;
        set { if (Set(ref _showBigFiles, value)) Raise(nameof(ShowFolders)); }
    }
    public bool ShowFolders { get => !_showBigFiles; set => ShowBigFiles = !value; }

    void Select(DriveVM d)
    {
        foreach (var x in Drives) x.IsSpaceSelected = x == d;
        _drive = d;
    }

    public void EnsureScanned()
    {
        if (!HasData && !IsScanning) _ = ScanAsync();
    }

    async Task ScanAsync()
    {
        if (IsScanning || _recycling) return;
        var drive = _drive ?? _main.SystemDrive;
        if (drive is null) return;
        Select(drive);
        IsScanning = true;
        HasData = false;
        ProgressText = S.Starting;
        try
        {
            IReadOnlyList<BigFile> big;
            SpaceNode root;
            if (_main.IsDemo)
            {
                for (int i = 1; i <= 12; i++)
                {
                    ProgressText = $"{i * 41_337:N0} {Loc.Files(i * 41_337)} · {Format.Bytes((long)(i * 18.9 * (1L << 30)))}";
                    await Task.Delay(110);
                }
                root = DemoData.SpaceTree();
                big = DemoData.BigFiles();
            }
            else
            {
                var scanner = new SpaceScanner();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                timer.Tick += (_, _) => ProgressText = $"{scanner.Files:N0} {Loc.Files(scanner.Files)} · {Format.Bytes(scanner.Bytes)}";
                timer.Start();
                try { root = await Task.Run(() => scanner.Scan(drive.Root)); }
                finally { timer.Stop(); }
                big = scanner.BigFiles;
                // Remembered for the "What grew" tool. Never a reason for the map to fail.
                _ = Task.Run(() => { try { new SpaceHistory(SpaceHistory.DefaultFolder).Save(SpaceHistory.Take(root, drive.Root, DateTime.Now, Admin.IsElevated)); } catch { } });
            }

            root.Name = drive.Title;
            _root = root;
            _summary = null;
            _mapped = drive;
            var unseen = Math.Max(0, drive.Used - root.Size);
            root.Unseen = unseen > 1L << 30 ? unseen : 0;
            BigFiles.Clear();
            foreach (var b in big) BigFiles.Add(new BigFileVM(b));
            _selected = null;
            _selectedRow = null;
            Rows.Clear();
            Rows.Add(new SpaceRowVM(new SpaceRef(root), 0, Toggle));
            Open(root);
            HasData = true;
        }
        catch (Exception ex)
        {
            // A failed rescan keeps the previous map on screen: HasData is already false, so the
            // empty-state panel would otherwise sit on top of the stale rows and crumbs.
            if (_root is not null)
            {
                HasData = true;
                if (_mapped is not null) Select(_mapped); // the map on screen is still the previous drive's
            }
            _main.ShowToast(S.CantMapDrive + ex.Message);
        }
        finally
        {
            IsScanning = false;
        }
    }

    // ---------- shared with the Overview and the big files tool ----------

    public SpaceNode? Root => _root;
    /// <summary>The drive the current data belongs to.</summary>
    public DriveVM? MappedDrive => _mapped;

    SpaceSummary? _summary;
    /// <summary>Added up when first asked for, and again after something was removed.</summary>
    public SpaceSummary? Summary => _root is null ? null : _summary ??= SpaceSummary.Of(_root);

    public void Rescan() { if (!IsScanning) _ = ScanAsync(); }

    /// <summary>These files or folders were removed elsewhere in Roomier.</summary>
    public void Forget(IEnumerable<string> paths)
    {
        foreach (var p in paths) if (_root != null && SpaceSummary.Find(_root, p) is { } gone) TakeOut(gone);
        Changed();
    }

    void Changed()
    {
        _summary = null;
        Revision++;
    }

    // ---------- the map ----------

    /// <summary>The folder that fills the map.</summary>
    public SpaceNode? Folder => _current;

    int _revision;
    /// <summary>Goes up when the contents of the map changed.</summary>
    public int Revision { get => _revision; private set => Set(ref _revision, value); }

    FileKind? _highlight;
    public FileKind? Highlight { get => _highlight; private set => Set(ref _highlight, value); }

    void ToggleKind(KindVM kind)
    {
        Highlight = Highlight == kind.Kind ? null : kind.Kind;
        foreach (var k in Kinds) k.IsActive = k.Kind == Highlight;
    }

    void Activate(SpaceRef? r, bool fromMap)
    {
        if (r is null) return;
        // Nearly the whole map is file tiles, so there a double-click first goes to the file's folder. Once in it, it opens the file.
        if (r.Type == SpaceRefType.File && (!fromMap || r.Node == _current)) OpenFile(r.FullPath);
        else if (fromMap || r.Type == SpaceRefType.Folder) Open(r.Node);
    }

    /// <summary>Zooms the map to a folder and shows it in the tree.</summary>
    public void Open(SpaceNode node)
    {
        ShowInMap(node);
        SelectInTree(new SpaceRef(node));
        if (_selectedRow is { IsExpanded: false } row) Toggle(row);
    }

    void ShowInMap(SpaceNode node)
    {
        _current = node;
        Raise(nameof(Folder));

        var chain = new List<SpaceNode>();
        for (var n = node; n != null; n = n.Parent) chain.Insert(0, n);
        Crumbs.Clear();
        for (int i = 0; i < chain.Count; i++)
        {
            var target = chain[i];
            Crumbs.Add(new CrumbVM(target.Name, i == 0, new RelayCommand(() => Open(target))));
        }
        CurrentSizeText = Format.Bytes(node.FullSize);
        Raise(nameof(CanGoUp));
    }

    // ---------- selection, shared by the tree and the map ----------

    /// <summary>The tree should scroll to this row.</summary>
    public event Action<SpaceRowVM>? RowRevealed;

    SpaceRef? _selected;
    /// <summary>What's selected. Setting it (the map does, on click) also finds it in the tree.</summary>
    public SpaceRef? Selected
    {
        get => _selected;
        set
        {
            if (value is null || value == _selected) return;
            ShowBigFiles = false;
            SelectInTree(value);
        }
    }

    SpaceRowVM? _selectedRow;
    /// <summary>The selected line of the tree. Setting it (the tree does) also brings it into the map.</summary>
    public SpaceRowVM? SelectedRow
    {
        get => _selectedRow;
        set
        {
            // The list clears its selection while lines are added or removed. That isn't the user's choice.
            if (value is null || value == _selectedRow) return;
            SetSelection(value);
            if (_current != null && !value.Ref.Node.IsWithin(_current)) ShowInMap(value.Ref.Container ?? value.Ref.Node);
        }
    }

    void SetSelection(SpaceRowVM row)
    {
        _selectedRow = row;
        _selected = row.Ref;
        Raise(nameof(SelectedRow));
        Raise(nameof(Selected));
        RevealSelectedCommand.RaiseCanExecuteChanged();
        CopySelectedCommand.RaiseCanExecuteChanged();
        RecycleCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Opens the folders that lead to an item and selects its line.</summary>
    void SelectInTree(SpaceRef target)
    {
        var chain = new Stack<SpaceNode>();
        for (var n = target.Container; n != null; n = n.Parent) chain.Push(n);
        foreach (var n in chain)
            if (RowOf(new SpaceRef(n)) is { IsExpanded: false } folder) Toggle(folder);

        if (RowOf(target) is not { } row) return;
        SetSelection(row);
        RowRevealed?.Invoke(row);
    }

    SpaceRowVM? RowOf(SpaceRef target) => Rows.FirstOrDefault(r => r.Ref == target);

    // ---------- the tree ----------

    /// <summary>Opens or closes a folder in the tree.</summary>
    void Toggle(SpaceRowVM row)
    {
        int index = Rows.IndexOf(row);
        if (index < 0 || !row.CanExpand) return;
        if (row.IsExpanded)
        {
            row.IsExpanded = false;
            int count = CountBelow(index);
            bool hidesSelection = _selectedRow != null && Rows.IndexOf(_selectedRow) is var at && at > index && at <= index + count;
            if (hidesSelection) SetSelection(row);
            Rows.RemoveMany(index + 1, count);
        }
        else
        {
            row.IsExpanded = true;
            Rows.InsertMany(index + 1, ChildRows(row));
        }
        Raise(nameof(SelectedRow)); // a big change to the list drops its selection
    }

    int CountBelow(int index)
    {
        int end = index + 1;
        while (end < Rows.Count && Rows[end].Depth > Rows[index].Depth) end++;
        return end - index - 1;
    }

    List<SpaceRowVM> ChildRows(SpaceRowVM row)
    {
        var node = row.Ref.Node;
        var refs = node.Children.Where(c => c.TotalFiles > 0).Select(c => new SpaceRef(c)).ToList();
        refs.AddRange(node.Files.Select(f => new SpaceRef(node, SpaceRefType.File, f)));
        if (node.SmallCount > 0) refs.Add(new SpaceRef(node, SpaceRefType.SmallFiles));
        if (node.Unseen > 0) refs.Add(new SpaceRef(node, SpaceRefType.Unseen));
        return refs.OrderByDescending(r => r.Size).Select(r => new SpaceRowVM(r, row.Depth + 1, Toggle)).ToList();
    }

    /// <summary>Right arrow: open the folder, or step into it. Left arrow: close it, or step out.</summary>
    public void StepTree(bool into)
    {
        if (_selectedRow is not { } row) return;
        if (row.CanExpand && row.IsExpanded != into) Toggle(row);
        else if (into && row.IsExpanded && Rows.IndexOf(row) + 1 < Rows.Count) MoveTo(Rows[Rows.IndexOf(row) + 1]);
        else if (!into && row.Ref.Container is { } parent && RowOf(new SpaceRef(parent)) is { } up) MoveTo(up);

        void MoveTo(SpaceRowVM target)
        {
            SelectedRow = target;
            RowRevealed?.Invoke(target);
        }
    }

    // ---------- actions on the selected item ----------

    void RevealSelected()
    {
        if (Selected is not { } r) return;
        if (r.Type == SpaceRefType.SmallFiles) Shell.Open(r.Node.FullPath);
        else Shell.Reveal(r.FullPath);
    }

    bool CanRecycle(SpaceRef? r) => !IsScanning && !_recycling && r is { Type: SpaceRefType.Folder or SpaceRefType.File, Container: not null }
                                    && FileOps.CanRecycle(r.FullPath);

    async Task RecycleAsync()
    {
        if (Selected is not { } target || !CanRecycle(target) || _root is not { } root) return;
        var path = target.FullPath;
        var facts = $"{path}\n{Format.Bytes(target.Size)} · {target.FileCount:N0} {Loc.Files(target.FileCount)}\n\n";
        if (!await _main.ConfirmAsync(S.MoveToBinTitle, facts + S.MoveToBinWarning, S.MoveToBin)) return;
        if (!CanRecycle(target) || root != _root) return;

        _recycling = true;
        RecycleCommand.RaiseCanExecuteChanged();
        try
        {
            if (await _main.MoveToBinAsync(path, SpaceRowVM.NameOf(target))) RemoveFromView(target);
        }
        finally
        {
            _recycling = false;
            RecycleCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Takes a recycled item out of the tree, the map and the biggest files without scanning again.</summary>
    void RemoveFromView(SpaceRef gone)
    {
        TakeOut(gone);
        Changed();
    }

    void TakeOut(SpaceRef gone)
    {
        var parent = gone.Container!;
        if (!SpaceNode.Remove(gone)) return;

        var path = gone.FullPath;
        foreach (var b in BigFiles.Where(b => SafeFs.IsInside(b.Model.FullPath, path)).ToList()) BigFiles.Remove(b);

        if (RowOf(gone) is { } row)
        {
            int index = Rows.IndexOf(row);
            Rows.RemoveMany(index, CountBelow(index) + 1);
        }
        // Percentages changed for everything in the folders above, so refresh every line.
        foreach (var r in Rows) r.Refresh();

        if (_current is null || _current.IsWithin(gone.Node) && gone.Type == SpaceRefType.Folder) ShowInMap(parent);
        CurrentSizeText = Format.Bytes(_current!.FullSize);
        if (RowOf(new SpaceRef(parent)) is { } up) SetSelection(up);
    }
}

public sealed record CrumbVM(string Name, bool IsFirst, ICommand Command)
{
    public bool ShowSeparator => !IsFirst;
}

public sealed class BigFileVM
{
    public BigFileVM(BigFile file)
    {
        Model = file;
        Name = Path.GetFileName(file.FullPath);
        Folder = Path.GetDirectoryName(file.FullPath) ?? "";
        SizeText = Format.Bytes(file.Size);
        // A virtual disk's folder says nothing useful; what it belongs to does.
        Hint = DiskLabel.Describe(file.FullPath) ?? Folder;
        RevealCommand = new RelayCommand(() => Shell.Reveal(file.FullPath));
    }

    public BigFile Model { get; }
    public string Name { get; }
    public string Folder { get; }
    public string Hint { get; }
    public string SizeText { get; }
    public ICommand RevealCommand { get; }
}
