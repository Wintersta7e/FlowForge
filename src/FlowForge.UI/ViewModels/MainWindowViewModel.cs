using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlowForge.Core.Execution;
using FlowForge.Core.Pipeline;
using FlowForge.Core.Pipeline.Templates;
using FlowForge.Core.Settings;
using FlowForge.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FlowForge.UI.ViewModels;

[System.Diagnostics.CodeAnalysis.SuppressMessage("IDisposable", "CA1001", Justification = "The run CancellationTokenSource is disposed at the end of each run; the view model is an app-lifetime singleton and is not IDisposable")]
public partial class MainWindowViewModel : ViewModelBase
{
    private const string DirtyMarker = " *";
    private const string UnnamedFile = "untitled.ffpipe";

    // Together with the splitter above it the panel takes 164 of the window while idle. With results to read it takes
    // 278, but at most 34 % of the window's height, so that a low window still shows what the results are about.
    private const double SplitterHeight = 6;
    private const double IdlePanel = 164;
    private const double ResultsPanel = 278;
    private const double ResultsPanelShare = 0.34;

    private readonly NodeRegistry _registry;
    private readonly IDialogService _dialogService;
    private readonly ILogger<MainWindowViewModel> _logger;
    private readonly AppSettingsManager _settingsManager;
    private readonly IServiceProvider _serviceProvider;
    private readonly TaskCompletionSource _initComplete = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private AppSettings _appSettings = new();
    private string _baseTitle = "FlowForge - Untitled";

    // Set while a history change leaves every inspector value as shown (its own edit, a save).
    private bool _keepInspector;

    // What the dry run on show was made from; null while the log shows no dry run.
    private string? _previewedSetup;

    // Whether the canvas was shown since this pipeline was opened: it is fitted into view the first time only.
    private bool _canvasShown;

    // Set while the app changes the panel's height itself; any other change is the user's.
    private bool _sizingPanel;
    private bool _panelSizedByUser;
    private bool _panelShowsResults;
    private double _windowHeight = double.PositiveInfinity;

