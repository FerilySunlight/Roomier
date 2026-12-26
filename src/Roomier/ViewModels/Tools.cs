using System.Diagnostics;
using Roomier.Core;
using Roomier.Localization;

namespace Roomier.ViewModels;

public sealed class DuplicatesTool : ToolVM
{
    bool _copiesOnly;

    public DuplicatesTool(MainVM main) : base(main, "Duplicates", "\uE8C8")
    {
        PathText = main.IsDemo ? @"C:\Users\you" : Env.UserProfile;
        Offer(Choices, [S.DupByContent, S.DupByName], 0, i => { _copiesOnly = i == 1; if (!IsBusy) _ = RunAsync(); });
    }

    public override bool HasPath => true;
    public override bool HasTickAll => true;

    /// <summary>Opened from the Overview: the same search its card shows.</summary>
    public void ShowCopies()
    {
        if (!IsBusy && !_copiesOnly) Choices[1].PickCommand.Execute(null);
        else if (!IsBusy && Rows.Count == 0) _ = RunAsync();
    }
    public override string ApplyLabel => S.MoveToBin;

    protected override async Task LoadAsync(CancellationToken ct)
    {
        var progress = Reporter<(int Files, long Read)>(p => $"{p.Files:N0} {Loc.Files(p.Files)} · {Loc.Format("DupCompared", Format.Bytes(p.Read))}");
        bool copies = _copiesOnly;
        string root = PathText;
        if (!Directory.Exists(root)) { Show([], S.ToolNoFolder); return; }
        ShowGroups(await Task.Run(() => DuplicateFinder.Find([root], copies, copies ? 1 : 1024 * 1024, progress, ct), ct));
    }

    void ShowGroups(List<DuplicateGroup> groups)
    {
        var rows = new List<ToolRowVM>();
        foreach (var g in groups.Take(3000))
        {
            var keep = g.Files[0];
            rows.Add(ToolRowVM.Header(Path.GetFileName(keep.Path), Loc.Format("DupExtra", Format.Bytes(g.Extra))));
            // Only what's surely a leftover starts ticked: a numbered copy lying next to its original.
            foreach (var f in g.Files)
                rows.Add(Item(f.Path, f.Size, data: (g, f), ticked: f != keep && Path.GetDirectoryName(f.Path) == Path.GetDirectoryName(keep.Path)
                    && DuplicateFinder.SplitName(Path.GetFileNameWithoutExtension(f.Path)).IsCopy));
        }
        foreach (var r in rows) r.Allow = LeavesOne;
        Show(rows);
    }

    static (DuplicateGroup Group, DuplicateFile File) Of(ToolRowVM r) => ((DuplicateGroup, DuplicateFile))r.Data!;
    IEnumerable<ToolRowVM> Same(ToolRowVM r) => Rows.Where(x => x.IsItem && ReferenceEquals(Of(x).Group, Of(r).Group));

    /// <summary>One file of every group always stays.</summary>
    bool LeavesOne(ToolRowVM r)
    {
        if (Same(r).Any(x => x != r && !x.IsSelected)) return true;
        Main.ShowToast(S.DupKeepOne);
        return false;
    }

    protected override void TickAll()
    {
        foreach (var g in Rows.Where(r => r.IsItem).GroupBy(r => Of(r).Group).ToList())
        {
            var keep = g.FirstOrDefault(r => !r.CanSelect) ?? g.First();
            keep.IsSelected = false;
            foreach (var r in g) if (r != keep && r.CanSelect) r.IsSelected = true;
        }
    }

    /// <summary>Only while an identical file that isn't ticked is still there, unchanged since the comparison.</summary>
    protected override bool Remove(ToolRowVM row) =>
        Rows.Where(x => x.IsItem && !x.IsSelected && ReferenceEquals(Of(x).Group, Of(row).Group)).Any(k => DuplicateFinder.StillSame(Of(k).File, Of(row).File)) && ToBin(row.Path!);

