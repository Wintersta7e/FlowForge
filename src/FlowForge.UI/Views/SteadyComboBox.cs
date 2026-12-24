using System;
using Avalonia.Controls;
using Avalonia.Input;

namespace FlowForge.UI.Views;

/// <summary>
/// A list box for a scrolling panel: while it is closed, the wheel scrolls the panel. The standard one picks the next
/// entry when it has the focus, which changes a setting nobody meant to touch.
/// </summary>
public sealed class SteadyComboBox : ComboBox
{
    protected override Type StyleKeyOverride => typeof(ComboBox);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (IsDropDownOpen)
        {
            base.OnPointerWheelChanged(e);
        }
    }
}
