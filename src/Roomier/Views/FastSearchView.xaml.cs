using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Roomier.Core;
using Roomier.ViewModels;

namespace Roomier.Views;

public partial class FastSearchView : UserControl
{
    public FastSearchView()
    {
        InitializeComponent();
        // Ready to type as soon as the tab opens.
        IsVisibleChanged += (_, _) =>
        {
            FollowVisibility();
            if (IsVisible) Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Box.Focus());
        };
        Loaded += (_, _) =>
        {
            if (_window != null || Window.GetWindow(this) is not { } window) return;
            _window = window;
            window.StateChanged += (_, _) => FollowVisibility();
        };
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is FastSearchVM old) { old.IsLive = false; old.Answered -= ToTop; }
            if (e.NewValue is FastSearchVM now) now.Answered += ToTop;
            FollowVisibility();
        };
    }

    Window? _window;

    /// <summary>Live only while there's something to see: not on another tab, minimized or in the tray.</summary>
    void FollowVisibility()
    {
        if (Vm is { } vm) vm.IsLive = IsVisible && _window?.WindowState != WindowState.Minimized;
    }

    void ToTop()
    {
        if (Grid.Items.Count > 0) Grid.ScrollIntoView(Grid.Items[0]);
    }

    void Grid_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (Vm is not { } vm) return;
        vm.IsAtTop = e.VerticalOffset < 1; // counted in rows
        if (e.VerticalOffset + e.ViewportHeight > e.ExtentHeight - 60) vm.LoadMore();
    }

    void Menu_Opened(object sender, RoutedEventArgs e) { if (Vm is { } vm) vm.IsPaused = true; }
    void Menu_Closed(object sender, RoutedEventArgs e) { if (Vm is { } vm) vm.IsPaused = false; }

    FastSearchVM? Vm => DataContext as FastSearchVM;

    static bool OnRow(object source)
    {
        for (var d = source as DependencyObject; d is Visual; d = VisualTreeHelper.GetParent(d))
            if (d is DataGridRow) return true;
        return false;
    }

    void Grid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true; // Everything sorts all matches; the grid would only sort the rows it has
        if (Vm is not { } vm) return;
        vm.SortBy(Enum.Parse<SearchSort>(e.Column.SortMemberPath));
        foreach (var c in Grid.Columns)
            c.SortDirection = c != e.Column ? null : vm.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
    }

    void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && OnRow(e.OriginalSource)) Vm?.OpenCommand.Execute(null);
    }

    void Grid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // A right-click selects its row first. Not on a row: nothing to act on.
        if (!OnRow(e.OriginalSource) || Vm?.Selected is null) e.Handled = true;
    }

    void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is not { Selected: not null } vm) return;
        if (e.Key == Key.Enter) vm.OpenCommand.Execute(null);
        else if (e.Key == Key.Delete && vm.RecycleCommand.CanExecute(null)) vm.RecycleCommand.Execute(null);
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) vm.CopyCommand.Execute(null);
        else return;
        e.Handled = true;
    }

    void Box_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Down || Grid.Items.Count == 0) return;
        Grid.SelectedIndex = Math.Max(0, Grid.SelectedIndex);
        Grid.ScrollIntoView(Grid.SelectedItem);
        Grid.CurrentCell = new DataGridCellInfo(Grid.SelectedItem, Grid.Columns[0]);
        Grid.Focus();
        e.Handled = true;
    }
}