    // A file left alone in its group has no duplicates anymore.
    protected override IEnumerable<ToolRowVM> WithoutEmptyHeaders(List<ToolRowVM> rows)
    {
        for (int i = 0; i < rows.Count;)
        {
            int end = i + 1;
            while (end < rows.Count && !rows[end].IsHeader) end++;
            if (end - i > 2) for (int k = i; k < end; k++) yield return rows[k];
            i = end;
        }
    }

    protected override IEnumerable<ToolRowVM> Demo()
    {
        const long mb = 1 << 20;
        static DuplicateFile F(string p, long s) => new(p, s, default, default);
        ShowGroups(
        [
            new([F(@"C:\Users\you\Videos\vacation-2025.mov", 932 * mb), F(@"C:\Users\you\Desktop\vacation-2025.mov", 932 * mb)]),
            new([F(@"C:\Users\you\Downloads\setup.exe", 152 * mb), F(@"C:\Users\you\Downloads\setup (1).exe", 152 * mb), F(@"C:\Users\you\Downloads\setup (2).exe", 152 * mb)]),
            new([F(@"C:\Users\you\Pictures\scan.png", 24 * mb), F(@"C:\Users\you\Pictures\scan - Copy.png", 24 * mb)]),
        ]);
        return Rows.ToList();
    }
}

public sealed class DownloadsTool : ToolVM
{
    bool _byAge;
    List<DownloadEntry> _entries = [];

    public DownloadsTool(MainVM main) : base(main, "Downloads", G.Download)
    {
        PathText = main.IsDemo ? @"C:\Users\you\Downloads" : Env.Downloads;
        Offer(Choices, [S.DownByType, S.DownByAge], 0, i => { _byAge = i == 1; if (!IsBusy && _entries.Count > 0) ShowEntries(); });
    }

    protected override bool RunsWhenOpened => true;
    public override bool HasPath => true;
    public override string ApplyLabel => S.MoveToBin;

    protected override async Task LoadAsync(CancellationToken ct)
    {
        var root = PathText;
        if (!Directory.Exists(root)) { Show([], S.ToolNoFolder); return; }
        _entries = await Task.Run(() => DownloadsList.Read(root, ct), ct);
        ShowEntries();
    }

    static readonly (int Days, string Key)[] Ages = [(7, "DownWeek"), (30, "DownMonth"), (180, "DownHalfYear"), (int.MaxValue, "DownOlder")];

    void ShowEntries()
    {
        int Age(DownloadEntry e) => Array.FindIndex(Ages, a => (DateTime.Now - e.Changed).TotalDays <= a.Days);
        var groups = _byAge
            ? _entries.GroupBy(Age).OrderByDescending(g => g.Key).Select(g => (Name: Loc.Get(Ages[g.Key].Key), Items: g.ToList()))
            : _entries.GroupBy(e => e.Kind).Select(g => (Name: SpaceRowVM.KindName(g.Key), Items: g.ToList())).OrderByDescending(g => g.Items.Sum(i => i.Size));
        Show(groups.SelectMany(g => g.Items.Select(e => Item(e.Path, e.Size, folder: e.IsFolder, data: e,
                detail: Format.Ago(e.Changed) + (Path.GetFileName(Path.GetDirectoryName(e.Path)) == "Telegram Desktop" ? " · Telegram" : "")))
            .Prepend(ToolRowVM.Header(g.Name, Format.Bytes(g.Items.Sum(i => i.Size))))));
    }

    protected override IEnumerable<ToolRowVM> WithoutEmptyHeaders(List<ToolRowVM> rows)
    {
        _entries = rows.Select(r => r.Data).OfType<DownloadEntry>().ToList();
        ShowEntries();
        return Rows.ToList();
    }

    protected override IEnumerable<ToolRowVM> Demo()
    {
        _entries = DemoData.Downloads();
        ShowEntries();
        return Rows.ToList();
    }
}

public sealed class DevCachesTool : ToolVM
{
    public DevCachesTool(MainVM main) : base(main, "Dev", "\uE943") =>
        PathText = main.IsDemo ? @"C:\Projects" : main.Drives.Select(d => Path.Combine(d.Root, "Projects")).Append(Path.Combine(Env.UserProfile, "source", "repos")).FirstOrDefault(Directory.Exists) ?? "";

