using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;

namespace FlowForge.UI.ViewModels;

public partial class ExecutionLogViewModel : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private int _totalFiles;

    [ObservableProperty]
    private int _succeeded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ErrorCount))]
    private int _failed;

    [ObservableProperty]
    private int _skipped;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string? _currentFile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProcessIdHex))]
    [NotifyPropertyChangedFor(nameof(OffersDates))]
    private bool _isRunning;

    // The editor's DEMO mode: the canvas animates, but no run touches any file.
    [ObservableProperty]
    private bool _isDemo;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private string? _summary;

    // True from the end of a dry run until the log is cleared: its rows are still the ones shown.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IdleCaption))]
    private bool _isPreviewShown;

    // The pipeline is no longer the one the dry run on show was made from.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    [NotifyPropertyChangedFor(nameof(OffersDates))]
    private bool _isPreviewOutOfDate;

    // The dry run on show opened no photo, so its names use the file dates for now.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersDates))]
    private bool _isWithoutDates;

    // Why a command was refused while a run is going; shown beside the phase.
    [ObservableProperty]
    private string? _refusal;

    // What the run on show says beside its results: files left out, a staging drive that may be too small. Stays until the log is emptied.
    [ObservableProperty]
    private string? _roomWarning;

    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    private bool _isPanelExpanded = true;

    [ObservableProperty]
    private int _discoveredFiles;

    [ObservableProperty]
    private string _phaseLabel = string.Empty;

    [ObservableProperty]
    private bool _isIndeterminate;

    [ObservableProperty]
    private string _throughputRate = string.Empty;

    private const double MinElapsedSecondsForThroughput = 0.1;

    // Shown by any slot that has no reading to show.
    private const string NoReading = "\u2014";

    private static readonly string RunningProcessId = "0x" + Environment.ProcessId.ToString("x", CultureInfo.InvariantCulture);

    private readonly NodeRegistry _registry;
    private readonly ResultRows _succeededRows = [];
    private readonly ResultRows _failedRows = [];
    private readonly ResultRows _skippedRows = [];
    private readonly Stopwatch _processingStopwatch = new();

    // Originals whose last live branch has ended: the one progress count, so it never passes TotalFiles.
    private int _completedOriginals;
    private bool _sourceCounted;
    private TimeSpan _elapsedAtLastTerminal;
    private StageProgress? _stage;

    private RunFolders _folders = RunFolders.None;
    private string? _previewSummary;
    private int _runErrors;

    // Whether the user chose a tab since the run began, and whether the Errors tab shown was the app's choice.
    private bool _tabPicked;
    private bool _errorsOpenedByApp;

    public ExecutionLogViewModel(NodeRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
    }

    public bool IsOutputTabSelected => SelectedTabIndex == 0;
    public bool IsErrorsTabSelected => SelectedTabIndex == 1;
    public bool IsWarningsTabSelected => SelectedTabIndex == 2;
    public string ProgressText => TotalFiles > 0 ? $"{_completedOriginals}/{TotalFiles}" : NoReading;

    /// <summary>How many rows the Errors tab has, or would have without the cap: failed files and lines that ended the run.</summary>
    public int ErrorCount => Failed + _runErrors;

    /// <summary>How many of its rows the tab on show has; null when it has them all.</summary>
    public string? CutRowsText
    {
        get
        {
            (int shown, int all) = SelectedTabIndex switch
            {
                0 => (_succeededRows.Count, Succeeded),
                1 => (_failedRows.Count, ErrorCount),
                _ => (_skippedRows.Count, Skipped),
            };
            return shown < all ? string.Create(CultureInfo.InvariantCulture, $"Showing {shown:N0} of {all:N0} rows") : null;
        }
    }

    /// <summary>The summary, led by a warning once the pipeline changed after the dry run it describes.</summary>
    public string? SummaryText => IsPreviewOutOfDate && Summary is not null && ReferenceEquals(Summary, _previewSummary)
        ? "Preview out of date. " + Summary
        : Summary;

    /// <summary>Whether a dry run that reads the dates taken would show better names than the one on show.</summary>
    public bool OffersDates => IsWithoutDates && !IsPreviewOutOfDate && !IsRunning;

    public string IdleCaption => IsPreviewShown ? "// dry run finished, nothing was written" : "// awaiting ignition signal";

    public string ProcessIdHex => IsRunning ? RunningProcessId : NoReading;

    public string SourceCountText => _sourceCounted ? DiscoveredFiles.ToString(CultureInfo.InvariantCulture) : NoReading;

    // Mean processing time per finished original, for the current or last run.
    public string LatencyText => _completedOriginals == 0
        ? NoReading
        : (_elapsedAtLastTerminal.TotalMilliseconds / _completedOriginals).ToString("F1", CultureInfo.InvariantCulture) + "ms";

    partial void OnIsRunningChanged(bool value) => Refusal = null;

    partial void OnSelectedTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsOutputTabSelected));
        OnPropertyChanged(nameof(IsErrorsTabSelected));
        OnPropertyChanged(nameof(IsWarningsTabSelected));
        OnPropertyChanged(nameof(CutRowsText));
    }

    public ObservableCollection<FileJobLogEntryViewModel> Entries => _succeededRows;
    public ObservableCollection<FileJobLogEntryViewModel> ErrorEntries => _failedRows;
    public ObservableCollection<FileJobLogEntryViewModel> WarningEntries => _skippedRows;

    [RelayCommand]
    private void SelectTab(string indexStr)
    {
        if (!int.TryParse(indexStr, System.Globalization.CultureInfo.InvariantCulture, out int index))
        {
            return;
        }

        _tabPicked = true;
        _errorsOpenedByApp = false;
        if (SelectedTabIndex == index && IsPanelExpanded)
        {
            IsPanelExpanded = false;
        }
        else
        {
            SelectedTabIndex = index;
            IsPanelExpanded = true;
        }
    }

    /// <summary>Empties the log for a new run and shows it as going. An Errors tab the app opened makes room for the results.</summary>
    public void BeginRun()
    {
        StartOver();
        IsRunning = true;
    }

    /// <summary>Shows a run as over, however it ended, with the rows of one original together. It counts as going until they are.</summary>
    public async Task EndRunAsync()
    {
        foreach (ResultRows rows in new[] { _succeededRows, _failedRows, _skippedRows })
        {
            await rows.PutInOrderAsync(_folders);
        }

        IsRunning = false;
    }

    /// <summary>Empties the log and shows why the pipeline cannot run, one row per reason, on the Errors tab. Stations that wait for the same thing give one reason.</summary>
    public void ShowRefusals(IReadOnlyList<string> reasons)
    {
        StartOver();
        string all = string.Join(Environment.NewLine, reasons.Distinct(StringComparer.Ordinal));
        Summary = $"Execution failed: {all}";
        RecordRunError(all);
        ShowErrors();
    }

    private void StartOver()
    {
        Clear();
        _tabPicked = false;
        if (_errorsOpenedByApp && IsErrorsTabSelected)
        {
            SelectedTabIndex = 0;
        }

        _errorsOpenedByApp = false;
    }

    /// <summary>The folders of the run that began, for the paths in its rows.</summary>
    internal void ShowPathsBelow(RunFolders folders) => _folders = folders;

    /// <summary>
    /// Shows how a dry run went; <paramref name="summary"/> is marked once the pipeline changes.
    /// <paramref name="datesNotRead"/> is true when names use the file dates for now.
    /// </summary>
    public void FinishPreview(string summary, bool datesNotRead)
    {
        _previewSummary = summary;
        Summary = summary;
        IsWithoutDates = datesNotRead;
        IsPreviewShown = true;
    }

    /// <summary>Opens the Errors tab, unless the user picked a tab during the run.</summary>
    public void ShowErrors()
    {
        if (_tabPicked || IsErrorsTabSelected)
        {
            return;
        }

        SelectedTabIndex = 1;
        _errorsOpenedByApp = true;
    }

    // Never touches IsRunning: only the end of a run ends it, or the run would go on with nothing left to stop it.
    public void Clear()
    {
        _folders = RunFolders.None;
        _previewSummary = null;
        _runErrors = 0;
        IsPreviewShown = false;
        IsWithoutDates = false;
        IsPreviewOutOfDate = false;
        Refusal = null;
        RoomWarning = null;
        _completedOriginals = 0;
        _sourceCounted = false;
        _elapsedAtLastTerminal = TimeSpan.Zero;
        _stage = null;
        Entries.Clear();
        ErrorEntries.Clear();
        WarningEntries.Clear();
        TotalFiles = 0;
        Succeeded = 0;
        Failed = 0;
        Skipped = 0;
        Progress = 0;
        CurrentFile = null;
        Summary = null;
        DiscoveredFiles = 0;
        PhaseLabel = string.Empty;
        IsIndeterminate = false;
        ThroughputRate = string.Empty;
        _processingStopwatch.Reset();
        OnPropertyChanged(nameof(ErrorCount));
        OnPropertyChanged(nameof(CutRowsText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(SourceCountText));
        OnPropertyChanged(nameof(LatencyText));
    }

    public void ReportProgressEvent(PipelineProgressEvent evt)
    {
        switch (evt)
        {
            case PhaseChanged phaseEvt:
                switch (phaseEvt.Phase)
                {
                    case ExecutionPhase.Enumerating:
                        IsIndeterminate = true;
                        PhaseLabel = "Scanning...";
                        break;
                    case ExecutionPhase.Processing:
                        IsIndeterminate = false;
                        TotalFiles = DiscoveredFiles;
                        _processingStopwatch.Restart();
                        UpdatePhaseLabel();
                        break;
                    case ExecutionPhase.Complete:
                        _processingStopwatch.Stop();
                        IsIndeterminate = false;
                        Progress = 100.0;
                        UpdateCompletionLabel();
                        break;
                }

                break;

            case FilesDiscovered discovered:
                _sourceCounted = true;
                DiscoveredFiles = discovered.TotalCount;
                OnPropertyChanged(nameof(SourceCountText));
                PhaseLabel = $"Scanning... {discovered.TotalCount} files found";
                break;

            case StagingRoomShort roomShort:
                AddNote(roomShort.Message);
                break;

            case FilesLeftOut leftOut:
                AddNote(leftOut.Message);
                break;

            case StageProgress stage:
                _stage = stage;
                UpdatePhaseLabel();
                break;

            case FileProcessed processed:
                if (processed.CompletesOriginal)
                {
                    _completedOriginals++;
                }

                _elapsedAtLastTerminal = _processingStopwatch.Elapsed;
                RecordJob(processed.Job);
                break;
        }
    }

    private void RecordJob(FileJob job)
    {
        // Each status has its own list, so dropped or failed files never use up the Output list's cap.
        switch (job.Status)
        {
            case FileJobStatus.Succeeded:
                Succeeded++;
                _succeededRows.AddFile(job, _folders);

                break;
            case FileJobStatus.Failed:
                Failed++;
                _failedRows.AddFile(job, _folders);

                break;
            case FileJobStatus.Skipped:
                Skipped++;
                _skippedRows.AddFile(job, _folders);

                break;
        }

        OnPropertyChanged(nameof(CutRowsText));
        CurrentFile = job.FileName;
        Progress = TotalFiles > 0 ? (double)_completedOriginals / TotalFiles * 100.0 : 0;
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(LatencyText));
        UpdateThroughput();
        UpdatePhaseLabel();
    }

    // A message that ended the run: one Errors row per line, so text the summary trims can still be read in full.
    public void RecordRunError(string message)
    {
        foreach (string line in message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            _runErrors++;
            _failedRows.AddRunError(line);
        }

        OnPropertyChanged(nameof(ErrorCount));
        OnPropertyChanged(nameof(CutRowsText));
    }

    private void UpdatePhaseLabel()
    {
        // While a transform step still has inputs to take, the label names that step.
        if (_stage is { } stage && stage.Done < stage.Total)
        {
            PhaseLabel = $"Stage {stage.Stage} of {stage.StageCount} \u00b7 {_registry.GetDisplayName(stage.TypeKey)} {stage.Done}/{stage.Total}";
            return;
        }

        string fileInfo = CurrentFile is not null ? $" \u2014 {CurrentFile}" : string.Empty;
        PhaseLabel = $"Processing {_completedOriginals} of {TotalFiles} files{fileInfo}";
    }

    private void UpdateCompletionLabel()
    {
        string rate = ThroughputRate.Length > 0 ? $" \u2014 {ThroughputRate}" : string.Empty;
        PhaseLabel = $"Complete: {Succeeded} OK, {Failed} failed, {Skipped} skipped{rate}";
    }

    private void UpdateThroughput()
    {
        int processed = Succeeded + Failed + Skipped;
        double elapsed = _processingStopwatch.Elapsed.TotalSeconds;
        if (elapsed > MinElapsedSecondsForThroughput)
        {
            double rate = processed / elapsed;
            ThroughputRate = $"{rate:F1} files/sec";
        }
    }

    private void AddNote(string note) => RoomWarning = RoomWarning is null ? note : $"{RoomWarning}\n{note}";
}
