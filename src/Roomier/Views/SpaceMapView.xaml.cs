using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Roomier.ViewModels;

namespace Roomier.Views;

/// <summary>The Space map tab: folder tree on the left, treemap on the right, one shared selection.</summary>
public partial class SpaceMapView : UserControl
{
    public SpaceMapView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is SpaceMapVM old) old.RowRevealed -= ScrollTo;
            if (e.NewValue is SpaceMapVM now) now.RowRevealed += ScrollTo;
        };
    }

    SpaceMapVM? Vm => DataContext as SpaceMapVM;

    // After the list has taken in the rows that were just added.
    void ScrollTo(SpaceRowVM row) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
    {
        if (Vm?.SelectedRow != row) return;
        Tree.ScrollIntoView(row);
        // Keep arrow keys going from the new row when the tree is what's being used.
        if (Tree.IsKeyboardFocusWithin && Tree.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item) item.Focus();
    });

    static SpaceRowVM? RowAt(object source)
    {
        for (var d = source as DependencyObject; d is Visual; d = VisualTreeHelper.GetParent(d))
        {
            if (d is Button) return null; // the open/close arrow
            if (d is ListBoxItem { DataContext: SpaceRowVM row }) return row;
        }
        return null;
    }

    void Tree_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // The menu acts on the selection, so it must be the row that was right-clicked.
        if (RowAt(e.OriginalSource) is { } row && Vm is { } vm) vm.SelectedRow = row;
        else e.Handled = true;
    }

    void Tree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && RowAt(e.OriginalSource) is { } row) Vm?.TreeOpenCommand.Execute(row.Ref);
    }

    void Tree_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        switch (e.Key)
        {
            case Key.Right: vm.StepTree(into: true); break;
            case Key.Left: vm.StepTree(into: false); break;
            case Key.Enter when vm.SelectedRow is { } row: vm.TreeOpenCommand.Execute(row.Ref); break;
            case Key.Back: vm.UpCommand.Execute(null); break;
            case Key.Delete when vm.RecycleCommand.CanExecute(null): vm.RecycleCommand.Execute(null); break;
            default: return;
        }
        e.Handled = true;
    }
}