    public override bool HasPath => true;
    public override string ApplyLabel => S.DeletePermanently;
    protected override string ConfirmTitle => S.DeepConfirmTitle;
    protected override string ConfirmBody => S.DeepConfirmBody;

    protected override async Task LoadAsync(CancellationToken ct)
    {
        var shared = await Task.Run(() => DevCaches.FindShared(ct), ct);
        ShowItems(shared, []);
        var root = PathText;
        if (!Directory.Exists(root)) return;
        var progress = Reporter<string>(p => p);
        var projects = await Task.Run(() => DevCaches.FindProjects(root, progress, ct), ct);
        ShowItems(shared, projects);
    }

    void ShowItems(List<DevItem> shared, List<DevItem> projects)
    {
        IEnumerable<ToolRowVM> Part(string title, IEnumerable<DevItem> items)
        {
            var list = items.ToList();
            if (list.Count == 0) return [];
            return list.Select(i => Item(i.Path, i.Size, folder: true, data: i,
                    name: i.Project is null ? i.Name : $"{Path.GetFileName(i.Project)} · {i.Name}",
                    detail: i.Touched is { } t ? $"{Loc.Format("DevTouched", Format.Ago(t))} · {i.Path}" : i.Path))
                .Prepend(ToolRowVM.Header(title, Format.Bytes(list.Sum(i => i.Size))));
        }
        Show(Part(S.DevShared, shared.Where(i => !i.IsModels)).Concat(Part(S.DevProjects, projects)).Concat(Part(S.DevModels, shared.Where(i => i.IsModels))));
    }

    // Like every cache in Roomier: the contents go for good, files in use are skipped.
    protected override bool Remove(ToolRowVM row)
    {
        var item = (DevItem)row.Data!;
        if (!FileOps.CanRecycle(item.Path)) return false;
        // The project may have been moved or changed since the search.
        if (item.Project is { } project && (!DevCaches.BuildFolders(project).Contains(item.Path) || DevCaches.IsOpen(project, item.Path))) return false;
        FileOps.Delete(item.Path, null);
        if (item.Project != null) FileOps.RemoveIfEmpty(item.Path);
        return FileOps.Measure(item.Path, null).Bytes < item.Size / 100;
    }

    protected override IEnumerable<ToolRowVM> Demo()
    {
        const long gb = 1 << 30;
        ShowItems([new("Unity", @"C:\Users\you\AppData\Local\Unity\cache", 6 * gb), new("uv", @"C:\Users\you\AppData\Local\uv\cache", 3 * gb), new("Ollama", @"C:\Users\you\.ollama\models", 14 * gb, IsModels: true)],
            [new("node_modules", @"C:\Projects\website\node_modules", gb, @"C:\Projects\website", DateTime.Now.AddDays(-140)), new("Library", @"C:\Projects\MyGame\Library", 4 * gb, @"C:\Projects\MyGame", DateTime.Now.AddDays(-20))]);
        return Rows.ToList();
    }
}

public sealed class ProgramsTool(MainVM main) : ToolVM(main, "Programs", G.Apps)
{
    protected override string StartText => S.ToolRefresh;
    protected override bool RunsWhenOpened => true;
    public override string ApplyLabel => _leftovers.Count > 0 ? S.MoveToBin : "";
    protected override string ConfirmTitle => S.ProgLeftoversConfirm;

    List<InstalledApp> _apps = [];
    readonly List<(string App, string Path, long Size)> _leftovers = [];

    protected override async Task LoadAsync(CancellationToken ct)
    {
        _apps = await Task.Run(InstalledApps.Read, ct);
        ShowApps();
    }

    void ShowApps()
    {
        Raise(nameof(ApplyLabel));
        Raise(nameof(HasApply));
        var left = _leftovers.GroupBy(l => l.App).SelectMany(g => g.Select(l => Item(l.Path, l.Size, folder: true)).Prepend(ToolRowVM.Header(Loc.Format("ProgLeftovers", g.Key))));
        Show(left.Append(ToolRowVM.Header(S.ProgInstalled, _apps.Count.ToString("N0"))).Concat(_apps.Select(Row)));
    }

