using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Roomier.Controls;
using Roomier.Core;
using Roomier.Localization;

namespace Roomier.ViewModels;

public sealed class FoundRowVM(FoundItem item) : ObservableObject
{
    FoundItem _item = item;
    /// <summary>Changes when the same file got a new size or date.</summary>
    public FoundItem Item { get => _item; set { if (_item != value) { _item = value; RaiseAll(); } } }
    public string Name => Item.Name;
    public string Folder => Item.Folder;
    public string FullPath => Item.FullPath;
    public string SizeText => Item.Size is { } s ? Format.Bytes(s) : "";
    public string ModifiedText => Item.Modified?.ToString("g") ?? "";
    public string Glyph => Item.IsFolder ? G.Folder : G.Document;
    public Brush GlyphBrush => Item.IsFolder ? Res.Brush("Accent2Brush") : KindColors.Of(FileKinds.Of(Item.Name));
}

public sealed class ResultCollection : ObservableCollection<FoundRowVM>
{
    /// <summary>With more changes than this, one big notification is cheaper than many small ones.</summary>
    const int MaxEdits = 120;

    /// <summary>
    /// Makes the list equal to <paramref name="items"/>. Files that stay keep their row, so the selection and the scroll
    /// position survive while the list moves under them.
    /// </summary>
    public void Update(IReadOnlyList<FoundItem> items)
    {
        var old = new Dictionary<string, FoundRowVM>(Count);
        foreach (var r in this) old.TryAdd(r.FullPath, r);
        var rows = new List<FoundRowVM>(items.Count);
        var kept = new HashSet<FoundRowVM>();
        foreach (var i in items)
        {
            if (!old.TryGetValue(i.FullPath, out var row)) row = new FoundRowVM(i);
            else if (!kept.Add(row)) continue;
            else row.Item = i;
            rows.Add(row);
        }

        if (Count - kept.Count + rows.Count - kept.Count > MaxEdits)
        {
            Items.Clear();
            foreach (var r in rows) Items.Add(r);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            return;
        }
        for (int i = Count - 1; i >= 0; i--) if (!kept.Contains(this[i])) RemoveAt(i);
        for (int i = 0; i < rows.Count; i++)
        {
            if (i < Count && this[i] == rows[i]) continue;
            if (kept.Contains(rows[i])) Move(IndexOf(rows[i]), i);
            else Insert(i, rows[i]);
        }
    }

    /// <summary>Adds the next page. The list may have shifted since the last one, so rows already here are skipped.</summary>
    public void Append(IEnumerable<FoundItem> items)
    {
        var known = this.Select(r => r.FullPath).ToHashSet();
        foreach (var i in items) if (known.Add(i.FullPath)) Add(new FoundRowVM(i));
    }
}

/// <summary>
/// The Fast Search tab: a live list of files, newest first until something else is picked. More rows are fetched while
/// scrolling, and about once a second the loaded part is compared with Everything's current answer.
/// Only one question is with Everything at a time; a new search goes before loading more, and both before live updates.
/// </summary>
public sealed class FastSearchVM : ObservableObject
{
    public const int DebounceMs = 130, FirstPage = 200, NextPage = 500, LiveMs = 1000, MaxRows = 10_000;

    readonly MainVM _main;
    readonly ISearchBackend _backend;
    readonly TimeSpan _patience;
    int _typed, _wanted, _answered, _liveRun;
    bool _pumping, _more, _refresh, _live, _recycling, _starting;
    SearchQuery _shown = new("");
    long _total;

    public FastSearchVM(MainVM main, ISearchBackend backend, TimeSpan? patience = null)
    {
        _main = main;
        _backend = backend;
        _patience = patience ?? TimeSpan.FromSeconds(8);
        OpenCommand = new RelayCommand(() => { if (_selected is { } r && !_main.IsDemo) Shell.OpenFile(r.FullPath); }, () => _selected != null);
        RevealCommand = new RelayCommand(() => { if (_selected is { } r && !_main.IsDemo) Shell.Select(r.FullPath); }, () => _selected != null);
        CopyCommand = new RelayCommand(Copy, () => _selected != null);
        RecycleCommand = new RelayCommand(() => _ = RecycleAsync(), () => CanRecycle(_selected));
        FixCommand = new RelayCommand(Fix);
        RetryCommand = new RelayCommand(SearchNow);
    }

    public ResultCollection Results { get; } = [];
    public RelayCommand OpenCommand { get; }
    public RelayCommand RevealCommand { get; }
    public RelayCommand CopyCommand { get; }
    public RelayCommand RecycleCommand { get; }
    public RelayCommand FixCommand { get; }
    public RelayCommand RetryCommand { get; }

    // ---------- the question ----------

