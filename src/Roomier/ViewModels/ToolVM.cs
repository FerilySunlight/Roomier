using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using Roomier.Core;
using Roomier.Localization;

namespace Roomier.ViewModels;

/// <summary>A line in a tool's list: a heading, or an item that may have a checkbox, a switch or a button.</summary>
public sealed class ToolRowVM : ObservableObject
{
    public bool IsHeader { get; init; }
    public bool IsItem => !IsHeader;
    public string Name { get; init; } = "";
    public string Glyph { get; init; } = G.Document;
    public string? Path { get; init; }
    public long Size { get; init; }
    /// <summary>The engine's own record for this row.</summary>
    public object? Data { get; init; }

    string _detail = "", _value = "";
    public string Detail { get => _detail; set => Set(ref _detail, value); }
    public string Value { get => _value; set => Set(ref _value, value); }

    public bool HasCheck { get; init; }
    public bool CanSelect { get; init; } = true;
    /// <summary>Asked before a tick is set.</summary>
    internal Func<ToolRowVM, bool>? Allow { get; set; }
    internal Action? SelectionChanged { get; set; }
    bool _selected;
    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (value && (!CanSelect || Allow?.Invoke(this) == false)) { Raise(); return; }
            if (Set(ref _selected, value)) SelectionChanged?.Invoke();
        }
    }

    /// <summary>Runs when the switch is flipped. False puts it back.</summary>
    public Func<bool, bool>? Switch { get; init; }
    public bool HasSwitch => Switch != null;
    bool _on;
    public bool IsOn { get => _on; set { if (_on != value && Switch?.Invoke(value) != false) _on = value; Raise(); } }
    public bool StartsOn { init => _on = value; }

    public string ActionText { get; init; } = "";
    public RelayCommand? Action { get; init; }
    public bool HasAction => Action != null;

    public static ToolRowVM Header(string name, string value = "") => new() { IsHeader = true, Name = name, Value = value };
}