    ToolRowVM Row(InstalledApp a) => new()
    {
        Name = a.Name, Glyph = G.Apps, Path = a.Folder, Data = a, Size = a.Size, Value = a.Size > 0 ? Format.Bytes(a.Size) : "",
        Detail = string.Join(" · ", new[] { a.Publisher, a.Installed is { } d ? Format.Ago(d) : "" }.Where(s => s.Length > 0)),
        ActionText = S.ProgUninstall, Action = new RelayCommand(() => _ = UninstallAsync(a)),
    };

    async Task UninstallAsync(InstalledApp a)
    {
        if (!await Main.ConfirmAsync(Loc.Format("ProgConfirm", a.Name), S.ProgConfirmBody, S.ProgUninstall)) return;
        if (Main.IsDemo) { _apps.Remove(a); ShowApps(); return; }
        try
        {
            var (file, arguments) = InstalledApps.Split(a.UninstallCommand);
            Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) { Main.ShowToast(ex.Message); return; }

        // Uninstallers often hand over to a second process, so the only sure sign is the entry disappearing.
        for (int i = 0; i < 600; i++)
        {
            await Task.Delay(1500);
            if (await Task.Run(() => InstalledApps.IsInstalled(a))) continue;
            await Task.Delay(1500);
            var found = await Task.Run(() =>
            {
                var remaining = InstalledApps.Read();
                return InstalledApps.Leftovers(a, remaining, LeftoverFinder.InstalledNames(), LeftoverFinder.DefaultRoots().Append(Env.ProgramData))
                    .Select(p => (a.Name, p, FileOps.Measure(p, null).Bytes)).ToList();
            });
            _apps.Remove(a);
            _leftovers.AddRange(found);
            Main.RefreshDrives();
            if (!IsBusy) ShowApps();
            Main.ShowToast(found.Count > 0 ? Loc.Format("ProgLeftovers", a.Name) : Loc.Format("ProgGone", a.Name));
            return;
        }
    }

    protected override IEnumerable<ToolRowVM> WithoutEmptyHeaders(List<ToolRowVM> rows)
    {
        _leftovers.RemoveAll(l => !rows.Any(r => r.HasCheck && r.Path == l.Path));
        ShowApps();
        return Rows.ToList();
    }

    protected override IEnumerable<ToolRowVM> Demo()
    {
        _apps = DemoData.Apps();
        ShowApps();
        return Rows.ToList();
    }
}

public sealed class GrowthTool : ToolVM
{
    readonly SpaceHistory _history = new(SpaceHistory.DefaultFolder);
    DriveVM? _drive;
    SpaceSnapshot? _now;

    public GrowthTool(MainVM main) : base(main, "Growth", "\uE9D2")
    {
        _drive = main.SystemDrive;
        var drives = main.Drives.ToList();
        Offer(Choices, drives.Select(d => d.Title), drives.IndexOf(_drive!), i =>
        {
            _drive = drives[i];
            _now = null;
            MoreChoices.Clear();
            Rows.Load([]);
            Status = "";
            if (!IsBusy) _ = RunAsync();
        });
    }

    protected override string StartText => S.Scan;

    protected override async Task LoadAsync(CancellationToken ct)
    {
        if (_drive is not { } drive) return;
        var scanner = new SpaceScanner();
        var scan = Task.Run(() => scanner.Scan(drive.Root, ct), ct);
        while (await Task.WhenAny(scan, Task.Delay(150, CancellationToken.None)) != scan) Status = $"{scanner.Files:N0} {Loc.Files(scanner.Files)} · {Format.Bytes(scanner.Bytes)}";
        var root = await scan;
        var earlier = await Task.Run(() => _history.List(drive.Root, Admin.IsElevated), ct);
        var now = SpaceHistory.Take(root, drive.Root, DateTime.Now, Admin.IsElevated);
        await Task.Run(() => _history.Save(now), ct);
        if (drive != _drive) return;
        _now = now;
        if (earlier.Count == 0) { Show([], S.GrowFirst); return; }
        // By default since the last day before today; on the first day, since the first scan.
        int start = earlier.FindIndex(s => s.When.Date < DateTime.Today) is >= 0 and var i ? i : earlier.Count - 1;
        Offer(MoreChoices, earlier.Take(12).Select(s => Loc.Format("GrowSince", s.When.ToString("g"))), start, k => _ = CompareAsync(earlier[k]));
        await CompareAsync(earlier[start]);
    }

