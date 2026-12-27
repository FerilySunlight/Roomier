using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Roomier.Core;
using Roomier.Localization;

namespace Roomier.ViewModels;

public enum AppState { Home, Scanning, Results, Cleaning, Done }

public sealed class MainVM : ObservableObject
{
    bool _busy;
    long _demoFreed;

    public MainVM(bool demo)
    {
        IsDemo = demo;
        IsAdmin = demo || Admin.IsElevated;
        ScanCommand = new RelayCommand(() => _ = ScanAsync());
        HomeScanCommand = new RelayCommand(() => _ = ScanAsync(overview: true));
        CleanCommand = new RelayCommand(() => _ = CleanAsync(), () => SelectedTotal > 0);
        RestartAdminCommand = new RelayCommand(RestartAsAdmin);
        ShareCommand = new RelayCommand(() => ShareRequested?.Invoke(this, EventArgs.Empty));
        SettingsCommand = new RelayCommand(() => SettingsRequested?.Invoke(this, EventArgs.Empty));
        HomeCommand = new RelayCommand(() => { RefreshDrives(); State = AppState.Home; });
        ConfirmYesCommand = new RelayCommand(() => CloseConfirm(true));
        ConfirmNoCommand = new RelayCommand(() => CloseConfirm(false));
        SpaceMap = new SpaceMapVM(this);
        DeepClean = new DeepCleanVM(this);
        FastSearch = new FastSearchVM(this, demo ? new DemoSearch() : new EverythingBackend());
        OpenUpdateCommand = new RelayCommand(() => Shell.Open(UpdateCheck.ReleasesPage));
        InstallUpdateCommand = new RelayCommand(() => _ = InstallUpdateAsync());
        OpenSearchCommand = new RelayCommand(() => OpenWithoutScan(Tab.Search));
        OpenToolsCommand = new RelayCommand(() => OpenWithoutScan(Tab.Tools));
        _lifetimeFreed = demo ? 84_200_000_000 : new LifetimeStats(LifetimeStats.DefaultPath).Freed;
        RefreshDrives();
        Tools = new ToolsVM(this); // needs the drives
        Overview = new OverviewVM(this);
    }

    // ---------- all-time total and new-version notice ----------

    long _lifetimeFreed;
    public bool HasLifetimeFreed => _lifetimeFreed >= 1L << 20;
    public string LifetimeFreedText => Loc.Format("LifetimeFreed", Format.Bytes(_lifetimeFreed));

    internal void AddToLifetime(long bytes)
    {
        if (bytes <= 0) return;
        _lifetimeFreed = IsDemo ? _lifetimeFreed + bytes : new LifetimeStats(LifetimeStats.DefaultPath).Add(bytes);
        Raise(nameof(HasLifetimeFreed));
        Raise(nameof(LifetimeFreedText));
    }

    Release? _newer;
    bool _updating;
    public bool HasUpdate => _newer != null;
    public string UpdateText => Loc.Format("UpdateAvailable", _newer?.Version.ToString(3) ?? "");
    string _updateProgress = "";
    /// <summary>What the update is doing right now. Empty when it isn't running.</summary>
    public string UpdateProgress { get => _updateProgress; private set { if (Set(ref _updateProgress, value)) Raise(nameof(CanUpdate)); } }
    public bool CanUpdate => UpdateProgress.Length == 0;
    public RelayCommand OpenUpdateCommand { get; }
    public RelayCommand InstallUpdateCommand { get; }

    static Version CurrentVersion => typeof(MainVM).Assembly.GetName().Version ?? new(0, 0, 0);

    /// <summary>One check per launch. Skipped in demo mode, when turned off, and for the Store version.</summary>
    public async Task CheckForUpdatesAsync(bool enabled, bool packaged)
    {
        if (IsDemo || !enabled || packaged) return;
        Offer(await UpdateCheck.NewerAsync(CurrentVersion));
    }

    internal void Offer(Release? newer)
    {
        _newer = newer;
        Raise(nameof(HasUpdate));
        Raise(nameof(UpdateText));
    }

