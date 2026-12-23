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

    [ObservableProperty]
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

    public ConfigFieldViewModel(
        ConfigField field,
        IDictionary<string, JsonElement> configDictionary,
        IDialogService dialogService,
        Action<IUndoableCommand>? onConfigChanged = null)
    {
        _configDictionary = configDictionary;
        _dialogService = dialogService;
        _onConfigChanged = onConfigChanged;
        Key = field.Key;
        Label = field.Label;
        FieldType = field.Type;
        IsRequired = field.Required;
        Placeholder = field.Placeholder;
        Options = field.Options;
        DefaultValue = field.DefaultValue;
        Tooltip = field.Description;

        if (_configDictionary.TryGetValue(Key, out JsonElement element))
        {
            _value = SettingText.Show(element);
        }
        else if (FieldType == ConfigFieldType.Bool && DefaultValue is not null
                 && bool.TryParse(DefaultValue, out bool defaultBool))
        {
            _value = defaultBool ? "True" : "False";
        }
        else
        {
            _value = DefaultValue;
        }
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
        if (!SettingText.TryRead(FieldType, value, out JsonElement? setting))
        {
            if (FieldType == ConfigFieldType.Int)
            {
                ErrorText = SettingText.NotANumber(_configDictionary, Key);
            }

            HasError = true;
            return;
        }

        HasError = false;
        ErrorText = null;
        bool keyExisted = _configDictionary.TryGetValue(Key, out JsonElement oldElement);
        if (setting is { } newElement)
        {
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
