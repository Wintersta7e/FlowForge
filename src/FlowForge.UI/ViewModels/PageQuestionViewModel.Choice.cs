using System;
using System.Linq;
using FlowForge.Core.Nodes.Base;

namespace FlowForge.UI.ViewModels;

/// <content>What the list box of a question shows, which may be a value that is not on its list.</content>
public sealed partial class PageQuestionViewModel
{
    /// <summary>The option the list box shows as chosen; null when the answer is not on the list.</summary>
    public string? Choice
    {
        get => SelectText.OptionFor(ChoiceField, Text);
        set
        {
            // The box also reports what it was just shown, and "nothing" for a value it does not list. Neither is an answer.
            if (value is not null && !string.Equals(value, Choice, StringComparison.Ordinal))
            {
                Text = value;
            }
        }
    }

    /// <summary>What the list box shows for an answer that is not on its list; null when there is no such answer.</summary>
    public string? OffListNote => SelectText.OffListNote(ChoiceField, Text);

    public bool IsOffList => OffListNote is not null;

    public string? ChoicePlaceholder => OffListNote ?? Placeholder;

    private ConfigField? ChoiceField => _question.Targets.Select(FieldOf).FirstOrDefault(found => found is not null);

    partial void OnTextChanged(string? oldValue, string? newValue)
    {
        OnPropertyChanged(nameof(Choice));
        OnPropertyChanged(nameof(OffListNote));
        OnPropertyChanged(nameof(IsOffList));
        OnPropertyChanged(nameof(ChoicePlaceholder));
    }

    partial void OnIsSetSeparatelyChanged(bool value) => OnPropertyChanged(nameof(ChoicePlaceholder));
}
