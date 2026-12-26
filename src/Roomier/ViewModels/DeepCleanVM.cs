using Roomier.Core;
using Roomier.Localization;

namespace Roomier.ViewModels;

public sealed class DeepItemVM(DeepTarget target, DeepCleanVM owner) : ObservableObject
{
    public DeepTarget Target { get; } = target;
    public string Title => Target.Title;
    public string Description => Target.Description;
    public bool ShowAdmin => Target.NeedsAdmin;

    DeepSize? _size;
    /// <summary>Null while it is being measured.</summary>
    public DeepSize? Size
    {
        get => _size;
        set
        {
            _size = value;
            if (!CanSelect) _selected = false;
            RaiseAll();
        }
    }

    bool IsEmpty => _size is { Bytes: 0, Entries: 0 };
    /// <summary>Without admin rights "empty" may only mean "can't look inside", so those stay available.</summary>
    bool Unknown => IsEmpty && Target.NeedsAdmin && !owner.IsAdmin;
    public bool CanSelect => _size != null && (!IsEmpty || Unknown);

    public string SizeText => _size switch
    {
        null => "…",
        _ when Unknown => S.DeepSizeUnknown,
        _ when IsEmpty => S.DeepAlreadyClean,
        { Bytes: > 0 } s => Format.Bytes(s.Bytes),
        { } s => $"{s.Entries:N0} {Loc.Items(s.Entries)}",
    };

    bool _selected = target.Recommended;
    public bool IsSelected
    {
        get => _selected && CanSelect;
        set { if (Set(ref _selected, value)) owner.Recalc(); }
    }
}

public sealed record DeepGroupVM(string Title, string Hint, IReadOnlyList<DeepItemVM> Items);

/// <summary>The Deep Clean tab.</summary>
public sealed class DeepCleanVM : ObservableObject
{
    readonly MainVM _main;
    readonly List<DeepItemVM> _items;
    bool _measured, _working;

    public DeepCleanVM(MainVM main)
    {
        _main = main;
        _items = DeepClean.Targets.Select(t => new DeepItemVM(t, this)).ToList();
        IReadOnlyList<DeepItemVM> Of(DeepGroup g) => _items.Where(i => i.Target.Group == g).ToList();
        Groups =
        [
            new(S.DeepGroupCaches, S.DeepGroupCachesHint, Of(DeepGroup.Caches)),
            new(S.DeepGroupWindows, S.DeepGroupWindowsHint, Of(DeepGroup.Windows)),
            new(S.DeepGroupHistory, S.DeepGroupHistoryHint, Of(DeepGroup.History)),
        ];
        ApplyCommand = new RelayCommand(() => _ = ApplyAsync(), () => !IsWorking && Selected.Any());
        RefreshCommand = new RelayCommand(() => _ = MeasureAsync(), () => !IsWorking);
    }

    public bool IsAdmin => _main.IsAdmin;
    public IReadOnlyList<DeepGroupVM> Groups { get; }
    public RelayCommand ApplyCommand { get; }
    public RelayCommand RefreshCommand { get; }
    IEnumerable<DeepItemVM> Selected => _items.Where(i => i.IsSelected);

    public bool IsWorking
    {
        get => _working;
        private set
        {
            Set(ref _working, value);
            Raise(nameof(IsIdle));
            Recalc();
        }
    }
    public bool IsIdle => !IsWorking;
    public bool AsksAdmin => !IsAdmin && Selected.Any(i => i.Target.NeedsAdmin);

    string _status = "";
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string SelectedText => Loc.Format("DeepSelected", Selected.Count(), Format.Bytes(Selected.Sum(i => i.Size?.Bytes ?? 0)));

    internal void Recalc()
    {
        Raise(nameof(SelectedText));
        Raise(nameof(AsksAdmin));
        ApplyCommand.RaiseCanExecuteChanged();
        RefreshCommand.RaiseCanExecuteChanged();
    }

    public void EnsureMeasured()
    {
        if (!_measured && !IsWorking) _ = MeasureAsync();
    }

    async Task MeasureAsync()
    {
        if (IsWorking) return;
        IsWorking = true;
        try { await MeasureItemsAsync(); }
        finally { IsWorking = false; }
    }

    async Task MeasureItemsAsync()
    {
        _measured = true;
        Status = S.DeepMeasuring;
        foreach (var i in _items)
        {
            i.Size = _main.IsDemo ? DemoData.DeepSize(i.Target) : await Task.Run(() => DeepClean.Measure(i.Target));
            Recalc();
        }
        Status = "";
    }

    // History and resets free nothing worth naming.
    static string DoneText(long freed) => freed > 0 ? Loc.Format("DeepDone", Format.Bytes(freed)) : S.DeepDoneNoSpace;

    async Task ApplyAsync()
    {
        var picked = Selected.ToList();
        if (IsWorking || _main.IsBusy || picked.Count == 0) return;
        var body = string.Join("\n", picked.Select(i => "• " + i.Title)) + "\n\n" + S.DeepConfirmBody;
        if (AsksAdmin) body += " " + S.DeepConfirmAdmin;
        if (!await _main.ConfirmAsync(S.DeepConfirmTitle, body, S.DeepApply)) return;
        if (IsWorking || _main.IsBusy) return;

        IsWorking = _main.IsBusy = true;
        Status = S.DeepCleaning;
        try
        {
            if (_main.IsDemo)
            {
                await Task.Delay(900);
                _main.ShowToast(DoneText(picked.Sum(i => i.Size?.Bytes ?? 0)));
                foreach (var i in picked) i.Size = new DeepSize();
                return;
            }
            var r = await DeepClean.ApplyAsync(picked.Select(i => i.Target).ToList());
            _main.AddToLifetime(r.Freed);
            _main.RefreshDrives();
            await MeasureItemsAsync();
            _main.ShowToast(DoneText(r.Freed) + (r.Declined ? " " + S.DeepDeclined : ""));
        }
        catch (Exception ex) { _main.ShowToast(S.CleaningStopped + ex.Message); }
        finally
        {
            Status = "";
            IsWorking = _main.IsBusy = false;
        }
    }
}
