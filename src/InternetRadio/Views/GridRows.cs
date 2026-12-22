using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace InternetRadio.Views;

/// <summary>What the mouse is on in a list.</summary>
public static class GridRows
{
    /// <summary>A click in a list (the event's sender) was on one of its rows, not a heading, the scroll bar or empty space.</summary>
    public static bool IsOnRow(object list, MouseButtonEventArgs e) =>
        list is DataGrid grid && e.OriginalSource is DependencyObject source &&
        ItemsControl.ContainerFromElement(grid, source) is DataGridRow;
}