    async Task InstallUpdateAsync()
    {
        if (_newer is not { } release || _updating) return;
        // A developer's build, or a release without a checksum: only the page can help.
        if (!release.CanInstall || UpdateInstaller.ReplaceableExe() is not { } exe) { Shell.Open(UpdateCheck.ReleasesPage); return; }
        if (_busy || Tools.Tools.Any(t => t.IsBusy) || SpaceMap.IsScanning) { ShowToast(S.UpdateBusy); return; }
        if (!await ConfirmAsync(Loc.Format("UpdateConfirm", release.Version.ToString(3)), Loc.Format("UpdateConfirmBody", Format.Bytes(release.Size)), S.UpdateNow)) return;
        if (_busy || _updating) return;

        // Nothing may be cleaning up when Roomier restarts.
        _updating = _busy = true;
        UpdateProgress = S.UpdateStarting;
        try
        {
            using var http = UpdateCheck.Client(CurrentVersion);
            var progress = new Progress<double>(p => { if (_updating) UpdateProgress = p < 1 ? Loc.Format("UpdateDownloading", $"{p * 100:0}") : S.UpdateChecking; });
            await Task.Run(() => UpdateInstaller.InstallAsync(release, exe, http, progress));
            UpdateInstaller.UpdateInstalledVersion(exe, release.Version);
            UpdateInstaller.Restart(exe);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex, "update");
            ShowToast(S.UpdateFailed);
        }
        finally
        {
            _updating = _busy = false;
            UpdateProgress = "";
        }
    }

    public bool IsDemo { get; }
    public bool IsAdmin { get; }
    public bool ShowAdminBadge => Admin.IsElevated && !IsDemo;
    public SpaceMapVM SpaceMap { get; }
    public DeepCleanVM DeepClean { get; }
    public FastSearchVM FastSearch { get; }
    public ToolsVM Tools { get; }
    public OverviewVM Overview { get; }
    public RelayCommand OpenSearchCommand { get; }
    public RelayCommand OpenToolsCommand { get; }
    /// <summary>One scan or cleanup at a time, whichever tab it was started from.</summary>
    internal bool IsBusy { get => _busy; set => _busy = value; }
    public event EventHandler? ShareRequested;
    public event EventHandler? SettingsRequested;
    public RelayCommand SettingsCommand { get; }

    public RelayCommand ScanCommand { get; }
    /// <summary>The home screen's scan ends on the Overview. Scans asked for elsewhere are about cleaning up and end there.</summary>
    public RelayCommand HomeScanCommand { get; }
    public RelayCommand CleanCommand { get; }
    public RelayCommand RestartAdminCommand { get; }
    public RelayCommand ShareCommand { get; }
    public RelayCommand HomeCommand { get; }
    public RelayCommand ConfirmYesCommand { get; }
    public RelayCommand ConfirmNoCommand { get; }

    AppState _state = AppState.Home;
    public AppState State { get => _state; private set => Set(ref _state, value); }

    // ---------- drives ----------

    public ObservableCollection<DriveVM> Drives { get; } = [];
    public DriveVM? SystemDrive { get; private set; }
    public IEnumerable<DriveVM> OtherDrives => Drives.Where(d => d != SystemDrive);
    public bool HasOtherDrives => OtherDrives.Any();

    public void RefreshDrives()
    {
        var found = new List<(string Root, string Label, long Total, long Free)>();
        if (IsDemo)
        {
            foreach (var d in DemoData.Drives)
                found.Add((d.Root, d.Label, d.Total, d.Root == DemoData.Drives[0].Root ? d.Free + _demoFreed : d.Free));
        }
        else
        {
            foreach (var di in DriveInfo.GetDrives())
            {
                try
                {
                    if (di.DriveType == DriveType.Fixed && di.IsReady)
                        found.Add((di.Name, di.VolumeLabel, di.TotalSize, di.TotalFreeSpace));
                }
                catch { }
            }
        }

        foreach (var f in found)
        {
            var existing = Drives.FirstOrDefault(d => string.Equals(d.Root, f.Root, StringComparison.OrdinalIgnoreCase));
            if (existing != null) existing.Update(f.Total, f.Free);
            else Drives.Add(new DriveVM(f.Root, f.Label, f.Total, f.Free));
        }

        SystemDrive ??= (IsDemo ? Drives.FirstOrDefault() : null)
                        ?? Drives.FirstOrDefault(d => string.Equals(d.Root, Env.SystemRoot, StringComparison.OrdinalIgnoreCase))
                        ?? Drives.FirstOrDefault();
        Raise(nameof(SystemDrive));
        Raise(nameof(OtherDrives));
        Raise(nameof(HasOtherDrives));
    }

    // ---------- scanning ----------

    public ObservableCollection<ScanStepVM> ScanSteps { get; } = [];

    string _scanStep = "";
    public string ScanStep { get => _scanStep; private set => Set(ref _scanStep, value); }

    long _scanFound;
    public long ScanFound { get => _scanFound; private set => Set(ref _scanFound, value); }

    async Task ScanAsync(bool overview = false)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            ScanSteps.Clear();
            foreach (var s in Scanner.Steps) ScanSteps.Add(new ScanStepVM(s.Title));
            ScanFound = 0;
            IsCleanupTab = true;
            State = AppState.Scanning;

            var ctx = new ScanContext { IsAdmin = IsAdmin };
            var results = new List<CleanupCategory>();
            for (int i = 0; i < Scanner.Steps.Count; i++)
            {
                var step = Scanner.Steps[i];
                var row = ScanSteps[i];
                row.State = StepState.Active;
                ScanStep = Loc.Format("CheckingStep", step.Title);

                var sw = Stopwatch.StartNew();
                var cat = IsDemo ? DemoData.Category(step.Id) : await Task.Run(() => SafeRun(step, ctx));
                // A tiny pause so each row visibly ticks off; real work usually takes longer anyway.
                int min = IsDemo ? 240 : 90;
                if (sw.ElapsedMilliseconds < min) await Task.Delay(min - (int)sw.ElapsedMilliseconds);

                row.Finish(cat);
                if (cat != null)
                {
                    results.Add(cat);
                    if (cat.Safety == Safety.Safe && !cat.Blocked) ScanFound += cat.Size;
                }
            }

            BuildCategories(results);
            await Task.Delay(400);
            if (overview) IsOverviewTab = true;
            State = AppState.Results;
        }
        catch (Exception ex)
        {
            ShowToast(S.ScanProblem + ex.Message);
            State = AppState.Home;
        }
        finally
        {
            _busy = false;
        }
    }

    static CleanupCategory? SafeRun(ScanStep s, ScanContext c)
    {
        try { return s.Run(c); }
        catch { return null; }
    }

    // ---------- results ----------

    public ObservableCollection<CategoryVM> Categories { get; } = [];

    bool _scanned;
    /// <summary>False when search or tools were opened straight from the home screen.</summary>
    public bool HasScanned { get => _scanned; private set => Set(ref _scanned, value); }

    void OpenWithoutScan(Tab tab)
    {
        if (_busy) return;
        Show(tab);
        State = AppState.Results;
    }

    void BuildCategories(List<CleanupCategory> results)
    {
        HasScanned = true;
        Categories.Clear();
        var shown = results.Where(c => c.Blocked || c.Size > 0).ToList();
        var ordered = shown.Where(c => c.Safety == Safety.Safe && !c.Blocked).OrderByDescending(c => c.Size)
            .Concat(shown.Where(c => c.Blocked))
            .Concat(shown.Where(c => c.Safety == Safety.Review && !c.Blocked).OrderByDescending(c => c.Size));
        foreach (var c in ordered) Categories.Add(new CategoryVM(c, this));

        Raise(nameof(SafeTotal));
        Raise(nameof(ReviewTotal));
        Raise(nameof(ReviewSummary));
        Raise(nameof(ShowAdminBanner));
        Raise(nameof(NothingFound));
        Recalc();
    }

    public long SafeTotal => Categories.Where(c => c.IsSafe && c.CanSelect).Sum(c => c.Size);
    public long ReviewTotal => Categories.Where(c => !c.IsSafe && !c.IsBlocked).Sum(c => c.Size);
    public bool NothingFound => Categories.Count == 0;
    public string ReviewSummary => ReviewTotal > 0
        ? Loc.Format("PlusMore", Format.Bytes(ReviewTotal))
        : S.EverythingFound;
    public bool ShowAdminBanner => !IsAdmin && Categories.Any(c => c.IsBlocked);

    public long SelectedTotal => Categories.Sum(c => c.SelectedSize);
    public string CleanButtonText => SelectedTotal > 0 ? Loc.Format("CleanUpAmount", Format.Bytes(SelectedTotal)) : S.PickSomething;

    internal void Recalc()
    {
        Raise(nameof(SelectedTotal));
        Raise(nameof(CleanButtonText));
        CleanCommand.RaiseCanExecuteChanged();
    }

    enum Tab { Overview, Cleanup, Space, Deep, Search, Tools }
    Tab _tab = Tab.Cleanup;
    public bool IsOverviewTab { get => _tab == Tab.Overview; set { if (value) Show(Tab.Overview); } }
    public bool IsCleanupTab { get => _tab == Tab.Cleanup; set { if (value) Show(Tab.Cleanup); } }
    public bool IsSpaceTab { get => _tab == Tab.Space; set { if (value) Show(Tab.Space); } }
    public bool IsDeepTab { get => _tab == Tab.Deep; set { if (value) Show(Tab.Deep); } }
    public bool IsSearchTab { get => _tab == Tab.Search; set { if (value) Show(Tab.Search); } }
    public bool IsToolsTab { get => _tab == Tab.Tools; set { if (value) Show(Tab.Tools); } }
    public string TabTitle => _tab == Tab.Search ? S.TabFastSearch : _tab == Tab.Tools ? S.TabTools : _tab == Tab.Deep ? S.TabDeepClean : _tab == Tab.Overview ? S.TabOverview : S.TabSpaceMap;

    /// <summary>Goes to a tool on the Tools tab.</summary>
    internal T? OpenTool<T>() where T : ToolVM
    {
        if (Tools.Tools.OfType<T>().FirstOrDefault() is not { } tool) return null;
        Tools.Selected = tool;
        Show(Tab.Tools);
        return tool;
    }

    void Show(Tab tab)
    {
        if (_tab == tab) return;
        _tab = tab;
        Raise(nameof(IsOverviewTab));
        Raise(nameof(IsCleanupTab));
        Raise(nameof(IsSpaceTab));
        Raise(nameof(IsDeepTab));
        Raise(nameof(IsSearchTab));
        Raise(nameof(IsToolsTab));
        Raise(nameof(TabTitle));
        if (tab == Tab.Overview) Overview.Opened();
        if (tab == Tab.Space) SpaceMap.EnsureScanned();
        if (tab == Tab.Deep) DeepClean.EnsureMeasured();
        // Opened from the home screen without a scan: there are no results to show yet.
        if (tab == Tab.Cleanup && !HasScanned) ScanCommand.Execute(null);
    }

    // ---------- cleaning ----------

    double _cleanProgress;
    public double CleanProgress { get => _cleanProgress; private set => Set(ref _cleanProgress, value); }

    string _cleanStep = "";
    public string CleanStep { get => _cleanStep; private set => Set(ref _cleanStep, value); }

    long _freed;
    public long Freed { get => _freed; private set => Set(ref _freed, value); }

    long _skipped;
    public long Skipped { get => _skipped; private set => Set(ref _skipped, value); }
    public bool HasSkipped => Skipped > 100L * 1024 * 1024;
    public string SkippedText => Loc.Format("InUseSkippedMessage", Format.Bytes(Skipped));

    long _recycled;
    public long Recycled { get => _recycled; private set => Set(ref _recycled, value); }
    public bool HasRecycled => Recycled > 0;
    public string RecycledText => Loc.Format("RecycledMessage", Format.Bytes(Recycled));

    double _before, _after;
    public double BeforeFraction { get => _before; private set => Set(ref _before, value); }
    public double AfterFraction { get => _after; private set => Set(ref _after, value); }

    string _beforeText = "", _afterText = "", _doneSubtitle = "";
    public string BeforeText { get => _beforeText; private set => Set(ref _beforeText, value); }
    public string AfterText { get => _afterText; private set => Set(ref _afterText, value); }
    public string DoneSubtitle { get => _doneSubtitle; private set => Set(ref _doneSubtitle, value); }

    Brush? _beforeBrush;
    public Brush? BeforeBrush { get => _beforeBrush; private set => Set(ref _beforeBrush, value); }

    async Task CleanAsync()
    {
        if (_busy) return;
        var jobs = Categories.Where(c => c.CanSelect)
            .Select(c => new CleanJob(c.Model, c.SelectedItems()))
            .Where(j => j.Items.Count > 0)
            .ToList();
        if (jobs.Count == 0) return;

        // Read fresh so the choice also applies after "Restart as admin".
        var recycle = !IsDemo && new PreferencesStore(PreferencesStore.DefaultPath).Load().RecycleDownloads;
        var reviewJobs = jobs.Where(j => j.Category.Safety == Safety.Review).ToList();
        var review = reviewJobs.SelectMany(j => j.Items).ToList();
        if (review.Count > 0)
        {
            var key = Cleaner.ReviewIsDownloadsOnly(reviewJobs) ? "PickedFromDownloads" : "PickedToDelete";
            var picked = Loc.Format(key, review.Count, Loc.Files(review.Count), Format.Bytes(review.Sum(i => i.Size)));
            var ok = recycle
                ? await ConfirmAsync(S.MoveToBinTitle, picked + S.MoveToBinWarning, S.MoveToBin)
                : await ConfirmAsync(S.DeleteTheseForGood, picked + S.DeleteWarning, S.DeletePermanently);
            if (!ok) return;
        }

        _busy = true;
        try
        {
            var drive = SystemDrive;
            BeforeFraction = drive?.UsedFraction ?? 0;
            BeforeBrush = drive?.BarBrush;
            BeforeText = drive is null ? "" : Loc.Format("FreeBytes", Format.Bytes(drive.Free));
            CleanProgress = 0;
            CleanStep = S.GettingStarted;
            State = AppState.Cleaning;

            CleanResult r;
            if (IsDemo)
            {
                r = await DemoClean(jobs);
                _demoFreed += r.Freed;
            }
            else
            {
                var progress = new Progress<(double Fraction, string Step)>(p =>
                {
                    CleanProgress = p.Fraction;
                    CleanStep = p.Step;
                });
                r = await Task.Run(() => Cleaner.Run(jobs, progress, recycle));
                await Task.Delay(500);
            }

            Freed = r.Freed;
            AddToLifetime(r.Freed);
            Skipped = r.Skipped;
            Recycled = r.Recycled;
            RefreshDrives();
            AfterFraction = drive?.UsedFraction ?? 0;
            AfterText = drive is null ? "" : Loc.Format("FreeBytes", Format.Bytes(drive.Free));
            DoneSubtitle = drive is null ? "" : Loc.Format("DriveNowFree", drive.Letter, Format.Bytes(drive.Free));
            Raise(nameof(HasSkipped));
            Raise(nameof(SkippedText));
            Raise(nameof(HasRecycled));
            Raise(nameof(RecycledText));
            State = AppState.Done;
        }
        catch (Exception ex)
        {
            ShowToast(S.CleaningStopped + ex.Message);
            State = AppState.Results;
        }
        finally
        {
            _busy = false;
        }
    }

    async Task<CleanResult> DemoClean(List<CleanJob> jobs)
    {
        long total = jobs.Sum(j => j.Items.Sum(i => i.Size));
        long done = 0;
        foreach (var j in jobs)
        {
            CleanStep = Loc.Format("CleaningCategory", j.Category.Title.ToLowerInvariant());
            done += j.Items.Sum(i => i.Size);
            CleanProgress = (double)done / total;
            await Task.Delay(320);
        }
        await Task.Delay(300);
        return new CleanResult(total, 0, 48_211);
    }

    /// <summary>Asks first, then has Windows turn hibernation off (which removes hiberfil.sys).</summary>
    internal async Task TurnOffHibernationAsync(CategoryVM category)
    {
        if (_busy) return;
        var size = category.Size;
        var ok = await ConfirmAsync(S.HibernationConfirmTitle, Loc.Format("HibernationConfirmBody", Format.Bytes(size)), S.TurnOffHibernation);
        if (!ok) return;

        _busy = true;
        try
        {
            bool done = IsDemo || await Hibernation.SetAsync(false);
            if (!IsDemo) done = done && !Hibernation.IsOn;
            if (!done) { ShowToast(S.HibernationUnchanged); return; }

            Categories.Remove(category);
            RefreshDrives();
            Raise(nameof(ReviewTotal));
            Raise(nameof(ReviewSummary));
            Raise(nameof(NothingFound));
            Recalc();
            AddToLifetime(size);
            ShowToast(Loc.Format("HibernationOff", Format.Bytes(size)));
        }
        finally { _busy = false; }
    }

    void RestartAsAdmin()
    {
        if (IsDemo) { ShowToast(S.AdminButtonHint); return; }
        if (Admin.RestartElevated("--scan")) Application.Current.Shutdown();
        else ShowToast(S.NoAdminWorries);
    }

    // ---------- confirm dialog ----------

    TaskCompletionSource<bool>? _confirm;

    bool _confirmVisible;
    public bool ConfirmVisible { get => _confirmVisible; private set => Set(ref _confirmVisible, value); }

    string _confirmTitle = "", _confirmBody = "", _confirmYes = "";
    public string ConfirmTitle { get => _confirmTitle; private set => Set(ref _confirmTitle, value); }
    public string ConfirmBody { get => _confirmBody; private set => Set(ref _confirmBody, value); }
    public string ConfirmYesText { get => _confirmYes; private set => Set(ref _confirmYes, value); }

    internal Task<bool> ConfirmAsync(string title, string body, string yes)
    {
        ConfirmTitle = title;
        ConfirmBody = body;
        ConfirmYesText = yes;
        // A question still waiting for an answer counts as "no", so its caller isn't left waiting forever.
        _confirm?.TrySetResult(false);
        _confirm = new TaskCompletionSource<bool>();
        ConfirmVisible = true;
        return _confirm.Task;
    }

    /// <summary>
    /// Sends one file or folder to the Recycle Bin and says how it went. True when it's gone from where it was.
    /// FileOps.Recycle runs FileOps.Guard on the path and on its real location before touching anything.
    /// </summary>
    internal async Task<bool> MoveToBinAsync(string path, string name)
    {
        try
        {
            bool gone = IsDemo || await Task.Run(() =>
            {
                FileOps.Recycle(path, null);
                return !FileOps.Exists(path);
            });
            ShowToast(Loc.Format(gone ? "MovedToBin" : "CantRecycle", name));
            if (gone) RefreshDrives();
            return gone;
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message);
            return false;
        }
    }

    void CloseConfirm(bool result)
    {
        ConfirmVisible = false;
        _confirm?.TrySetResult(result);
        _confirm = null;
    }

    // ---------- toast ----------

    string _toast = "";
    public string ToastText { get => _toast; private set => Set(ref _toast, value); }

    bool _toastVisible;
    public bool ToastVisible { get => _toastVisible; private set => Set(ref _toastVisible, value); }

    int _toastId;
    public async void ShowToast(string text)
    {
        ToastText = text;
        var id = ++_toastId;
        ToastVisible = true;
        await Task.Delay(3400);
        if (id == _toastId) ToastVisible = false;
    }

    // ---------- used by the screenshot runner ----------

    internal void ExpandOnly(string id)
    {
        foreach (var c in Categories) c.IsExpanded = c.Model.Id == id;
    }
}
