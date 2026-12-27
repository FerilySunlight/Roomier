using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Toolkit.Uwp.Notifications;
using Roomier;
using Roomier.Core;
using Roomier.Services;
using Roomier.ViewModels;
using Roomier.Views;

namespace Roomier.DesktopChecks;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/Roomier;component/Themes/Styles.xaml", UriKind.Relative),
        });
        var exitCode = 0;
        app.Startup += async (_, _) =>
        {
            try
            {
                var snapshotIndex = Array.IndexOf(args, "--snapshot");
                var snapshot = snapshotIndex >= 0 && snapshotIndex + 1 < args.Length ? args[snapshotIndex + 1] : null;
                await CheckLifecycle(snapshot);
                if (args.Contains("--notifications")) CheckNotifications();
                Console.WriteLine("Desktop checks passed.");
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); exitCode = 1; }
            finally { app.Shutdown(); }
        };
        app.Run();
        return exitCode;
    }

    static async Task CheckLifecycle(string? snapshot)
    {
        var vm = new MainVM(demo: true);
        CheckCategoryItems(vm);
        var window = new MainWindow(vm)
        {
            Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
        };
        var quitRequests = 0;
        using (var desktop = new DesktopController(window, vm, () => quitRequests++))
        {
            window.Show();
            await CheckSettings(desktop, window, snapshot);
            await CheckUpdateCard(vm, window);
            await CheckHome(vm);
            await CheckOverview(vm, window);
            await CheckTools(vm, window);
            await CheckSpaceMap(vm, window);
            await CheckDeepClean(vm, window);
            await CheckFastSearch(vm, window);
            await CheckSearchTrouble(vm);
            vm.FastSearch.HideFuture = true;
            Require(desktop.Preferences.HideFutureDates, "Hiding future dates should be remembered.");
            vm.FastSearch.HideFuture = false;
            Require(!desktop.Preferences.HideFutureDates, "Showing them again should be remembered too.");
            desktop.Apply(new Preferences { RunInBackground = true, LowSpaceAlerts = true, WeeklyChecks = true });
            window.Close();
            Require(!window.IsVisible && quitRequests == 0, "Closing in background mode should hide the window.");
            desktop.Open();
            Require(window.IsVisible, "Opening from the tray should restore the window.");
            desktop.Handle("snooze");
            Require(desktop.Preferences.SnoozedUntil > DateTimeOffset.UtcNow.AddHours(23), "Snooze should last a day.");
            desktop.Handle("disable");
            Require(!desktop.Preferences.LowSpaceAlerts && !desktop.Preferences.WeeklyChecks, "Turn off should disable both reminders.");
            desktop.Handle("resume");
            Require(desktop.Preferences.SnoozedUntil is null, "Resume should clear the pause.");
            desktop.Apply(new Preferences());
            window.Close();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(quitRequests == 1, "Closing with background mode off should exit.");
        }
        window.Close();
        Console.WriteLine("PASS: tray lifecycle, snooze, resume, reminder opt-out and normal close.");
    }

    static void CheckCategoryItems(MainVM owner)
    {
        foreach (int count in new[] { 39, 40, 41, 86 })
        {
            var model = Catalog.Create("downloads");
            for (int i = 0; i < count; i++)
                model.Items.Add(new CleanupItem { Name = $"File {i}", Paths = [], Size = 1, IsFile = true });

            var category = new CategoryVM(model, owner);
            Require(category.VisibleItems.Count() == Math.Min(40, count), "The initial list should be limited to 40 items.");
            Require(category.CanToggleItems == (count > 40), "Only long lists should offer expansion.");
            Require(category.ToggleItemsCommand.CanExecute(null) == (count > 40), "The command should be available only for long lists.");
            if (!category.CanToggleItems) continue;

            category.IsSelected = true;
            var changes = new List<string?>();
            category.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
            category.ToggleItemsCommand.Execute(null);
            Require(category.VisibleItems.SequenceEqual(category.Items), "Expansion should show every original item.");
            Require(category.SelectedSize == count, "Expansion must preserve selection.");
            Require(changes.Contains(nameof(CategoryVM.VisibleItems)) && changes.Contains(nameof(CategoryVM.ToggleItemsText)),
                "Expansion must notify the item list and toggle label bindings.");

            category.Items[^1].IsSelected = false;
            category.ToggleItemsCommand.Execute(null);
            Require(category.VisibleItems.Count() == 40, "Collapsing should restore the preview.");
            Require(category.SelectedItems().Count == count - 1, "Collapsing must preserve individual selections.");
            category.ToggleItemsCommand.Execute(null);
            Require(!category.VisibleItems.Last().IsSelected, "Reopening must preserve hidden item selections.");
        }
        Console.WriteLine("PASS: category list expansion and selection preservation.");
    }

    static async Task CheckSettings(DesktopController desktop, Window owner, string? snapshot)
    {
        var settings = new SettingsWindow(desktop)
        {
            Owner = owner, Left = -20000, Top = -20000, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
        };
        settings.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        T Control<T>(string name) where T : FrameworkElement => (T)settings.FindName(name);
        var save = Control<Button>("SaveButton");
        Require(save.IsEnabled, "Settings should be ready to save after loading.");
        Require(!Control<CheckBox>("StartupCheck").IsEnabled, "Demo mode must not register startup.");
        if (snapshot != null)
        {
            var bitmap = new RenderTargetBitmap((int)settings.ActualWidth * 2, (int)settings.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(settings);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = System.IO.File.Create(snapshot);
            png.Save(output);
        }
        var lowSpace = Control<CheckBox>("LowSpaceCheck");
        lowSpace.IsChecked = true;
        lowSpace.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Require(Control<CheckBox>("BackgroundCheck").IsChecked == true, "Enabling reminders should also enable tray mode.");
        Control<TextBox>("ThresholdBox").Text = "0";
        save.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Require(settings.IsVisible && !desktop.Preferences.LowSpaceAlerts, "Invalid thresholds must not save preferences.");
        Control<TextBox>("ThresholdBox").Text = "20";
        save.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Require(!settings.IsVisible && desktop.Preferences.LowSpaceAlerts && desktop.Preferences.LowSpaceGB == 20,
            "Valid settings should save and close the window.");
        Console.WriteLine("PASS: settings initialization, dependencies, validation and saving.");
    }

    /// <summary>Tree and map share one selection, zooming works both ways, and recycling (demo: nothing real) updates both.</summary>
    static async Task CheckSpaceMap(MainVM vm, MainWindow window)
    {
        async Task Settle(Func<bool> done)
        {
            for (int i = 0; i < 400 && !done(); i++) await Task.Delay(50);
            Require(done(), "Timed out waiting for the app.");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
        vm.ScanCommand.Execute(null);
        await Settle(() => vm.State == AppState.Results);
        vm.IsSpaceTab = true;
        var space = vm.SpaceMap;
        await Settle(() => space.HasData);

        var map = Descendant<Roomier.Controls.TreemapView>(window)!;
        var view = Descendant<SpaceMapView>(window)!;
        var tree = (ListBox)view.FindName("Tree");
        Require(map.ActualWidth > 200 && map.ActualHeight > 200, "The map should have room.");
        Require(ReferenceEquals(map.Folder, space.Folder) && tree.SelectedItem == space.SelectedRow, "Bindings should be live.");
        Require(space.Rows.Skip(1).Zip(space.Rows.Skip(2)).All(p => p.First.Ref.Size >= p.Second.Ref.Size), "The tree should be sorted by size.");

        // Map to tree: selecting a nested file opens the folders that lead to it.
        var root = space.Folder!;
        var downloads = root.Children.First(c => c.Name == "Users").Children.First(c => c.Name == "you").Children.First(c => c.Name == "Downloads");
        var file = new SpaceRef(downloads, SpaceRefType.File, downloads.Files[0]);
        map.SetCurrentValue(Roomier.Controls.TreemapView.SelectedProperty, file);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(space.Selected == file && (tree.SelectedItem as SpaceRowVM)?.Ref == file, "A file picked on the map should be selected in the tree.");
        Require(ReferenceEquals(space.Folder, root), "Selecting inside the map should not zoom.");

        // Zoom, then pick something outside the zoomed folder in the tree.
        var opened = new List<string>();
        space.OpenFile = opened.Add;
        map.OpenCommand!.Execute(file);
        Require(opened.Count == 0, "From outside its folder, a file tile should zoom and not open anything.");
        Require(ReferenceEquals(map.Folder, downloads) && space.CanGoUp && space.Crumbs.Count == 4, "Zooming should move the map and the path.");
        map.OpenCommand!.Execute(file);
        space.TreeOpenCommand.Execute(file);
        Require(opened.SequenceEqual([file.FullPath, file.FullPath]), "A file should open from its folder on the map, and from the tree.");
        space.TreeOpenCommand.Execute(new SpaceRef(downloads, SpaceRefType.SmallFiles));
        space.TreeOpenCommand.Execute(new SpaceRef(downloads));
        Require(opened.Count == 2 && ReferenceEquals(space.Folder, downloads), "Only files should be opened.");
        tree.SelectedItem = space.Rows.First(r => r.Name == "Windows");
        Require(ReferenceEquals(map.Folder, root) && map.Selected?.Node.Name == "Windows", "The map should follow the tree.");
        Require(!space.RecycleCommand.CanExecute(null), "Windows must not be offered for recycling.");

        // Collapsing the folder that holds the selection moves the selection to that folder.
        space.Selected = file;
        var users = space.Rows.First(r => r.Name == "Users");
        users.ToggleCommand.Execute(null);
        Require(space.SelectedRow == users && tree.SelectedItem == users && !space.Rows.Any(r => r.Name == "Downloads"), "Collapsing should keep a visible selection.");

        // Recycling, with the confirmation both refused and accepted.
        space.Selected = file;
        long before = root.Size;
        space.RecycleCommand.Execute(null);
        Require(vm.ConfirmVisible, "Recycling must ask first.");
        vm.ConfirmNoCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(root.Size == before && space.Rows.Any(r => r.Ref == file), "Cancel must change nothing.");
        space.RecycleCommand.Execute(null);
        vm.ConfirmYesCommand.Execute(null);
        await Settle(() => root.Size != before);
        Require(root.Size == before - file.Size && space.Rows.All(r => r.Ref != file), "The recycled file should leave the tree.");
        Require(space.BigFiles.All(b => b.Model.FullPath != file.FullPath), "The recycled file should leave the biggest files.");
        Require((tree.SelectedItem as SpaceRowVM)?.Ref.Node == downloads, "The folder it was in should be selected.");

        // Recycling the folder the map is zoomed into goes up one level.
        space.Open(root.Children.First(c => c.Name == "Program Files").Children[0]);
        var app = space.Folder!;
        space.RecycleCommand.Execute(null);
        vm.ConfirmYesCommand.Execute(null);
        await Settle(() => space.Folder != app);
        Require(space.Folder!.Name == "Program Files" && space.Rows.All(r => r.Ref.Node != app), "The map should leave a recycled folder.");
        Console.WriteLine("PASS: space map selection sync, zoom, collapse and recycling.");
    }

    static async Task CheckDeepClean(MainVM vm, MainWindow window)
    {
        vm.IsDeepTab = true;
        var deep = vm.DeepClean;
        for (int i = 0; i < 200 && deep.IsWorking; i++) await Task.Delay(20);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(!vm.IsSpaceTab && !vm.IsCleanupTab && Descendant<DeepCleanView>(window)!.IsVisible, "Only the Deep Clean tab should show.");
        var items = deep.Groups.SelectMany(g => g.Items).ToList();
        Require(items.All(i => i.IsSelected == (i.Target.Recommended && i.CanSelect)), "Only the recommended items should start ticked.");
        Require(items.Where(i => i.CanSelect == false).All(i => !i.IsSelected), "Empty items can't be ticked.");

        var picked = items.Where(i => i.IsSelected).ToList();
        deep.ApplyCommand.Execute(null);
        Require(vm.ConfirmVisible, "Apply must ask first.");
        vm.ConfirmNoCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(picked.All(i => i.IsSelected), "Cancel must change nothing.");
        deep.ApplyCommand.Execute(null);
        vm.ConfirmYesCommand.Execute(null);
        for (int i = 0; i < 200 && (deep.IsWorking || picked[0].IsSelected); i++) await Task.Delay(20);
        Require(picked.All(i => !i.CanSelect && !i.IsSelected), "Cleaned items should end up empty and unticked.");
        Require(!deep.ApplyCommand.CanExecute(null), "Nothing ticked: nothing to apply.");
        Console.WriteLine("PASS: deep clean defaults, confirmation and apply (demo).");
    }

    /// <summary>Answers like Everything would, or fails the way it can.</summary>
    sealed class FakeSearch : ISearchBackend
    {
        public readonly List<(SearchQuery Query, int Offset, int Count)> Asked = [];
        public SearchProblem Problem;
        public int DelayMs, Total = 25_000;
        /// <summary>A list that changes, instead of generated names.</summary>
        public List<FoundItem>? Files;
        int _running;
        public bool Overlapped;

        public SearchProblem Check() => Problem;
        public SearchPage Search(SearchQuery q, int offset, int count)
        {
            if (Interlocked.Increment(ref _running) > 1) Overlapped = true;
            try
            {
                lock (Asked) Asked.Add((q, offset, count));
                Thread.Sleep(DelayMs);
                if (Problem != SearchProblem.None) throw new SearchUnavailableException(Problem);
                if (Files is { } files) { var now = files.ToList(); return new(now.Skip(offset).Take(count).ToList(), now.Count); }
                return new(Enumerable.Range(offset, Math.Min(count, Total - offset)).Select(i => new FoundItem($"{q.Text}{i}.txt", @"C:\demo", false, i, null)).ToList(), Total);
            }
            finally { Interlocked.Decrement(ref _running); }
        }
    }

    static async Task Until(Func<bool> done, string what)
    {
        for (int i = 0; i < 500 && !done(); i++) await Task.Delay(20);
        Require(done(), "Timed out: " + what);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    static async Task CheckFastSearch(MainVM vm, MainWindow window)
    {
        vm.IsSearchTab = true;
        var view = Descendant<FastSearchView>(window)!;
        var grid = (DataGrid)view.FindName("Grid");
        var fake = new FakeSearch();
        var search = new FastSearchVM(vm, fake);
        view.DataContext = search;

        await Until(() => search.Results.Count == FastSearchVM.FirstPage, "every file, before anything is typed");
        Require(fake.Asked[0].Query is { Text: "", Sort: SearchSort.Modified, Descending: true }, "It should open with the newest files first.");

        // Typing quickly asks once, for the finished text.
        fake.Asked.Clear();
        foreach (var t in new[] { "r", "re", "rep", "repo" }) { search.Text = t; await Task.Delay(15); }
        await Until(() => search.Results[0].Name.StartsWith("repo"), "the search");
        Require(fake.Asked.All(a => a.Query.Text is "" or "repo"), "Only the finished text should be searched.");
        window.UpdateLayout();
        Require(Descendant<VirtualizingStackPanel>(grid) != null, "Rows should sit in a virtualizing panel.");
        double columns = grid.Columns.Sum(c => c.ActualWidth);
        Require(grid.Columns.Count == 4 && grid.Columns.All(c => c.ActualWidth >= 90) && columns > grid.ActualWidth * 0.95 && columns <= grid.ActualWidth,
            $"The four columns should fill the table: {columns:0} of {grid.ActualWidth:0}.");
        int rows = Count<DataGridRow>(grid);
        Require(rows is > 3 and < 100, $"Only visible rows should exist, found {rows}.");

        // Scrolling down loads more, without gaps, up to the limit.
        for (int i = 0; i < 60 && search.Results.Count < FastSearchVM.MaxRows; i++)
        {
            int had = search.Results.Count;
            grid.ScrollIntoView(search.Results[^1]);
            await Until(() => search.Results.Count > had, "more rows");
        }
        Require(search.Results.Select(r => r.Item.Size).SequenceEqual(Enumerable.Range(0, FastSearchVM.MaxRows).Select(i => (long?)i)), "Pages should join without gaps.");
        Require(fake.Asked.All(a => a.Count is > 0 and <= FastSearchVM.MaxRows), "Every question should have a limit.");
        Require(Count<DataGridRow>(grid) < 100, "Thousands of rows should still be virtualized.");

        // A newer search replaces one still being answered, and questions never overlap.
        fake.DelayMs = 60;
        search.Text = "old";
        await Until(() => fake.Asked[^1].Query.Text == "old", "the old search");
        search.Regex = search.MatchPath = search.MatchCase = true;
        search.Text = "new";
        await Until(() => search.Results[0].Name.StartsWith("new"), "the new search");
        Require(fake.Asked[^1].Query is { Regex: true, MatchPath: true, MatchCase: true }, "Filters should be passed on.");
        Require(!fake.Overlapped, "Everything should get one question at a time.");
        fake.DelayMs = 0;

        search.HideFuture = true;
        await Until(() => fake.Asked[^1].Query.HideFuture, "hiding future dates");
        search.SortBy(SearchSort.Size);
        await Until(() => fake.Asked[^1].Query is { Sort: SearchSort.Size, Descending: true } && !search.IsSearching, "sorting");

        // Live: a new file shows up by itself, a changed one moves, a deleted one goes, and the selected row stays selected.
        FoundItem File(string name, long size = 1) => new(name, @"C:\demo", false, size, null);
        fake.Files = Enumerable.Range(0, 50).Select(i => File($"f{i}")).ToList();
        search.Text = "live";
        await Until(() => search.Results.Count == 50, "the live list");
        grid.SelectedIndex = 10;
        var picked = search.Selected!;
        var resets = 0;
        search.Results.CollectionChanged += (_, e) => { if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++; };
        var f30 = fake.Files[30];
        fake.Files = [File("screenshot.png"), File("f30", 99), .. fake.Files.Where(f => f != f30 && f.Name != "f3")];
        await Until(() => search.Results[0].Name == "screenshot.png", "the new file");
        Require(search.Results.Select(r => r.Item).SequenceEqual(fake.Files), "The list should match the new answer exactly.");
        Require(resets == 0 && search.Selected == picked && grid.SelectedItem == picked, "A live update must not disturb the selection.");
        fake.Files = [File("newer.png"), picked.Item, .. fake.Files.Where(f => f != picked.Item)];
        await Until(() => search.Results[0].Name == "newer.png", "the next file");
        Require(search.Selected == picked && grid.SelectedItem == picked && search.Results[1] == picked, "A selected row that moves should stay selected.");

        // Paused while a menu is open, stopped when the tab can't be seen.
        search.IsPaused = true;
        await Task.Delay(150);
        fake.Files = [File("later.png"), .. fake.Files];
        await Task.Delay(FastSearchVM.LiveMs + 400);
        Require(search.Results[0].Name == "newer.png", "The list should hold still under an open menu.");
        search.IsPaused = false;
        await Until(() => search.Results[0].Name == "later.png", "resuming");
        vm.IsCleanupTab = true;
        await Task.Delay(200);
        int asked = fake.Asked.Count;
        await Task.Delay(FastSearchVM.LiveMs + 400);
        Require(!search.IsLive && fake.Asked.Count == asked, "Another tab should stop the updates.");
        vm.IsSearchTab = true;
        await Until(() => fake.Asked.Count > asked, "continuing on return");
        fake.Files = null;
        search.Text = "keep";
        await Until(() => search.Results[0].Name.StartsWith("keep"), "the last search");

        // Right-click actions. Demo mode: nothing real is touched.
        grid.SelectedIndex = 3;
        var victim = search.Selected!;
        Require(search.RecycleCommand.CanExecute(null), "An ordinary file can be recycled.");
        search.RecycleCommand.Execute(null);
        Require(vm.ConfirmVisible, "Recycling must ask first.");
        vm.ConfirmYesCommand.Execute(null);
        await Until(() => vm.ToastText.Contains(victim.Name), "recycling");
        view.DataContext = vm.FastSearch;
        Console.WriteLine("PASS: fast search live updates, paging, virtualization, filters, sorting and recycling (fake data).");
    }

    static async Task CheckSearchTrouble(MainVM vm)
    {
        foreach (var problem in new[] { SearchProblem.NotInstalled, SearchProblem.NotRunning, SearchProblem.NotResponding })
        {
            var fake = new FakeSearch { Problem = problem };
            var search = new FastSearchVM(vm, fake);
            search.IsLive = true;
            await Until(() => search.Problem == problem, "noticing the problem on opening");
            search.Text = "x";
            await Until(() => fake.Asked.Count > 0 && !search.IsSearching, "a failed search");
            Require(search.HasProblem && search.ProblemTitle.Length > 0 && search.CanFix == (problem != SearchProblem.NotResponding), "The problem should be explained.");
            fake.Problem = SearchProblem.None;
            search.RetryCommand.Execute(null);
            await Until(() => search.Results.Count == FastSearchVM.FirstPage && !search.HasProblem, "recovery");
            search.IsLive = false;
        }

        // A hung Everything: said soon, not asked again meanwhile, and the answer still shows when it finally comes.
        var slow = new FakeSearch { DelayMs = 900, Total = 5 };
        var stuck = new FastSearchVM(vm, slow, TimeSpan.FromMilliseconds(200)) { Text = "a" };
        await Until(() => stuck.Problem == SearchProblem.NotResponding, "noticing a hang");
        stuck.RetryCommand.Execute(null);
        stuck.RetryCommand.Execute(null);
        Require(slow.Asked.Count == 1, "A hung search must not be piled up on.");
        await Until(() => stuck.Results.Count == 5 && !stuck.HasProblem, "recovering from a hang");
        Console.WriteLine("PASS: fast search explains a missing, stopped or hung Everything and recovers.");
    }

    static int Count<T>(DependencyObject parent) where T : DependencyObject
    {
        int n = 0;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            n += (child is T ? 1 : 0) + Count<T>(child);
        }
        return n;
    }

    static async Task CheckUpdateCard(MainVM vm, MainWindow window)
    {
        var offer = typeof(MainVM).GetMethod("Offer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var button = Find(b => b.Command == vm.InstallUpdateCommand);
        Require(!button.IsVisible, "Without a new version there's nothing to offer.");
        offer.Invoke(vm, [new Release(new Version(99, 0, 0), null, 0, null)]);
        double before = window.Height;
        foreach (var height in new[] { window.MinHeight, before })
        {
            window.Height = height;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            double bottom = button.TranslatePoint(new Point(0, button.ActualHeight), window).Y;
            Require(button.IsVisible && bottom > 0 && bottom < window.ActualHeight - 20, $"The update button should be in view at a height of {height}, its end is at {bottom:0}.");
        }
        offer.Invoke(vm, [null]);
        Require(!vm.HasUpdate, "The card should go away again.");
        Console.WriteLine("PASS: the update card is visible at every window height.");

        Button Find(Func<Button, bool> match)
        {
            var todo = new Stack<DependencyObject>([window]);
            while (todo.TryPop(out var d))
            {
                if (d is Button b && match(b)) return b;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) todo.Push(VisualTreeHelper.GetChild(d, i));
            }
            throw new InvalidOperationException("Button not found.");
        }
    }

    static async Task CheckHome(MainVM vm)
    {
        Require(vm.State == AppState.Home && !vm.HasScanned, "It should start on the home screen.");
        vm.OpenSearchCommand.Execute(null);
        Require(vm.State == AppState.Results && vm.IsSearchTab && !vm.HasScanned, "Search should open without a scan.");
        vm.IsCleanupTab = true;
        await Until(() => vm.HasScanned && vm.State == AppState.Results, "the scan the Cleanup tab needs");
        Require(vm.IsCleanupTab, "Cleanup should show the results.");
    }

    static async Task CheckOverview(MainVM vm, MainWindow window)
    {
        vm.HomeScanCommand.Execute(null);
        await Until(() => vm.State == AppState.Results, "the scan");
        Require(vm.IsOverviewTab && Descendant<OverviewView>(window)!.IsVisible, "The home screen's scan should end on the Overview.");
        var o = vm.Overview;
        await Until(() => o.Map.HasData && o.Cards.All(c => !c.IsLoading), "all cards");
        Require(o.Cards.Count == 6 && o.Cards.All(c => c.Lines.Count is > 0 and <= 3), "Every card should have something to show.");
        Require(o.Kinds.Sum(k => k.Size) == vm.SpaceMap.Root!.FullSize, "The types should add up to the whole drive.");

        // A type leads to its files, and removing one there corrects the Overview.
        o.Kinds.First(k => k.Name == SpaceRowVM.KindName(FileKind.Video)).Open!.Execute(null);
        var big = vm.Tools.Tools.OfType<BigFilesTool>().Single();
        Require(vm.IsToolsTab && vm.Tools.Selected == big, "A type should open the big files.");
        await Until(() => !big.IsBusy, "the big files");
        var files = big.Rows.Where(r => r.IsItem).ToList();
        Require(files.Count > 0 && files.All(r => FileKinds.Of(r.Path) == FileKind.Video), "Only that type should be listed.");
        long before = vm.SpaceMap.Root!.Size;
        files[0].IsSelected = true;
        big.ApplyCommand.Execute(null);
        vm.ConfirmYesCommand.Execute(null);
        await Until(() => vm.SpaceMap.Root!.Size == before - files[0].Size && !big.IsBusy, "removing a big file");
        Require(big.Rows.All(r => r.Path != files[0].Path), "The file should leave the list.");
        Require(o.Kinds.Sum(k => k.Size) == vm.SpaceMap.Root!.FullSize, "The Overview should follow.");

        vm.IsOverviewTab = true;
        var bin = o.Cards.Single(c => c.HasAction);
        bin.ActionCommand.Execute(null);
        Require(vm.ConfirmVisible, "Emptying must ask first.");
        vm.ConfirmYesCommand.Execute(null);
        await Until(() => bin.IsEmpty, "emptying the bin");
        foreach (var c in o.Cards)
        {
            vm.IsOverviewTab = true;
            c.MoreCommand.Execute(null);
            Require(!vm.IsOverviewTab, "More should lead somewhere: " + c.Title);
        }
        await Until(() => vm.Tools.Tools.All(t => !t.IsBusy), "the tools");
        Console.WriteLine("PASS: overview cards, types, big files and emptying the bin (demo).");
    }

    static async Task CheckTools(MainVM vm, MainWindow window)
    {
        vm.OpenToolsCommand.Execute(null);
        var view = Descendant<ToolsView>(window)!;
        var list = (ListBox)view.FindName("List");
        foreach (var tool in vm.Tools.Tools)
        {
            vm.Tools.Selected = tool;
            await Until(() => !tool.IsBusy, "opening " + tool.Title);
            tool.RunCommand.Execute(null);
            await Until(() => !tool.IsBusy && tool.Rows.Count > 0, "running " + tool.Title);
            Require(list.Items.Count == tool.Rows.Count && list.IsVisible, "The list should show the selected tool.");
            Require(tool.Title != "Tool" && tool.Hint.Length > 20, "Every tool should say what it does.");
        }

        var trash = vm.Tools.Tools.OfType<RecycleBinTool>().Single();
        vm.Tools.Selected = trash;
        int inBin = trash.Rows.Count;
        trash.Rows[0].Action!.Execute(null);
        await Until(() => trash.Rows.Count == inBin - 1, "restoring");

        var duplicates = vm.Tools.Tools.OfType<DuplicatesTool>().Single();
        vm.Tools.Selected = duplicates;
        List<ToolRowVM> Setups() => duplicates.Rows.Where(r => r.IsItem && r.Name.StartsWith("setup")).ToList();
        Require(Setups().Select(r => r.IsSelected).SequenceEqual([false, true, true]), "Numbered copies should start ticked, the original not.");
        Require(duplicates.Rows.Where(r => r.Name.StartsWith("vacation")).All(r => !r.IsSelected), "The same file in another folder is the user's call.");
        Setups()[0].IsSelected = true;
        Require(!Setups()[0].IsSelected, "The last copy must not be tickable.");
        duplicates.TickAllCommand.Execute(null);
        Require(duplicates.Rows.Count(r => r.IsSelected) == 4, "All extra copies, and only those.");
        duplicates.ApplyCommand.Execute(null);
        Require(vm.ConfirmVisible, "Removing must ask first.");
        vm.ConfirmYesCommand.Execute(null);
        await Until(() => !duplicates.IsBusy && duplicates.Rows.Count == 0, "removing the copies");
        Console.WriteLine("PASS: opening search and tools from home, all tools, and the duplicate rules (demo).");
    }

    static T? Descendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child as T is { } hit || (hit = Descendant<T>(child)!) != null) return hit;
        }
        return null;
    }

    static void CheckNotifications()
    {
        // This console app gets its own notification identity. Never unregister Roomier's identity.
        using var notifications = new NotificationService();
        try
        {
            Require(notifications.Show("Roomier notification test", "This test notification will clear itself.", "test"),
                notifications.Error ?? "Windows has disabled notifications for the test app.");
            Require(ToastNotificationManagerCompat.History.GetHistory().Any(n => n.Tag == "test"), "Notification should appear in Windows history.");
            notifications.Clear();
            Require(ToastNotificationManagerCompat.History.GetHistory().Count == 0, "Test notification should be cleared.");
            Console.WriteLine("PASS: native notification registration, delivery and removal.");
        }
        finally { ToastNotificationManagerCompat.Uninstall(); }
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
