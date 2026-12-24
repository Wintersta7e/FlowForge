using System.Reflection;
using FlowForge.Core.Execution;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>
/// The one owner of frame ids. Every public string constant here is a declared frame, and
/// so is one inspector frame per registered node type; a capture of any other id fails,
/// and the frame manifest lists exactly these.
/// </summary>
internal static class VisualFrames
{
    public const string Launch = "launch";

    public const string LibraryDrag = "library-drag";

    public const string ConnectPending = "connect-pending";

    public const string ConnectDone = "connect-done";

    public const string EditPersists = "edit-persists";

    public const string SelectDeleteUndo = "select-delete-undo";

    public const string MoveStation = "move-station";

    public const string NodeRender = "node-render";

    public const string LogProgress = "log-progress";

    public const string LogRows = "log-rows";

    public const string RealRun = "real-run";

    public const string RunRefused = "run-refused";

    public const string MinEmpty = "w-min-empty";

    public const string MinIdle = "w-min-idle";

    public const string MinInspector = "w-min-inspector";

    public const string RunDemo = "run-demo";

    public const string BeadsOnPipe = "fx-beads";

    public const string EyesSelectionGlow = "eyes-selection-glow";

    public const string EyesEmptyInspector = "eyes-empty-inspector";

    public const string EyesToolbarRunning = "eyes-toolbar-running";

    public const string EyesLibrarySearch = "eyes-library-search";

    public const string EyesLongTitle = "eyes-long-title";

    public const string EyesFit = "eyes-fit";

    public const string EyesShortcutsDialog = "eyes-shortcuts-dialog";

    public const string EyesRecentFlyout = "eyes-recent-flyout";

    public const string IgniteDefault = "ignite-default";

    public const string IgnitePointerOver = "ignite-pointerover";

    public const string IgnitePressed = "ignite-pressed";

    public const string AccentCheckBox = "accent-checkbox";

    public const string IntFieldRefusedFocused = "int-field-refused-focused";

    public const string IntFieldRefusedUnfocused = "int-field-refused-unfocused";

    public const string ToolbarUndoDisabled = "toolbar-undo-disabled";

    public const string StationFlaggedUnconnected = "station-flagged-unconnected";

    public const string PipeFlaggedDuplicate = "pipe-flagged-duplicate";

    public const string RunningSubtitlesDim = "running-subtitles-a";

    public const string RunningSubtitlesBright = "running-subtitles-b";

    public const string RunningSubtitlesMid = "running-subtitles-c";

    public const string UnsavedChangesPrompt = "unsaved-changes-prompt";

    public const string CanvasPanZoom = "canvas-pan-zoom";

    public const string CanvasMultiSelect = "canvas-multiselect";

    public const string StackedFileLaidOut = "stacked-file-laid-out";

    public const string VersionsTemplate = "versions-template";

    public const string RefusedDuringRun = "refused-during-run";

    public const string DryRunResults = "dry-run-results";

    public const string DryRunOutOfDate = "dry-run-out-of-date";

    public const string SkippedReasons = "skipped-reasons";

    public const string ResultsCut = "results-cut";

    public const string RoomWarning = "room-warning";

    public const string MinReadDates = "w-min-read-dates";

    public const string MinReadDatesPage = "w-min-read-dates-page";

    public const string OldFileNotices = "old-file-notices";

    public const string OldFileNoticesPage = "old-file-notices-page";

    public const string MinOldFileNotices = "w-min-old-file-notices";

    public const string JobPage = "job-page";

    public const string JobPagePhotoImport = "job-page-photo-import";

    public const string JobPageWebExport = "job-page-web-export";

    public const string JobPageResults = "job-page-results";

    public const string JobPageRefused = "job-page-refused";

    public const string JobPageSteps = "job-page-steps";

    public const string MinJobPage = "w-min-job-page";

    public const string MinJobPagePhotoImport = "w-min-job-page-photo-import";

    public const string MinJobPageResults = "w-min-job-page-results";

    public const string MinJobPageSteps = "w-min-job-page-steps";

    public const string FilterEmpty = "filter-empty";

    public const string FilterFilled = "filter-filled";

    public const string FilterWrongValues = "filter-wrong-values";

    public const string FilterRefused = "filter-refused";

    public const string OffListSelect = "off-list-select";

    public const string OffListSelectPage = "off-list-select-page";

    public const string ToolbarLongPath = "toolbar-long-path";

    public const string MinToolbarLongPath = "w-min-toolbar-long-path";

    public const string LibraryGroupOpen = "library-group-open";

    public const string ReadmePage = "readme-page";

    public const string ReadmeEditor = "readme-editor";

    public const string ReadmeRun = "readme-run";

    internal const string InspectorPrefix = "inspector-";

    public static IReadOnlyList<string> Ids { get; } = typeof(VisualFrames)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.IsLiteral && field.FieldType == typeof(string))
        .Select(field => (string)field.GetRawConstantValue()!)
        .Concat(NodeRegistry.CreateDefault(NullLoggerFactory.Instance).GetRegisteredTypeKeys().Select(Inspector))
        .Order(StringComparer.Ordinal)
        .ToList();

    // Frames scripts/update-screenshots.sh copies into screenshots/, each with its file name there.
    public static IReadOnlyDictionary<string, string> Published { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ReadmePage] = "job-page.png",
        [ReadmeEditor] = "editor-overview.png",
        [ReadmeRun] = "run-results.png",
    };

    public static string Inspector(string typeKey) => InspectorPrefix + typeKey;

    public static bool IsDeclared(string id) => Ids.Contains(id, StringComparer.Ordinal);
}