    string _text = "";
    public string Text { get => _text; set { if (Set(ref _text, value)) _ = SearchSoonAsync(); } }
    bool _regex, _matchPath, _matchCase;
    public bool Regex { get => _regex; set { if (Set(ref _regex, value)) _ = SearchSoonAsync(); } }
    public bool MatchPath { get => _matchPath; set { if (Set(ref _matchPath, value)) _ = SearchSoonAsync(); } }
    public bool MatchCase { get => _matchCase; set { if (Set(ref _matchCase, value)) _ = SearchSoonAsync(); } }
    bool _hideFuture;
    /// <summary>Remembered between launches by DesktopController.</summary>
    public bool HideFuture { get => _hideFuture; set { if (Set(ref _hideFuture, value)) _ = SearchSoonAsync(); } }

    public SearchSort Sort { get; private set; } = SearchSort.Modified;
    public bool Descending { get; private set; } = true;

    /// <summary>Everything does the sorting, so the order is right across all matches and not only the rows shown.</summary>
    public void SortBy(SearchSort sort)
    {
        // Biggest and newest first is what people look for.
        Descending = sort == Sort ? !Descending : sort is SearchSort.Size or SearchSort.Modified;
        Sort = sort;
        SearchNow();
    }

    async Task SearchSoonAsync()
    {
        int mine = ++_typed;
        await Task.Delay(DebounceMs);
        if (mine == _typed) SearchNow();
    }

    void SearchNow()
    {
        _wanted++;
        Pump();
    }

    /// <summary>The table is scrolled close to its end.</summary>
    public void LoadMore()
    {
        if (HasProblem || Results.Count == 0 || Results.Count >= Math.Min(_total, MaxRows)) return;
        _more = true;
        Pump();
    }

    // ---------- live updates ----------

    /// <summary>On while the tab can be seen. The first time it also fills the list.</summary>
    public bool IsLive
    {
        get => _live;
        set
        {
            if (!Set(ref _live, value)) return;
            _liveRun++;
            if (value) _ = LiveAsync(_liveRun);
        }
    }

    /// <summary>Holds the list still, while a right-click menu is open for one of its rows.</summary>
    public bool IsPaused { get; set; }
    /// <summary>The first row is in view, so rows loaded by scrolling down earlier can go.</summary>
    public bool IsAtTop { get; set; } = true;

    async Task LiveAsync(int run)
    {
        while (run == _liveRun)
        {
            var took = Stopwatch.StartNew();
            if (Results.Count == 0 || HasProblem) SearchNow(); // also notices when Everything comes back
            else if (!IsPaused)
            {
                _refresh = true;
                Pump();
            }
            while (_pumping) await Task.Delay(50);
            // A slow answer (a regex over millions of files) means asking less often, so Everything isn't kept busy.
            await Task.Delay((int)Math.Clamp(took.ElapsedMilliseconds * 8, LiveMs, 30_000));
        }
    }

    // ---------- asking Everything ----------

    void Pump()
    {
        if (!_pumping) _ = PumpAsync();
    }

    async Task PumpAsync()
    {
        _pumping = true;
        try
        {
            while (true)
            {
                if (_answered != _wanted)
                {
                    _answered = _wanted;
                    _more = _refresh = false;
                    await Guarded(AnswerAsync);
                }
                else if (_more)
                {
                    _more = false;
                    await Guarded(MoreAsync);
                }
                else if (_refresh)
                {
                    _refresh = false;
                    await Guarded(RefreshAsync);
                }
                else break;
            }
        }
        finally { _pumping = false; }
    }

    async Task Guarded(Func<Task> ask)
    {
        try { await ask(); }
        catch (SearchUnavailableException ex) { Fail(ex.Problem); }
        catch (Exception) { Fail(SearchProblem.NotResponding); }
        finally { IsSearching = false; }
    }

    bool Outdated => _answered != _wanted;

    /// <summary>A new question. Nothing typed means every file, as in Everything itself.</summary>
    async Task AnswerAsync()
    {
        var q = new SearchQuery(Text.Trim(), Regex, MatchPath, MatchCase, Sort, Descending) { HideFuture = HideFuture };
        IsSearching = !HasProblem;
        var page = await Patiently(() => _backend.Search(q, 0, FirstPage));
        if (Outdated) return;
        _shown = q;
        Problem = SearchProblem.None;
        Show(page);
        Answered?.Invoke();
    }

    /// <summary>A new search is on screen: the table should start at the top.</summary>
    public event Action? Answered;

    async Task MoreAsync()
    {
        int from = Results.Count, count = Math.Min(NextPage, MaxRows - from);
        if (count <= 0) return;
        var page = await Patiently(() => _backend.Search(_shown, from, count));
        if (Outdated) return;
        Results.Append(page.Items);
        SetTotal(page.Total);
    }

    async Task RefreshAsync()
    {
        int count = IsAtTop ? FirstPage : Math.Clamp(Results.Count, FirstPage, MaxRows);
        var page = await Patiently(() => _backend.Search(_shown, 0, count));
        // Something may have been scrolled in, or a menu opened, while Everything was answering.
        if (!Outdated && !IsPaused && !_more) Show(page);
    }

