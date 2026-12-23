using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlowForge.Core.Execution;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using FlowForge.UI.Services;
using FlowForge.UI.UndoRedo;
using FlowForge.UI.UndoRedo.Commands;

namespace FlowForge.UI.ViewModels;

/// <summary>
/// One question of a job's page. It holds no answer of its own: the answer is read from the stations it names and
/// written back to all of them as one undo step. Only the text being typed lives here.
/// </summary>
public sealed partial class PageQuestionViewModel : ViewModelBase
{
    private readonly PageQuestion _question;
    private readonly EditorViewModel _editor;
    private readonly NodeRegistry _registry;
    private readonly IDialogService _dialogs;
    private readonly ConfigFieldType _type;

    // The settings the text on show belongs to; while they stay, the box is left as it was typed.
    private string? _shownFor;
    private bool _showing;

    [ObservableProperty]
    private string? _text;

    /// <summary>The stations hold different answers. The page shows that and changes none of them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAnswer))]
    [NotifyPropertyChangedFor(nameof(Placeholder))]
    private bool _isSetSeparately;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAnswer))]
    private bool _isLocked;

    /// <summary>Why the text in the box is not in the pipeline; null when it is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Problem))]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    private string? _unreadText;

    /// <summary>Why the last run was refused, when this question's answer is the reason.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Problem))]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    private string? _refusal;

    public PageQuestionViewModel(PageQuestion question, EditorViewModel editor, NodeRegistry registry, IDialogService dialogs)
    {
        _question = question;
        _editor = editor;
        _registry = registry;
        _dialogs = dialogs;
        ConfigField? field = question.Targets.Select(FieldOf).FirstOrDefault(f => f is not null);
        _type = field?.Type ?? ConfigFieldType.String;
        Options = field?.Options;
        Refresh();
    }

    public string Label => _question.Label;

    public string? Help => _question.Help;

    public IReadOnlyList<string>? Options { get; }

    public bool IsFolder => _type == ConfigFieldType.FolderPath;

    public bool CanBrowse => _type is ConfigFieldType.FolderPath or ConfigFieldType.FilePath;

    public bool IsNumber => _type == ConfigFieldType.Int;

    public bool IsChoice => _type == ConfigFieldType.Select;

    public bool IsYesNo => _type == ConfigFieldType.Bool;

    public bool IsWideText => !IsNumber && !IsChoice && !IsYesNo;

    public bool HasHelpBeside => Help is not null && !IsWideText;

    public bool HasHelpBelow => Help is not null && IsWideText;

    public string BrowseName => $"Browse: {Label}";

    public bool CanAnswer => !IsLocked && !IsSetSeparately;

    public string? Placeholder => IsSetSeparately ? "set separately in the steps" : null;

    public string? Problem => UnreadText ?? Refusal;

    public bool HasProblem => Problem is not null;

    /// <summary>The first of <paramref name="refusals"/> this question's answer is the reason for, in the page's plain words; null when there is none.</summary>
    internal string? ReasonIn(IReadOnlyList<GraphIssue> refusals)
    {
        if (refusals.FirstOrDefault(IsAbout) is not { } refusal)
        {
            return null;
        }

        PageTarget refused = _question.Targets.First(target => target.Node == refusal.NodeId);
        return PageRefusal.For(refusal.TypeKey ?? string.Empty, FieldOf(refused), string.IsNullOrWhiteSpace(ShownText(refused)));
    }

    // Whether the refusal is about a setting this question asks for.
    private bool IsAbout(GraphIssue refusal)
    {
        var targets = _question.Targets.Where(target => target.Node == refusal.NodeId).ToList();
        if (targets.Count == 0)
        {
            return false;
        }

        // A node names the setting it refuses, or quotes the part of it that it could not read.
        string[] words = refusal.Message.Split([' ', '\'', '.', ',', ':', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
        if (targets.Exists(target => words.Contains(target.Key, StringComparer.Ordinal)))
        {
            return true;
        }

        string[] quoted = refusal.Message.Split('\'');
        return quoted.Length > 2 && quoted[1].Length > 0
            && targets.Exists(target => ShownText(target)?.Contains(quoted[1], StringComparison.Ordinal) == true);
    }

    /// <summary>Shows what the stations hold now, unless the box already stands for exactly that.</summary>
    internal void Refresh()
    {
        string settings = CurrentSettings();
        if (!string.Equals(settings, _shownFor, StringComparison.Ordinal))
        {
            ShowSettings(settings);
        }
    }

    /// <summary>Puts text the pipeline never took back to what the pipeline holds.</summary>
    internal void DropUnreadText()
    {
        if (UnreadText is not null)
        {
            ShowSettings(CurrentSettings());
        }
    }

    private void ShowSettings(string settings)
    {
        _shownFor = settings;
        var answers = _question.Targets.Select(AnswerIn).ToList();
        bool agree = answers.TrueForAll(answer => answer is not null && string.Equals(Bare(answer), Bare(answers[0]), StringComparison.Ordinal));
        _showing = true;
        try
        {
            IsSetSeparately = !agree;
            Text = agree ? answers[0] : string.Empty;
            UnreadText = null;
        }
        finally
        {
            _showing = false;
        }
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        string? path = IsFolder
            ? await _dialogs.OpenFolderAsync(Label)
            : await _dialogs.OpenFileAsync(Label, "All Files|*.*");

        // Not every system's dialog keeps the window behind it from starting a run.
        if (path is not null && CanAnswer)
        {
            Text = path;
        }
    }

    partial void OnTextChanged(string? value)
    {
        // A list box reports no choice while it is being filled.
        if (_showing || !CanAnswer || (IsChoice && value is null))
        {
            return;
        }

        if (!SettingText.TryRead(_type, value, out JsonElement? answer))
        {
            PageTarget first = _question.Targets[0];
            UnreadText = ConfigOf(first) is { } config ? SettingText.RefusedOnPage(_type, config, first.Key) : null;
            return;
        }

        UnreadText = null;
        var changes = new List<IUndoableCommand>();
        bool changed = false;
        foreach (PageTarget target in _question.Targets)
        {
            if (ConfigOf(target) is not { } config)
            {
                continue;
            }

            JsonElement? after = answer is { } element ? For(target, element) : null;
            bool existed = config.TryGetValue(target.Key, out JsonElement before);
            changed |= existed != after.HasValue || (after is { } written && !string.Equals(before.GetRawText(), written.GetRawText(), StringComparison.Ordinal));
            changes.Add(new ChangeConfigCommand(config, target.Key, before, after ?? default, existed, $"Change {Label}"));
        }

        if (!changed)
        {
            return;
        }

        var command = new CompositeCommand(changes, $"Change {Label}");
        command.Execute();
        _shownFor = CurrentSettings();
        _editor.UndoRedo.PushOrCoalesce(command, last => (last as CompositeCommand)?.TryMerge(command));
        _editor.RaiseGraphChanged();
    }

    // An empty answer stays empty: joined to the subfolder alone it would name a folder beside the program.
    private static JsonElement For(PageTarget target, JsonElement answer)
    {
        if (target.Subfolder is null || answer.ValueKind != JsonValueKind.String)
        {
            return answer;
        }

        string folder = answer.GetString()!;
        return JsonSerializer.SerializeToElement(string.IsNullOrWhiteSpace(folder) ? string.Empty : Path.Combine(folder, target.Subfolder));
    }

    // The answer that would give this setting its value; null when none would.
    private string? AnswerIn(PageTarget target)
    {
        string shown = ShownText(target) ?? string.Empty;
        if (target.Subfolder is not { } subfolder || shown.Length == 0)
        {
            return shown;
        }

        // Either separator: a file made on one system opens on another with its paths as they were.
        int cut = shown.Length - subfolder.Length - 1;
        if (cut < 0 || shown[cut] is not ('/' or '\\') || !shown.EndsWith(subfolder, StringComparison.Ordinal))
        {
            return null;
        }

        string folder = shown[..cut];
        return folder.Length == 0 || folder[^1] == ':' ? shown[..(cut + 1)] : folder;
    }

    private string Bare(string? answer) => IsFolder ? Path.TrimEndingDirectorySeparator(answer ?? string.Empty) : answer ?? string.Empty;

    private string? ShownText(PageTarget target)
    {
        if (ConfigOf(target)?.TryGetValue(target.Key, out JsonElement setting) == true && setting.ValueKind != JsonValueKind.Null)
        {
            return SettingText.Show(_type, setting);
        }

        string? standard = FieldOf(target)?.DefaultValue;
        return IsYesNo && bool.TryParse(standard, out bool yes) ? yes.ToString() : standard;
    }

    private string CurrentSettings() => string.Join('\n', _question.Targets.Select(target =>
        ConfigOf(target) is { } config && config.TryGetValue(target.Key, out JsonElement setting) ? setting.GetRawText() : string.Empty));

    private PipelineNodeViewModel? NodeOf(PageTarget target) => _editor.Nodes.FirstOrDefault(node => node.Id == target.Node);

    private IDictionary<string, JsonElement>? ConfigOf(PageTarget target) => NodeOf(target)?.Config;

    private ConfigField? FieldOf(PageTarget target) => NodeOf(target) is { } node && _registry.IsRegistered(node.TypeKey)
        ? _registry.GetConfigSchema(node.TypeKey).FirstOrDefault(field => string.Equals(field.Key, target.Key, StringComparison.Ordinal))
        : null;
}