public sealed class ToolRows : ObservableCollection<ToolRowVM>
{
    public void Load(IEnumerable<ToolRowVM> rows)
    {
        var list = rows.ToList();
        Items.Clear();
        foreach (var r in list) Items.Add(r);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

public sealed class ToolChoiceVM(string text, Action pick) : ObservableObject
{
    public string Text { get; } = text;
    public RelayCommand PickCommand { get; } = new(pick);
    bool _active;
    public bool IsActive { get => _active; set => Set(ref _active, value); }
}

/// <summary>One utility on the Tools tab. They all look the same: options on top, a list, and a button for what's ticked.</summary>
public abstract class ToolVM : ObservableObject
{
    protected readonly MainVM Main;
    readonly string _id;
    CancellationTokenSource? _cts;

    protected ToolVM(MainVM main, string id, string glyph)
    {
        Main = main;
        _id = id;
        Glyph = glyph;
        RunCommand = new RelayCommand(() => { if (IsBusy) _cts?.Cancel(); else _ = RunAsync(); });
        ApplyCommand = new RelayCommand(() => _ = ApplyPickedAsync(), () => !IsBusy && Picked.Count > 0);
        TickAllCommand = new RelayCommand(TickAll);
        PickFolderCommand = new RelayCommand(() =>
        {
            var d = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = Directory.Exists(PathText) ? PathText : "" };
            if (d.ShowDialog() == true) { PathText = d.FolderName; if (!IsBusy) _ = RunAsync(); }
        });
        PickFileCommand = new RelayCommand(() =>
        {
            var d = new Microsoft.Win32.OpenFileDialog { DereferenceLinks = false };
            if (d.ShowDialog() == true) { PathText = d.FileName; if (!IsBusy) _ = RunAsync(); }
        });
    }

    public string Glyph { get; }
    public string Title => Loc.Get("Tool" + _id);
    public string Hint => Loc.Get($"Tool{_id}Hint");
    public ToolRows Rows { get; } = [];

    public RelayCommand RunCommand { get; }
    public RelayCommand ApplyCommand { get; }
    public RelayCommand TickAllCommand { get; }
    public RelayCommand PickFolderCommand { get; }
    public RelayCommand PickFileCommand { get; }

    protected virtual string StartText => S.ToolFind;
    public string RunText => IsBusy ? S.ToolStop : StartText;
    /// <summary>Loads by itself when it's opened. For tools that are quick and only read.</summary>
    protected virtual bool RunsWhenOpened => false;
    public virtual bool HasPath => false;
    public virtual bool CanPickFile => false;
    public virtual bool HasTickAll => false;
    /// <summary>Empty when there's nothing to tick.</summary>
    public virtual string ApplyLabel => "";
    public bool HasApply => ApplyLabel.Length > 0;

    string _path = "";
    public string PathText { get => _path; set => Set(ref _path, value); }

    public ObservableCollection<ToolChoiceVM> Choices { get; } = [];
    public ObservableCollection<ToolChoiceVM> MoreChoices { get; } = [];
    protected static void Offer(ObservableCollection<ToolChoiceVM> into, IEnumerable<string> texts, int active, Action<int> picked)
    {
        into.Clear();
        int i = 0;
        foreach (var t in texts)
        {
            int index = i++;
            into.Add(new ToolChoiceVM(t, () =>
            {
                for (int k = 0; k < into.Count; k++) into[k].IsActive = k == index;
                picked(index);
            }) { IsActive = index == active });
        }
    }

    bool _busy;
    public bool IsBusy
    {
        get => _busy;
        private set
        {
            if (!Set(ref _busy, value)) return;
            Raise(nameof(RunText));
            ApplyCommand.RaiseCanExecuteChanged();
        }
    }

    string _status = "";
    public string Status { get => _status; protected set => Set(ref _status, value); }
    bool _ran;

    internal void Opened()
    {
        if (RunsWhenOpened && !_ran && !IsBusy) _ = RunAsync();
    }

    protected abstract Task LoadAsync(CancellationToken ct);
    protected abstract IEnumerable<ToolRowVM> Demo();
    protected virtual bool HasDemo => true;
    public virtual string TickAllLabel => S.ToolTickAll;
    /// <summary>These rows are gone. Called before the list is shown again.</summary>
    protected virtual void Removed(IReadOnlyList<ToolRowVM> rows) { }

    internal async Task RunAsync()
    {
        if (IsBusy) return;
        _ran = true;
        _cts = new CancellationTokenSource();
        Status = S.ToolWorking;
        IsBusy = true;
        try
        {
            if (Main.IsDemo && HasDemo) { await Task.Delay(250); Show(Demo()); }
            else await LoadAsync(_cts.Token);
        }
        catch (OperationCanceledException) { Status = Rows.Count == 0 ? S.ToolStopped : ""; }
        catch (Exception ex) { Show([]); Status = ex.Message; }
        finally
        {
            IsBusy = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    protected void Show(IEnumerable<ToolRowVM> rows, string? empty = null)
    {
        Rows.Load(rows);
        foreach (var r in Rows) r.SelectionChanged = Recount;
        Recount();
        if (Rows.Count == 0) Status = empty ?? S.ToolNothing;
    }

    /// <summary>Shows progress from another thread, but not more often than anyone can read it.</summary>
    protected IProgress<T> Reporter<T>(Func<T, string> text)
    {
        long last = 0;
        return new Progress<T>(v =>
        {
            if (!IsBusy || Environment.TickCount64 - last < 100) return;
            last = Environment.TickCount64;
            Status = text(v);
        });
    }

    // ---------- ticked rows ----------

    protected List<ToolRowVM> Picked => Rows.Where(r => r.IsSelected).ToList();

    void Recount()
    {
        ApplyCommand.RaiseCanExecuteChanged();
        var picked = Picked;
        if (HasApply) Status = Loc.Format("DeepSelected", picked.Count, Format.Bytes(picked.Sum(r => r.Size)));
        else if (Rows.Count > 0) Status = "";
    }

    protected virtual void TickAll() { }

    async Task ApplyPickedAsync()
    {
        var picked = Picked;
        if (IsBusy || picked.Count == 0) return;
        if (!await Main.ConfirmAsync(ConfirmTitle, Loc.Format("DeepSelected", picked.Count, Format.Bytes(picked.Sum(r => r.Size))) + "\n\n" + ConfirmBody, ApplyLabel) || IsBusy) return;

        IsBusy = true;
        var gone = new List<ToolRowVM>();
        try
        {
            foreach (var r in picked)
            {
                Status = r.Name;
                try { if (Main.IsDemo || await Task.Run(() => Remove(r))) gone.Add(r); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
            }
        }
        finally { IsBusy = false; }
        Removed(gone);
        Show(WithoutEmptyHeaders(Rows.Except(gone).ToList()));
        Main.RefreshDrives();
        var text = Loc.Format("ToolRemoved", gone.Count, Format.Bytes(gone.Sum(r => r.Size)));
        Main.ShowToast(gone.Count < picked.Count ? text + " " + Loc.Format("ToolNotRemoved", picked.Count - gone.Count) : text);
    }

    protected virtual string ConfirmTitle => S.MoveToBinTitle;
    protected virtual string ConfirmBody => S.MoveToBinWarning;

    /// <summary>Removes what a ticked row stands for. Off the UI thread. True when it's gone.</summary>
    protected virtual bool Remove(ToolRowVM row) => ToBin(row.Path!);

    /// <summary>To the Recycle Bin, through the same guards as everywhere else.</summary>
    protected static bool ToBin(string path)
    {
        if (!FileOps.CanRecycle(path) || !FileOps.Exists(path)) return false;
        FileOps.Recycle(path, null);
        return !FileOps.Exists(path);
    }

    protected virtual IEnumerable<ToolRowVM> WithoutEmptyHeaders(List<ToolRowVM> rows) =>
        rows.Where((r, i) => !r.IsHeader || i + 1 < rows.Count && !rows[i + 1].IsHeader);

    protected static ToolRowVM Item(string path, long size, string? name = null, string? detail = null, bool folder = false, object? data = null, bool ticked = false) => new()
    {
        Name = name ?? System.IO.Path.GetFileName(path), Path = path, Size = size, Value = Format.Bytes(size), Detail = detail ?? System.IO.Path.GetDirectoryName(path) ?? "",
        Glyph = folder ? G.Folder : G.Document, HasCheck = true, CanSelect = FileOps.CanRecycle(path), Data = data, IsSelected = ticked,
    };
}

/// <summary>The Tools tab.</summary>
public sealed class ToolsVM : ObservableObject
{
    public ToolsVM(MainVM main)
    {
        Tools =
        [
            new BigFilesTool(main), new DuplicatesTool(main), new DownloadsTool(main), new RecycleBinTool(main), new DevCachesTool(main), new ProgramsTool(main),
            new GrowthTool(main), new ActivityTool(main), new StartupTool(main), new LocksTool(main),
        ];
        _selected = Tools[0];
    }

    public IReadOnlyList<ToolVM> Tools { get; }
    ToolVM _selected;
    public ToolVM Selected
    {
        get => _selected;
        set
        {
            if (value is null || !Set(ref _selected, value)) return;
            value.Opened();
        }
    }
}
