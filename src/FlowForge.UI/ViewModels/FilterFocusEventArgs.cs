using System;

namespace FlowForge.UI.ViewModels;

/// <summary>Where the Filter's form wants the keyboard focus; no row means the button that adds one.</summary>
public sealed class FilterFocusEventArgs(FilterRowViewModel? row) : EventArgs
{
    public FilterRowViewModel? Row { get; } = row;
}
