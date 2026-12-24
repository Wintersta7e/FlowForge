using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Nodes.Transforms;
using FlowForge.UI.UndoRedo;
using FlowForge.UI.UndoRedo.Commands;

namespace FlowForge.UI.ViewModels;

/// <summary>
/// The Filter's conditions as rows. The pipeline holds every edit at once, a wrong value included: it is shown as typed
/// and stops a run. Until something is edited, the setting stays exactly as the file has it.
/// </summary>
public sealed partial class FilterFormViewModel : ViewModelBase
{
    private readonly string _key;
    private readonly IDictionary<string, JsonElement> _config;
    private readonly Action<IUndoableCommand>? _onChanged;

    /// <summary>Why a form without rows stops a run; null when it does not.</summary>
    [ObservableProperty]
    private string? _problem;

    private FilterFormViewModel(string key, IDictionary<string, JsonElement> config, Action<IUndoableCommand>? onChanged, IEnumerable<JsonElement> conditions)
    {
        _key = key;
        _config = config;
        _onChanged = onChanged;
        Rows = new(conditions.Select((condition, i) => new FilterRowViewModel(this, condition, i + 1)));
        CheckAgain();
    }

    /// <summary>Asks for the keyboard focus on a row, or on the button that adds one when there is no row.</summary>
    public event EventHandler<FilterFocusEventArgs>? FocusRequested;

    public ObservableCollection<FilterRowViewModel> Rows { get; }

    public bool HasRows => Rows.Count > 0;

    /// <summary>The form for a setting that is missing or a list of conditions; null for anything else, which has no rows to show.</summary>
    internal static FilterFormViewModel? For(ConfigField field, IDictionary<string, JsonElement> config, Action<IUndoableCommand>? onChanged)
    {
        if (!config.TryGetValue(field.Key, out JsonElement held) || held.ValueKind == JsonValueKind.Null)
        {
            return new FilterFormViewModel(field.Key, config, onChanged, []);
        }

        return FilterNode.TryReadConditions(config, out JsonElement list) && list.EnumerateArray().All(entry => entry.ValueKind == JsonValueKind.Object)
            ? new FilterFormViewModel(field.Key, config, onChanged, list.EnumerateArray())
            : null;
    }

    internal void CheckAgain() => Problem = FilterNode.NeedsCondition(_config) ? "Add a condition, or choose \"all\"." : null;

    internal void Remove(FilterRowViewModel row)
    {
        int index = Rows.IndexOf(row);
        Rows.RemoveAt(index);
        RowsChanged();
        Store("Remove a condition", new object());
        FocusRequested?.Invoke(this, new FilterFocusEventArgs(HasRows ? Rows[Math.Min(index, Rows.Count - 1)] : null));
    }

    /// <summary>Writes the rows into the pipeline as one step; steps with the same <paramref name="part"/> are joined.</summary>
    internal void Store(string description, object part)
    {
        bool existed = _config.TryGetValue(_key, out JsonElement before);
        JsonElement after = JsonSerializer.SerializeToElement(Rows.Select(row => row.Condition));
        _config[_key] = after;
        CheckAgain();
        _onChanged?.Invoke(new ChangeConfigCommand(_config, _key, before, after, existed, description, part));
    }

    [RelayCommand]
    private void Add()
    {
        FilterField first = FilterNode.Fields[0];
        var row = new FilterRowViewModel(
            this,
            JsonSerializer.SerializeToElement(new { field = first.Key, @operator = first.Operators[0], value = string.Empty }),
            Rows.Count + 1);
        Rows.Add(row);
        RowsChanged();
        Store("Add a condition", new object());
        FocusRequested?.Invoke(this, new FilterFocusEventArgs(row));
    }

    private void RowsChanged()
    {
        for (int i = 0; i < Rows.Count; i++)
        {
            Rows[i].Number = i + 1;
        }

        OnPropertyChanged(nameof(HasRows));
    }
}
