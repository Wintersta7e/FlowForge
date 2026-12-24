using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FlowForge.UI.ViewModels;

namespace FlowForge.UI.Views;

public partial class FilterFormView : UserControl
{
    private FilterFormViewModel? _form;

    public FilterFormView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        _form?.FocusRequested -= OnFocusRequested;

        _form = DataContext as FilterFormViewModel;
        _form?.FocusRequested += OnFocusRequested;
    }

    // Posted: a new row is laid out first, and a removed one has taken its focus with it.
    private void OnFocusRequested(object? sender, FilterFocusEventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        Control? target = e.Row is null ? AddButton : RowList.ContainerFromItem(e.Row)?.FindDescendantOfType<ComboBox>();
        target?.Focus(NavigationMethod.Tab);
    }, DispatcherPriority.Background);
}