    async Task CompareAsync(SnapshotInfo info)
    {
        var now = _now;
        if (now is null) return;
        var changes = await Task.Run(() => SpaceHistory.Load(info) is { } before ? SpaceHistory.Compare(before, now) : []);
        if (now == _now) ShowChanges(changes);
    }

    void ShowChanges(List<Growth> changes)
    {
        IEnumerable<ToolRowVM> Part(string title, IEnumerable<Growth> part) => part.Take(200).Select(g => new ToolRowVM
        {
            Name = Path.GetFileName(g.Path), Path = g.Path, Glyph = G.Folder, Size = g.Change,
            Value = (g.Change > 0 ? "+" : "−") + Format.Bytes(Math.Abs(g.Change)), Detail = $"{Format.Bytes(g.Before)} → {Format.Bytes(g.Now)} · {g.Path}",
        }).ToList() is { Count: > 0 } rows ? rows.Prepend(ToolRowVM.Header(title)) : [];
        Show(Part(S.GrowGrew, changes.Where(c => c.Change > 0)).Concat(Part(S.GrowShrank, changes.Where(c => c.Change < 0))), S.GrowSame);
    }

    protected override IEnumerable<ToolRowVM> Demo()
    {
        const long mb = 1 << 20;
        Offer(MoreChoices, [Loc.Format("GrowSince", DateTime.Now.AddDays(-7).ToString("g"))], 0, _ => { });
        ShowChanges([new(@"C:\Users\you\AppData\Local\Docker", 2400 * mb, 6960 * mb), new(@"C:\Users\you\Downloads", 19000 * mb, 23200 * mb), new(@"C:\Windows\SoftwareDistribution", 9000 * mb, 6500 * mb)]);
        return Rows.ToList();
    }
}

public sealed class ActivityTool(MainVM main) : ToolVM(main, "Activity", "\uE9D9")
{
    const int MaxRows = 500;
    protected override string StartText => S.ActStart;

    protected override async Task LoadAsync(CancellationToken ct)
    {
        Show([], S.ActWaiting);
        var known = new Dictionary<(string, string), ToolRowVM>();
        var totals = new Dictionary<ToolRowVM, long>();
        bool allowed = await FileActivity.WatchAsync(writes => System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            foreach (var w in writes)
            {
                if (!known.TryGetValue((w.Process, w.Path), out var row))
                {
                    row = known[(w.Process, w.Path)] = new ToolRowVM { Name = Path.GetFileName(w.Path), Path = w.Path };
                    Rows.Insert(0, row); // the newest file on top; files already listed keep their place
                    if (Rows.Count > MaxRows)
                    {
                        var last = Rows[^1];
                        Rows.RemoveAt(Rows.Count - 1);
                        totals.Remove(last);
                        foreach (var k in known.Where(k => k.Value == last).Select(k => k.Key).ToList()) known.Remove(k);
                    }
                }
                totals[row] = totals.GetValueOrDefault(row) + w.Bytes;
                row.Value = Format.Bytes(totals[row]);
                row.Detail = $"{w.Process} · {DateTime.Now:T} · {Path.GetDirectoryName(w.Path)}";
            }
            Status = Loc.Format("ActListening", Rows.Count);
        }), ct);
        if (!allowed) Status = S.NoAdminWorries;
    }

    protected override IEnumerable<ToolRowVM> Demo() =>
    [
        new() { Name = "screenshot_0412.png", Path = @"C:\Users\you\Documents\MyGame\Saved\screenshot_0412.png", Value = "3,1 MB", Detail = @"MyGame · C:\Users\you\Documents\MyGame\Saved" },
        new() { Name = "render-final.mp4", Path = @"C:\Users\you\Videos\render-final.mp4", Value = "812 MB", Detail = @"ffmpeg · C:\Users\you\Videos" },
    ];
}

