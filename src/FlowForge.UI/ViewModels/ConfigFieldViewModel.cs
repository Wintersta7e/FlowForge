using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlowForge.Core.Nodes.Base;
using FlowForge.UI.Services;
using FlowForge.UI.UndoRedo;
using FlowForge.UI.UndoRedo.Commands;

namespace FlowForge.UI.ViewModels;

public partial class ConfigFieldViewModel : ViewModelBase
{
    private readonly IDictionary<string, JsonElement> _configDictionary;
    private readonly IDialogService _dialogService;
    private readonly Action<IUndoableCommand>? _onConfigChanged;
    private readonly ConfigField _field;

    // Set while the box is put back to what the pipeline holds, which is not an edit.
    private bool _showing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Choice))]
    [NotifyPropertyChangedFor(nameof(OffListNote))]
    [NotifyPropertyChangedFor(nameof(IsOffList))]
    private string? _value;

    // Set while the box holds text the config refused; the editor shows it in the error style.
    [ObservableProperty]
    private bool _hasError;

    // While HasError, says what the field takes and what the pipeline still holds; the editor shows it under the box.
    [ObservableProperty]
    private string? _errorText;

    public string Key { get; }
    public string Label { get; }
    public ConfigFieldType FieldType { get; }
    public bool IsRequired { get; }
    public string? Placeholder { get; }
    public IReadOnlyList<string>? Options { get; }
    public string? DefaultValue { get; }
    public string? Tooltip { get; }

    /// <summary>The setting as rows to fill in; null when it is not a list of conditions, and then <see cref="Value"/> is what the box holds.</summary>
    public FilterFormViewModel? Form { get; }

    /// <summary>The option a list box shows as chosen; null when the value is not on the list.</summary>
    public string? Choice
    {
        get => SelectText.OptionFor(_field, Value);
        set
        {
            // The box also reports what it was just shown, and "nothing" for a value it does not list. Neither is an edit.
            if (value is not null && !string.Equals(value, Choice, StringComparison.Ordinal))
            {
                Value = value;
            }
        }
    }

    /// <summary>What a list box shows for a value that is not on its list; null when there is no such value.</summary>
    public string? OffListNote => SelectText.OffListNote(_field, Value);

    public bool IsOffList => OffListNote is not null;

    public ConfigFieldViewModel(
        ConfigField field,
        IDictionary<string, JsonElement> configDictionary,
        IDialogService dialogService,
        Action<IUndoableCommand>? onConfigChanged = null)
    {
        _configDictionary = configDictionary;
        _dialogService = dialogService;
        _onConfigChanged = onConfigChanged;
        _field = field;
        Key = field.Key;
        Label = field.Label;
        FieldType = field.Type;
        IsRequired = field.Required;
        Placeholder = field.Placeholder;
        Options = field.Options;
        DefaultValue = field.DefaultValue;
        Tooltip = field.Description;

        _value = HeldText();
        Form = field.Type == ConfigFieldType.Conditions ? FilterFormViewModel.For(field, configDictionary, onConfigChanged) : null;
    }

    /// <summary>Puts text the pipeline never took back to what the pipeline holds. The box stays, and so does its focus.</summary>
    internal void DropRefusedText()
    {
        if (!HasError)
        {
            return;
        }

        _showing = true;
        Value = HeldText();
        _showing = false;
        ErrorText = null;
        HasError = false;
    }

    private string? HeldText()
    {
        // A null in the file means "not set", to the steps as well.
        if (_configDictionary.TryGetValue(Key, out JsonElement element) && element.ValueKind != JsonValueKind.Null)
        {
            return SettingText.Show(FieldType, element);
        }

        return FieldType == ConfigFieldType.Bool && bool.TryParse(DefaultValue, out bool standard)
            ? standard ? "True" : "False"
            : DefaultValue;
    }

    // The path fields' "..." button. A chosen path goes through Value, so it is one undoable
    // change like typing it; a closed dialog leaves the field as it was.
    [RelayCommand]
    private async Task BrowseAsync()
    {
        string? path = FieldType == ConfigFieldType.FolderPath
            ? await _dialogService.OpenFolderAsync(Label)
            : await _dialogService.OpenFileAsync(Label, "All Files|*.*");
        if (path is not null)
        {
            Value = path;
        }
    }

    partial void OnValueChanged(string? value)
    {
        if (_showing)
        {
            return;
        }

        if (!SettingText.TryRead(FieldType, value, out JsonElement? setting))
        {
            if (FieldType is ConfigFieldType.Int or ConfigFieldType.Conditions)
            {
                ErrorText = SettingText.Refused(FieldType, _configDictionary, Key);
            }

            HasError = true;
            return;
        }

        HasError = false;
        ErrorText = null;
        bool keyExisted = _configDictionary.TryGetValue(Key, out JsonElement oldElement);
        if (setting is { } newElement)
        {
            // Refused text taken back again: the pipeline has held this value all along.
            if (keyExisted && JsonElement.DeepEquals(oldElement, newElement))
            {
                return;
            }

            _configDictionary[Key] = newElement;
            _onConfigChanged?.Invoke(new ChangeConfigCommand(
                _configDictionary, Key, oldElement, newElement, keyExisted,
                $"Change {Label}"));
        }
        else if (keyExisted)
        {
            _configDictionary.Remove(Key);
            _onConfigChanged?.Invoke(new ChangeConfigCommand(
                _configDictionary, Key, oldElement, default, keyExisted,
                $"Clear {Label}"));
        }
    }
}
