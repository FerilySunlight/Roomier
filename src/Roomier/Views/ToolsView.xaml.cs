using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Roomier.Core;
using Roomier.Localization;
using Roomier.ViewModels;

namespace Roomier.Views;

public partial class ToolsView : UserControl
{
    public ToolsView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (IsVisible) (DataContext as ToolsVM)?.Selected.Opened(); };
    }

    bool IsDemo => (Window.GetWindow(this)?.DataContext as MainVM)?.IsDemo != false;
    string? SelectedPath => (List.SelectedItem as ToolRowVM)?.Path;

    static ToolRowVM? RowAt(object source)
    {
        for (var d = source as DependencyObject; d is Visual; d = VisualTreeHelper.GetParent(d))
        {
            if (d is ButtonBase) return null;
            if (d is ListBoxItem { DataContext: ToolRowVM row }) return row;
        }
        return null;
    }

    void List_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (RowAt(e.OriginalSource) is { Path: not null } row) List.SelectedItem = row;
        else e.Handled = true;
    }

    void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && RowAt(e.OriginalSource) is { Path: { } path } && !IsDemo) Shell.Select(path);
    }

    void Reveal_Click(object sender, RoutedEventArgs e) { if (SelectedPath is { } p && !IsDemo) Shell.Select(p); }

    void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedPath is not { } p) return;
        try { Clipboard.SetText(p); (Window.GetWindow(this)?.DataContext as MainVM)?.ShowToast(S.PathCopied); }
        catch { /* another app is holding the clipboard */ }
    }

    void Path_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is ToolsVM { Selected: { IsBusy: false } tool }) tool.RunCommand.Execute(null);
    }
}