public sealed class StartupTool(MainVM main) : ToolVM(main, "Startup", G.Power)
{
    readonly StartupApps _startup = new();
    protected override string StartText => S.ToolRefresh;
    protected override bool RunsWhenOpened => true;

    protected override async Task LoadAsync(CancellationToken ct) => ShowApps(await Task.Run(_startup.Read, ct));

    void ShowApps(List<StartupApp> apps)
    {
        IEnumerable<ToolRowVM> Part(string title, IEnumerable<StartupApp> part) => part.Select(Row).ToList() is { Count: > 0 } rows ? rows.Prepend(ToolRowVM.Header(title)) : [];
        Show(Part(S.StartMine, apps.Where(a => !a.ForEveryone)).Concat(Part(S.StartEveryone, apps.Where(a => a.ForEveryone))));
    }

    ToolRowVM Row(StartupApp a)
    {
        var exe = InstalledApps.Split(a.Command).File;
        return new ToolRowVM
        {
            Name = a.Name, Detail = a.Command, Glyph = G.Apps, Path = Path.IsPathFullyQualified(exe) ? exe : null, Value = a.Enabled || !a.ForEveryone ? "" : S.StartOff,
            StartsOn = a.Enabled, Switch = a.ForEveryone ? null : on => Turn(a, on),
            ActionText = S.StartSettings, Action = a.ForEveryone ? new RelayCommand(() => Shell.Open("ms-settings:startupapps")) : null,
        };
    }

    bool Turn(StartupApp a, bool on)
    {
        if (Main.IsDemo) return true;
        try { _startup.SetEnabled(a, on); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Main.ShowToast(ex.Message); return false; }
    }

    protected override IEnumerable<ToolRowVM> Demo()
    {
        ShowApps([new("Discord", @"C:\Users\you\AppData\Local\Discord\Update.exe", true, false, @"Run\Discord"), new("Spotify", @"C:\Users\you\AppData\Roaming\Spotify\Spotify.exe", false, false, @"Run\Spotify"), new("SecurityHealth", @"C:\Windows\System32\SecurityHealthSystray.exe", true, true, @"Run\SecurityHealth")]);
        return Rows.ToList();
    }
}

public sealed class LocksTool(MainVM main) : ToolVM(main, "Locks", "\uE72E")
{
    public override bool HasPath => true;
    public override bool CanPickFile => true;

    protected override async Task LoadAsync(CancellationToken ct)
    {
        var path = PathText.Trim('"', ' ');
        if (!FileOps.Exists(path)) { Show([], S.LockPick); return; }
        var users = await Task.Run(() => FileLocks.WhoUses(path), ct);
        Show(users.Select(u => Row(u.ProcessId, u.Name)), S.LockFree);
    }

    ToolRowVM Row(int id, string name)
    {
        string? exe = null;
        if (!Main.IsDemo) try { using var p = Process.GetProcessById(id); exe = p.MainModule?.FileName; } catch { /* gone, or needs admin */ }
        return new ToolRowVM { Name = name, Path = exe, Detail = exe ?? "", Value = "PID " + id, Glyph = G.Apps, ActionText = S.LockClose, Action = new RelayCommand(() => _ = CloseAsync(id, name)) };
    }

    /// <summary>Asks the app to close, like its own X button, so it can still offer to save. Never ends it by force.</summary>
    async Task CloseAsync(int id, string name)
    {
        if (Main.IsDemo) return;
        try
        {
            using var p = Process.GetProcessById(id);
            if (!p.CloseMainWindow()) { Main.ShowToast(Loc.Format("LockNoWindow", name)); return; }
            await p.WaitForExitAsync(new CancellationTokenSource(5000).Token);
        }
        catch (OperationCanceledException) { Main.ShowToast(Loc.Format("LockStillOpen", name)); return; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        if (!IsBusy) await RunAsync();
    }

    protected override IEnumerable<ToolRowVM> Demo() => [Row(4312, "VLC media player")];
}
