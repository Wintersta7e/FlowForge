using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FlowForge.UI.ViewModels;

namespace FlowForge.UI.Views;

public partial class JobPageView : UserControl
{
    private JobPageViewModel? _page;

    public JobPageView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_page is not null)
        {
            _page.FocusRequested -= OnFocusRequested;
        }

        _page = (DataContext as MainWindowViewModel)?.JobPage;
        if (_page is not null)
        {
            _page.FocusRequested += OnFocusRequested;
        }
    }

    // Posted: the button that asked for the run takes the focus back when its click ends.
    private void OnFocusRequested(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
        this.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(box => box.Classes.Contains("answer") && box.IsEffectivelyVisible && ReferenceEquals(box.DataContext, _page?.FirstProblem))
            ?.Focus(NavigationMethod.Tab));
}