    void Show(SearchPage page)
    {
        Problem = SearchProblem.None;
        var selected = _selected;
        Results.Update(page.Items);
        SetTotal(page.Total);
        if (selected is null || _selected == selected) return;
        Selected = Results.Contains(selected) ? selected : null; // the table lets go of a row that moves
    }

    void SetTotal(long total)
    {
        _total = total;
        Status = total == 0 ? S.SearchNothing
            : total > MaxRows && Results.Count >= MaxRows ? Loc.Format("SearchFoundMany", total.ToString("N0"), MaxRows.ToString("N0"))
            : Loc.Format("SearchFound", total.ToString("N0"));
    }

    /// <summary>
    /// Runs a call to Everything. If the answer takes too long the user is told, but the call can't be cancelled, so this
    /// keeps waiting: asking again meanwhile would only pile up more work. The view recovers by itself when it's through.
    /// </summary>
    async Task<T> Patiently<T>(Func<T> call)
    {
        var task = Task.Run(call);
        if (await Task.WhenAny(task, Task.Delay(_patience)) != task) Fail(SearchProblem.NotResponding);
        return await task;
    }

    void Fail(SearchProblem problem)
    {
        Results.Update([]);
        Status = "";
        IsSearching = false;
        Problem = problem;
    }

    // ---------- what's shown ----------

    bool _searching;
    public bool IsSearching { get => _searching; private set => Set(ref _searching, value); }

    string _status = "";
    public string Status { get => _status; private set => Set(ref _status, value); }

    SearchProblem _problem;
    public SearchProblem Problem
    {
        get => _problem;
        private set
        {
            if (!Set(ref _problem, value)) return;
            foreach (var p in new[] { nameof(HasProblem), nameof(IsReady), nameof(ProblemTitle), nameof(ProblemHint), nameof(FixText), nameof(CanFix) }) Raise(p);
        }
    }
    public bool HasProblem => Problem != SearchProblem.None;
    public bool IsReady => !HasProblem;
    public string ProblemTitle => Problem switch
    {
        SearchProblem.NotInstalled => S.SearchNotInstalled,
        SearchProblem.NotRunning => S.SearchNotRunning,
        _ => S.SearchNotResponding,
    };
    public string ProblemHint => Problem switch
    {
        SearchProblem.NotInstalled => S.SearchNotInstalledHint,
        SearchProblem.NotRunning => S.SearchNotRunningHint,
        _ => S.SearchNotRespondingHint,
    };
    public bool CanFix => Problem is SearchProblem.NotInstalled or SearchProblem.NotRunning;
    public string FixText => Problem == SearchProblem.NotInstalled ? S.SearchDownload : S.SearchStart;

    async void Fix()
    {
        if (Problem == SearchProblem.NotInstalled) { Shell.Open(EverythingBackend.DownloadPage); return; }
        if (_starting || Problem != SearchProblem.NotRunning || EverythingBackend.ExePath() is not { } exe) return;
        _starting = true;
        try
        {
            // -startup: only the tray icon, no window in front of Roomier.
            Process.Start(new ProcessStartInfo(exe, "-startup") { UseShellExecute = true })?.Dispose();
            for (int i = 0; i < 40 && await Task.Run(_backend.Check) != SearchProblem.None; i++) await Task.Delay(500);
        }
        catch (Exception ex) { _main.ShowToast(ex.Message); }
        finally { _starting = false; }
        SearchNow();
    }

    // ---------- the selected row ----------

    FoundRowVM? _selected;
    public FoundRowVM? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            foreach (var c in new[] { OpenCommand, RevealCommand, CopyCommand, RecycleCommand }) c.RaiseCanExecuteChanged();
        }
    }

    void Copy()
    {
        if (_selected is not { } r) return;
        try { Clipboard.SetText(r.FullPath); _main.ShowToast(S.PathCopied); }
        catch { /* another app is holding the clipboard */ }
    }

    bool CanRecycle(FoundRowVM? r) => !_recycling && r != null && FileOps.CanRecycle(r.FullPath);

    async Task RecycleAsync()
    {
        if (_selected is not { } row || !CanRecycle(row)) return;
        var facts = row.FullPath + "\n" + (row.Item.IsFolder ? S.SearchFolderWarning : row.SizeText) + "\n\n";
        if (!await _main.ConfirmAsync(S.MoveToBinTitle, facts + S.MoveToBinWarning, S.MoveToBin) || !CanRecycle(row)) return;

        _recycling = true;
        RecycleCommand.RaiseCanExecuteChanged();
        try
        {
            if (!await _main.MoveToBinAsync(row.FullPath, row.Name)) return;
            // Everything notices by itself, but a moment later. Take out the row, and what was inside if it was a folder.
            foreach (var r in Results.Where(r => SafeFs.IsInside(r.FullPath, row.FullPath)).ToList()) Results.Remove(r);
        }
        finally
        {
            _recycling = false;
            RecycleCommand.RaiseCanExecuteChanged();
        }
    }
}
