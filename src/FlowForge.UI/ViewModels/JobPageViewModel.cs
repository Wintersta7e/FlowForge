using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using FlowForge.Core.Execution;
using FlowForge.Core.Pipeline;
using FlowForge.UI.Services;

namespace FlowForge.UI.ViewModels;

/// <summary>
/// The simple page a job opens on: its questions, and what a run would write and do to the originals. Everything on
/// it but the text being typed is read from the pipeline each time the pipeline changes.
/// </summary>
public sealed partial class JobPageViewModel : ViewModelBase
{
    private const string AboutDryRun = "DRY RUN lists the files first and writes nothing.";

    private readonly EditorViewModel _editor;
    private readonly NodeRegistry _registry;
    private readonly IDialogService _dialogs;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<PageRowViewModel> _rows = [];

    [ObservableProperty]
    private IReadOnlyList<WrittenFolderViewModel> _writtenFolders = [];

    [ObservableProperty]
    private string _note = AboutDryRun;

    /// <summary>True while a run is going: its answers cannot change under it.</summary>
    [ObservableProperty]
    private bool _isLocked;

    public JobPageViewModel(EditorViewModel editor, NodeRegistry registry, IDialogService dialogs)
    {
        _editor = editor;
        _registry = registry;
        _dialogs = dialogs;
        _editor.PropertyChanged += OnEditorPropertyChanged;
        _editor.UndoRedo.StateChanged += (_, _) => Refresh();
        ShowPage();
    }

    /// <summary>Raised when a refused run points at a question: <see cref="FirstProblem"/> wants the keyboard focus.</summary>
    public event EventHandler? FocusRequested;

    public IReadOnlyList<PageQuestionViewModel> Questions { get; private set; } = [];

    public PageQuestionViewModel? FirstProblem => Questions.FirstOrDefault(question => question.HasProblem);

    /// <summary>What was typed but could not go into the pipeline, one line per question.</summary>
    public IReadOnlyList<string> UnreadAnswers() => Questions
        .Where(question => question.UnreadText is not null)
        .Select(question => $"{question.Label}: {question.UnreadText}")
        .ToList();

    /// <summary>One line per refusal: the question it belongs to and what to answer, or the station's own words when no question can be answered for it.</summary>
    public IEnumerable<string> InItsWords(IReadOnlyList<GraphIssue> refusals) => refusals.Select(refusal => Questions
        .Where(question => question.CanAnswer)
        .Select(question => question.ReasonIn([refusal]) is { } reason ? $"{question.Label}: {reason}" : null)
        .FirstOrDefault(line => line is not null) ?? refusal.Message);

    /// <summary>Marks the questions a refused run is about; false when none of them can be answered here.</summary>
    public bool ShowRefusals(IReadOnlyList<GraphIssue> refusals)
    {
        foreach (PageQuestionViewModel question in Questions)
        {
            question.Refusal = question.CanAnswer ? question.ReasonIn(refusals) : null;
        }

        if (FirstProblem is null)
        {
            return false;
        }

        FocusRequested?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Puts every box back to what the pipeline holds, for leaving the page.</summary>
    public void DropUnreadAnswers()
    {
        foreach (PageQuestionViewModel question in Questions)
        {
            question.DropUnreadText();
        }
    }

    partial void OnIsLockedChanged(bool value)
    {
        foreach (PageQuestionViewModel question in Questions)
        {
            question.IsLocked = value;
        }
    }

    private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(EditorViewModel.Page), StringComparison.Ordinal))
        {
            ShowPage();
        }
    }

    private void ShowPage()
    {
        PipelinePage? page = _editor.Page;
        Title = page?.Title ?? string.Empty;
        Description = page?.Description ?? string.Empty;
        Questions = page?.Questions
            .Select(question => new PageQuestionViewModel(question, _editor, _registry, _dialogs) { IsLocked = IsLocked })
            .ToList() ?? [];
        Rows = InRows(Questions);
        Refresh();
    }

    private void Refresh()
    {
        if (_editor.Page is null)
        {
            return;
        }

        IReadOnlyList<GraphIssue> refusals = _editor.SettingRefusals();
        foreach (PageQuestionViewModel question in Questions)
        {
            question.Refresh();

            // A mark set by a refused run goes once its reason has gone; no mark comes before a run was tried.
            if (question.Refusal is not null)
            {
                question.Refusal = question.ReasonIn(refusals);
            }
        }

        PipelineGraph graph = _editor.BuildGraph();
        IReadOnlyList<WrittenFolderViewModel> folders = OutputForecast.Of(graph, _registry);
        if (!folders.SequenceEqual(WrittenFolders))
        {
            WrittenFolders = folders;
        }

        Note = $"{AboutDryRun} {OutputForecast.FateOfOriginals(graph)}";
    }

    private static List<PageRowViewModel> InRows(IReadOnlyList<PageQuestionViewModel> questions)
    {
        var rows = new List<PageRowViewModel>();
        for (int i = 0; i < questions.Count; i++)
        {
            if (!questions[i].IsNumber)
            {
                rows.Add(new PageRowViewModel([questions[i]], 1));
            }
            else if (i + 1 < questions.Count && questions[i + 1].IsNumber)
            {
                rows.Add(new PageRowViewModel([questions[i], questions[i + 1]], 2));
                i++;
            }
            else
            {
                rows.Add(new PageRowViewModel([questions[i]], 2));
            }
        }

        return rows;
    }
}