    public NodeRegistry Registry => _registry;
    private CancellationTokenSource? _cts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DocumentName))]
    [NotifyPropertyChangedFor(nameof(DocumentFolder))]
    [NotifyPropertyChangedFor(nameof(DocumentToolTip))]
    private string? _currentFilePath;

    /// <summary>
    /// When true, the running visual state (heat pulse, molten liquid, LIVE pills) lights up
    /// without executing any file I/O — used to exercise animations without a real pipeline.
    /// </summary>
    [ObservableProperty]
    private bool _isDemoMode;

    /// <summary>True while the pipeline's page covers the canvas, the library and the inspector.</summary>
    [ObservableProperty]
    private bool _isPageOpen;

    /// <summary>What a pipeline without a file is called: a template has the name of its job.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DocumentName))]
    [NotifyPropertyChangedFor(nameof(DocumentToolTip))]
    private string _unsavedFileName = UnnamedFile;

    /// <summary>The height of the results panel. The splitter writes it too, and a height set there stays.</summary>
    [ObservableProperty]
    private GridLength _panelHeight = new(IdlePanel - SplitterHeight);

    /// <summary>What works differently since the open file was saved; empty for one this version saved, a template or a new pipeline.</summary>
    [ObservableProperty]
    private IReadOnlyList<LoadNoticeViewModel> _loadNotices = [];

    /// <summary>True from the opening of a file with notices until they are dismissed or another pipeline takes its place.</summary>
    [ObservableProperty]
    private bool _isNoticePanelOpen;

    /// <summary>Reads a pipeline file. A test puts a slower one in its place.</summary>
    internal Func<string, Task<PipelineGraph>> ReadFileAsync { get; set; } = path => PipelineSerializer.LoadAsync(path, CancellationToken.None);

    public IReadOnlyList<RecentPipelineItem> RecentPipelineItems { get; private set; } = new List<RecentPipelineItem>();

    public EditorViewModel Editor { get; }
    public NodeLibraryViewModel NodeLibrary { get; }
    public PropertiesViewModel Properties { get; }
    public ExecutionLogViewModel ExecutionLog { get; }
    public JobPageViewModel JobPage { get; }

    /// <summary>Whether the pipeline has a page to go back to.</summary>
    public bool HasPage => Editor.Page is not null;

    public string UndoToolTip => Properties.HasRefusedText ? "Undo typing (Ctrl+Z)" : Editor.UndoRedo.UndoDescription is { } step ? $"Undo {step} (Ctrl+Z)" : "Undo (Ctrl+Z)";
    public string RedoToolTip => Editor.UndoRedo.RedoDescription is { } step ? $"Redo {step} (Ctrl+Y)" : "Redo (Ctrl+Y)";

    /// <summary>True while the pipeline differs from what was last saved, as far as the undo history can tell.</summary>
    public bool IsDirty => !Editor.UndoRedo.IsAtSavePoint;

    /// <summary>The window title, marked while there are unsaved changes.</summary>
    public string Title => IsDirty ? _baseTitle + DirtyMarker : _baseTitle;

    /// <summary>The open file's name, or the one Save would propose for a pipeline never saved.</summary>
    public string DocumentName => CurrentFilePath is { } path ? Path.GetFileName(path) : UnsavedFileName;

    /// <summary>What the toolbar may have to trim: the open file's full path, or the whole name of a pipeline never saved.</summary>
    public string DocumentToolTip => CurrentFilePath ?? DocumentName;

    /// <summary>The name of the folder holding the open file; empty for a pipeline never saved.</summary>
    public string DocumentFolder => Path.GetFileName(Path.GetDirectoryName(CurrentFilePath)) ?? string.Empty;

    /// <summary>The toolbar's version label, from the major version the app was built with.</summary>
    public string VersionLabel { get; } = $"MOLTEN WORKS · V{typeof(MainWindowViewModel).Assembly.GetName().Version!.Major}";

    public MainWindowViewModel(
        ILogger<MainWindowViewModel> logger,
        AppSettingsManager settingsManager,
        NodeRegistry registry,
        EditorViewModel editor,
        IDialogService dialogService,
        IServiceProvider serviceProvider)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(settingsManager);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(serviceProvider);

        _registry = registry;
        _dialogService = dialogService;
        _logger = logger;
        _settingsManager = settingsManager;
        _serviceProvider = serviceProvider;

        Editor = editor;
        NodeLibrary = new NodeLibraryViewModel();
        Properties = new PropertiesViewModel(dialogService);
        Properties.PropertyChanged += OnPropertiesPropertyChanged;
        ExecutionLog = new ExecutionLogViewModel(_registry);
        JobPage = new JobPageViewModel(editor, _registry, dialogService);

        NodeLibrary.Initialize(_registry);

        Editor.PropertyChanged += OnEditorPropertyChanged;
        Editor.UndoRedo.StateChanged += OnUndoRedoStateChanged;
        ExecutionLog.PropertyChanged += OnExecutionLogPropertyChanged;
        Editor.Nodes.CollectionChanged += OnEditorRunningCollectionChanged;
        Editor.Connections.CollectionChanged += OnEditorRunningCollectionChanged;
    }

    private void OnExecutionLogPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (!string.Equals(args.PropertyName, nameof(ExecutionLogViewModel.IsRunning), StringComparison.Ordinal))
        {
            return;
        }

        CancelCommand.NotifyCanExecuteChanged();
        UpdateRunningVisual();
    }

    partial void OnIsDemoModeChanged(bool value)
    {
        ExecutionLog.IsDemo = value;
        UpdateRunningVisual();
    }

    /// <summary>
    /// Push the combined "running" visual state (real pipeline OR demo mode)
    /// to every station + connection so the canvas animations light up.
    /// </summary>
    private void UpdateRunningVisual()
    {
        // May be invoked off the UI thread; ObservableCollection touches must run on the dispatcher.
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(UpdateRunningVisual);
            return;
        }

        bool running = ExecutionLog.IsRunning || IsDemoMode;
        foreach (PipelineNodeViewModel node in Editor.Nodes)
        {
            node.IsRunning = running;
        }

        foreach (PipelineConnectionViewModel connection in Editor.Connections)
        {
            connection.IsRunning = running;
        }

        JobPage.IsLocked = ExecutionLog.IsRunning;
    }

    private void OnEditorRunningCollectionChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        // Reset fires with NewItems == null; re-sync the whole canvas to cover bulk replace.
        if (args.Action == NotifyCollectionChangedAction.Reset)
        {
            UpdateRunningVisual();
            return;
        }

        if (args.NewItems is null)
        {
            return;
        }

        bool running = ExecutionLog.IsRunning || IsDemoMode;
        if (!running)
        {
            return;
        }

        foreach (object? item in args.NewItems)
        {
            switch (item)
            {
                case PipelineNodeViewModel node:
                    node.IsRunning = true;
                    break;
                case PipelineConnectionViewModel connection:
                    connection.IsRunning = true;
                    break;
            }
        }
    }

    private void OnEditorPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (string.Equals(args.PropertyName, nameof(EditorViewModel.SelectedNode), StringComparison.Ordinal))
        {
            RefreshPropertiesPanel();
        }
        else if (string.Equals(args.PropertyName, nameof(EditorViewModel.Page), StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(HasPage));
            BackToPageCommand.NotifyCanExecuteChanged();
            IsPageOpen &= HasPage;
        }
    }

    // Text the pipeline never took cannot be seen from the other side, so it waits neither on the page nor in the inspector.
    partial void OnIsPageOpenChanged(bool value)
    {
        if (value)
        {
            Properties.DropRefusedText();
        }
        else
        {
            JobPage.DropUnreadAnswers();
        }
    }

    private void OnPropertiesPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (string.Equals(args.PropertyName, nameof(PropertiesViewModel.HasRefusedText), StringComparison.Ordinal))
        {
            UndoCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(UndoToolTip));
        }
    }

    partial void OnPanelHeightChanged(GridLength value) => _panelSizedByUser |= !_sizingPanel;

    /// <summary>Tells how high the window is; a panel the user has not sized keeps its share of it.</summary>
    internal void FitPanelTo(double windowHeight)
    {
        _windowHeight = windowHeight;
        SizePanel(_panelShowsResults);
    }

    private void SizePanel(bool forResults)
    {
        _panelShowsResults = forResults;
        if (_panelSizedByUser)
        {
            return;
        }

        double height = forResults
            ? Math.Max(IdlePanel, Math.Min(ResultsPanel, Math.Floor(_windowHeight * ResultsPanelShare)))
            : IdlePanel;
        _sizingPanel = true;
        PanelHeight = new GridLength(height - SplitterHeight);
        _sizingPanel = false;
    }

    [RelayCommand]
    private void EditSteps()
    {
        IsPageOpen = false;
        ShowWholePipelineOnce();
    }

    // Posted: the canvas has no size before the window has laid it out.
    private void ShowWholePipelineOnce()
    {
        if (!_canvasShown)
        {
            Dispatcher.UIThread.Post(FitFirstTime, DispatcherPriority.Background);
        }
    }

    // Back on the page before the canvas was laid out, there is nothing to fit yet; the next time counts as the first.
    private void FitFirstTime()
    {
        if (!IsPageOpen && !_canvasShown && Editor.HasNodes)
        {
            _canvasShown = true;
            Editor.RequestFitToScreen();
        }
    }

    [RelayCommand]
    private void DismissNotices() => IsNoticePanelOpen = false;

    [RelayCommand(CanExecute = nameof(HasPage))]
    private void BackToPage() => IsPageOpen = true;

    // After another pipeline took the place of the one before: its results are gone, and it shows its page if it has one.
    private void ShowReplacedPipeline(IReadOnlyList<LoadNoticeViewModel>? notices = null)
    {
        LoadNotices = notices ?? [];
        IsNoticePanelOpen = LoadNotices.Count > 0;
        _previewedSetup = null;
        ExecutionLog.Clear();
        _canvasShown = false;
        IsPageOpen = HasPage;
        SizePanel(forResults: false);
        if (!HasPage)
        {
            ShowWholePipelineOnce();
        }
    }

    private void OnUndoRedoStateChanged(object? sender, EventArgs e)
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(UndoToolTip));
        OnPropertyChanged(nameof(RedoToolTip));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(Title));
        ShowWhetherPreviewIsCurrent();

        // Undo and redo change values the inspector shows, so it is rebuilt; its own edits and a
        // save change none, and a rebuild would replace the focused editor and drop the keyboard
        // focus, sending the next Delete to the canvas. Deferred until the dispatcher is idle:
        // this fires synchronously from a binding setter, with the edited control still on the stack.
        if (!_keepInspector)
        {
            Dispatcher.UIThread.Post(RefreshPropertiesPanel);
        }
    }

    // Every change of the pipeline passes through the history. Undoing one makes the preview current again.
    private void ShowWhetherPreviewIsCurrent()
    {
        if (_previewedSetup is not null)
        {
            ExecutionLog.IsPreviewOutOfDate = !string.Equals(_previewedSetup, SetupOf(Editor.BuildGraph()), StringComparison.Ordinal);
        }
    }

    // All that decides what a run does: the stations, their settings and the pipes, but not where stations stand.
    private static string SetupOf(PipelineGraph graph)
    {
        IEnumerable<string> stations = graph.Nodes.Select(node => $"{node.Id} {node.TypeKey} {SettingText.Of(node.Config)}");
        return string.Join('\n', stations.Concat(graph.Connections.Select(pipe => $"{pipe.FromNode} {pipe.ToNode}")));
    }

    // Replacing the pipeline during a run would take away the canvas it runs on, so the command waits; the log says why.
    private bool RefuseDuringRun(string command)
    {
        if (!ExecutionLog.IsRunning)
        {
            return false;
        }

        ExecutionLog.Refusal = $"{command} has to wait: a run is going. Press Esc to stop it.";
        return true;
    }

    // Runs a history change that leaves the inspector's fields in place.
    private void KeepingInspector(Action historyChange)
    {
        _keepInspector = true;
        try
        {
            historyChange();
        }
        finally
        {
            _keepInspector = false;
        }
    }

    private void RefreshPropertiesPanel()
    {
        // PushExecuted: the MVVM binding has already mutated the config dictionary; PushOrCoalesce
        // merges repeated keystrokes on the same field into one undo entry that restores the value
        // from before the first.
        Properties.LoadNode(Editor.SelectedNode, _registry, cmd =>
        {
            KeepingInspector(() =>
            {
                if (cmd is UndoRedo.Commands.ChangeConfigCommand configCmd)
                {
                    Editor.UndoRedo.PushOrCoalesce(cmd, prev => (prev as UndoRedo.Commands.ChangeConfigCommand)?.TryMerge(configCmd));
                }
                else
                {
                    Editor.UndoRedo.PushExecuted(cmd);
                }
            });

            Editor.RaiseGraphChanged();
        });
    }

    public async Task InitializeAsync()
    {
        try
        {
            _appSettings = await _settingsManager.LoadAsync();
            RefreshRecentPipelines();
        }
        finally
        {
            _initComplete.TrySetResult();
        }
    }

    private void RefreshRecentPipelines()
    {
        RecentPipelineItems = _appSettings.RecentPipelines
            .Where(p => p.EndsWith(".ffpipe", StringComparison.OrdinalIgnoreCase) && File.Exists(p))
            .Select(p => new RecentPipelineItem(Path.GetFileName(p), p))
            .ToList();
        OnPropertyChanged(nameof(RecentPipelineItems));
    }

    private static void RemoveRecentPipeline(IList<string> list, string path)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (string.Equals(list[i], path, StringComparison.OrdinalIgnoreCase))
            {
                list.RemoveAt(i);
            }
        }
    }

    private async Task TrackRecentPipelineAsync(string path)
    {
        await _initComplete.Task;

        if (!path.EndsWith(".ffpipe", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _appSettings.AddRecentPipeline(path);
        RefreshRecentPipelines();
        await _settingsManager.SaveAsync(_appSettings);
    }

    // Reads the file and puts it on the canvas, unless a run started meanwhile; throws what reading it throws.
    private async Task ShowFileAsync(string path)
    {
        PipelineGraph graph = await ReadFileAsync(path);

        // A slow drive leaves time to start a run, and its pipeline and results stay.
        if (RefuseDuringRun("Open"))
        {
            return;
        }

        IReadOnlyList<LoadNoticeViewModel> notices = LoadNoticeViewModel.From(graph.LoadNotices, _registry);
        LayOutStackedNodes(graph);
        int droppedConnections = Editor.LoadGraph(graph, _registry);
        ShowReplacedPipeline(notices);
        CurrentFilePath = path;
        SetTitle($"FlowForge - {Path.GetFileNameWithoutExtension(path)}");

        // The file still says what it said to the older version, so what is on show is not saved yet.
        if (notices.Count == 0)
        {
            Editor.UndoRedo.MarkSavePoint();
        }

        await TrackRecentPipelineAsync(path);

        if (droppedConnections > 0)
        {
            ExecutionLog.Summary = $"Loaded with {droppedConnections} dropped connection(s).";
        }
    }

    // A pipeline written without places has every station on one spot: they get a row of their own.
    // Any other arrangement is someone's, and stays.
    private static void LayOutStackedNodes(PipelineGraph graph)
    {
        if (graph.Nodes.Select(node => node.Position).Distinct().Count() != 1 || graph.Nodes.Count < 2)
        {
            return;
        }

        for (int i = 0; i < graph.Nodes.Count; i++)
        {
            graph.Nodes[i].Position = new CanvasPosition(100 + (i * 250), 200);
        }
    }

    [RelayCommand]
    private async Task OpenRecentAsync(string path)
    {
        if (!await MayReplaceAsync("Open"))
        {
            return;
        }

        try
        {
            await ShowFileAsync(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            RemoveRecentPipeline(_appSettings.RecentPipelines, path);
            RefreshRecentPipelines();
            await _settingsManager.SaveAsync(_appSettings);
            ExecutionLog.Summary = $"File not found: {Path.GetFileName(path)}";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to load pipeline from {Path}", path);
            ExecutionLog.Summary = $"Failed to open: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ClearRecentAsync()
    {
        _appSettings.ClearRecentPipelines();
        RefreshRecentPipelines();
        await _settingsManager.SaveAsync(_appSettings);
    }

    [RelayCommand]
    private async Task NewAsync()
    {
        if (!await MayReplaceAsync("New"))
        {
            return;
        }

        Editor.ClearAll();
        CurrentFilePath = null;
        UnsavedFileName = UnnamedFile;
        SetTitle("FlowForge - Untitled");
        Editor.UndoRedo.MarkSavePoint();
        ShowReplacedPipeline();
    }

    [RelayCommand]
    private async Task OpenAsync()
    {
        if (!await MayReplaceAsync("Open"))
        {
            return;
        }

        string? path = await _dialogService.OpenFileAsync(
            "Open Pipeline",
            "Pipeline Files|*.ffpipe|All Files|*.*");

        // Not every system's file dialog keeps the window behind it from starting a run.
        if (path is null || RefuseDuringRun("Open"))
        {
            return;
        }

        try
        {
            await ShowFileAsync(path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to load pipeline from {Path}", path);
            ExecutionLog.Summary = $"Failed to open: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        await SaveDocumentAsync(choosePath: false);
    }

    [RelayCommand]
    private async Task SaveAsAsync()
    {
        await SaveDocumentAsync(choosePath: true);
    }

    /// <summary>
    /// Asks whether to keep unsaved changes before closing the window. True when it may close.
    /// </summary>
    public Task<bool> ConfirmCloseAsync() => ConfirmDiscardAsync();

    // Asked again after the question about unsaved changes: a run may have started while it was open.
    private async Task<bool> MayReplaceAsync(string command) =>
        !RefuseDuringRun(command) && await ConfirmDiscardAsync() && !RefuseDuringRun(command);

    // Runs before anything that would replace the pipeline. True when the caller may go on:
    // nothing was unsaved, the user chose to discard it, or it was saved.
    private async Task<bool> ConfirmDiscardAsync()
    {
        if (!IsDirty)
        {
            return true;
        }

        UnsavedChangesChoice choice = await _dialogService.ConfirmUnsavedChangesAsync(DocumentName);
        return choice switch
        {
            UnsavedChangesChoice.Discard => true,
            UnsavedChangesChoice.Save => await SaveDocumentAsync(choosePath: false),
            _ => false,
        };
    }

    // The one save path. Asks for a file when told to or when the pipeline was never saved;
    // true only when the file was written.
    private async Task<bool> SaveDocumentAsync(bool choosePath)
    {
        string? path = choosePath ? null : CurrentFilePath;
        path ??= await _dialogService.SaveFileAsync(
            "Save Pipeline",
            "Pipeline Files|*.ffpipe",
            DocumentName);

        if (path is null)
        {
            return false;
        }

        try
        {
            PipelineGraph graph = Editor.BuildGraph();
            await PipelineSerializer.SaveAsync(graph, path);
            CurrentFilePath = path;
            SetTitle($"FlowForge - {Path.GetFileNameWithoutExtension(path)}");
            KeepingInspector(Editor.UndoRedo.MarkSavePoint);
            await TrackRecentPipelineAsync(path);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to save pipeline to {Path}", path);
            ExecutionLog.Summary = $"Save failed: {ex.Message}";
            return false;
        }
    }

    private void SetTitle(string title)
    {
        _baseTitle = title;
        OnPropertyChanged(nameof(Title));
    }

    [RelayCommand]
    private async Task RunAsync()
    {
        await ExecutePipelineAsync(dryRun: false);
    }

    [RelayCommand]
    private async Task DryRunAsync()
    {
        await ExecutePipelineAsync(dryRun: true);
    }

    // The dry run once more, this time opening the photos for the date they were taken.
    [RelayCommand]
    private async Task ReadDatesAsync()
    {
        await ExecutePipelineAsync(dryRun: true, readDates: true);
    }

    private async Task ExecutePipelineAsync(bool dryRun, bool readDates = false)
    {
        if (ExecutionLog.IsRunning)
        {
            return;
        }

        _previewedSetup = null;
        if (RefuseUnreadySettings())
        {
            return;
        }

        ExecutionLog.BeginRun();

        _cts = new CancellationTokenSource();

        try
        {
            PipelineGraph graph = Editor.BuildGraph();
            string setup = SetupOf(graph);
            ExecutionLog.ShowPathsBelow(RunFolders.Of(graph));

            // Resolve fresh PipelineRunner per execution (transient lifetime)
            PipelineRunner runner = _serviceProvider.GetRequiredService<PipelineRunner>();

            Progress<PipelineProgressEvent> progress = new(evt =>
            {
                ExecutionLog.ReportProgressEvent(evt);
            });

            ExecutionResult result = await runner.RunAsync(graph, dryRun, readDates, progress, _cts.Token);

            if (dryRun)
            {
                // Counts through every file, which takes too long for the window after a long run.
                ExecutionLog.FinishPreview(await Task.Run(() => RunSummary.OfDryRun(result)), result.DatesNotRead);
                _previewedSetup = setup;
                ShowWhetherPreviewIsCurrent();
            }
            else
            {
                ExecutionLog.Summary = RunSummary.OfRun(result);
            }

            if (result.Failed > 0 && result.Succeeded == 0)
            {
                ExecutionLog.ShowErrors();
            }
        }
        catch (OperationCanceledException)
        {
            ExecutionLog.Summary = "Execution cancelled.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Pipeline execution failed");
            ExecutionLog.Summary = $"Execution failed: {ex.Message}";
            ExecutionLog.RecordRunError(ex.Message);
            ExecutionLog.ShowErrors();
        }
        finally
        {
            // Awaited (not Post) so the next ExecutePipelineAsync sees IsRunning=false at its guard.
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                await ExecutionLog.EndRunAsync();
                if (IsPageOpen)
                {
                    SizePanel(forResults: true);
                }
            });
            Interlocked.Exchange(ref _cts, null)?.Dispose();
        }
    }

    // The one check before a run, whichever button or key asked for it. Shows every reason, and leads to the first:
    // the question it is about, or its station when the page is closed or asks for nothing of the kind.
    private bool RefuseUnreadySettings()
    {
        Editor.CheckFolders();
        IReadOnlyList<GraphIssue> refusals = Editor.SettingRefusals();
        IReadOnlyList<string> unread = IsPageOpen ? JobPage.UnreadAnswers() : [];
        if (refusals.Count + unread.Count == 0)
        {
            return false;
        }

        ExecutionLog.ShowRefusals([.. unread, .. IsPageOpen ? JobPage.InItsWords(refusals) : refusals.Select(refusal => refusal.Message)]);
        if (IsPageOpen)
        {
            if (JobPage.ShowRefusals(refusals))
            {
                return true;
            }

            EditSteps();
        }

        foreach (PipelineNodeViewModel node in Editor.Nodes)
        {
            node.IsSelected = node.Id == refusals[0].NodeId;
        }

        return true;
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        CancellationTokenSource? cts = _cts;
        cts?.Cancel();
    }

    // Only a run in progress can be stopped; while idle, Esc stays with the focused control.
    private bool CanCancel() => ExecutionLog.IsRunning;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        // Text the pipeline never took is the last thing typed: it goes first, and the last good value is back.
        if (!Properties.DropRefusedText())
        {
            Editor.Undo();
        }
    }

    private bool CanUndo() => Editor.UndoRedo.CanUndo || Properties.HasRefusedText;

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        Editor.Redo();
    }

    private bool CanRedo() => Editor.UndoRedo.CanRedo;

    [RelayCommand]
    private void ToggleDemoMode()
    {
        IsDemoMode = !IsDemoMode;
    }

    [RelayCommand]
    private async Task LoadTemplateAsync(string templateId)
    {
        if (!await MayReplaceAsync("Choosing a template"))
        {
            return;
        }

        try
        {
            PipelineGraph graph = PipelineTemplateLibrary.CreateFromTemplate(templateId);

            LayOutStackedNodes(graph);
            Editor.LoadGraph(graph, _registry);
            ShowReplacedPipeline();
            CurrentFilePath = null;
            UnsavedFileName = PipelineTemplateLibrary.Templates.Single(template => string.Equals(template.Id, templateId, StringComparison.Ordinal)).FileName;
            SetTitle($"FlowForge - {graph.Name ?? "Untitled"}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to load template {TemplateId}", templateId);
            ExecutionLog.Summary = $"Template load failed: {ex.Message}";
        }
    }
}
