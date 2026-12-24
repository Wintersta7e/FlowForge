using System.Text.Json;
using System.Text.RegularExpressions;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging;

namespace FlowForge.Core.Nodes.Transforms;

public partial class RenameRegexNode : ITransformNode
{
    private const string NoReplacement = "Rename (Regex): no replacement is set. Write the new text under Replacement ('replacement' in the pipeline file); an empty text removes what the pattern finds.";
    private const string NothingSet = "Rename (Regex): no regex pattern is set. Write what to look for under Regex Pattern ('pattern' in the pipeline file).";

    private readonly ILogger<RenameRegexNode> _logger;

    public RenameRegexNode(ILogger<RenameRegexNode> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public string TypeKey => "RenameRegex";

    public bool MakesFolders => IsFullPath(_scope)
        && (NameRules.HasSeparator(_replacement) || RepeatsPath().IsMatch(_replacement) || References().Count(_replacement) > 1);

    public static IReadOnlyList<ConfigField> ConfigSchema { get; } = new[]
    {
        new ConfigField("pattern", ConfigFieldType.String, Label: "Regex Pattern", Required: true, Placeholder: @"\d+", Description: @"Regular expression to match against filename (e.g. \d+ or \.jpe?g$)"),
        new ConfigField("replacement", ConfigFieldType.String, Label: "Replacement", Required: true, Description: "Replacement string ($1, $2 for capture groups)"),
        new ConfigField("scope", ConfigFieldType.Select, Label: "Scope", DefaultValue: "filename",
            Options: new[] { "filename", "fullpath" }, Description: "filename: match name only, fullpath: match entire path"),
    };

    private Regex _regex = null!;
    private string _replacement = string.Empty;
    private string _scope = "filename";

    public void Configure(IDictionary<string, JsonElement> config)
    {
        if (!config.TryGetValue("pattern", out JsonElement patternElement) ||
            patternElement.ValueKind == JsonValueKind.Null)
        {
            throw new NodeConfigurationException(NothingSet);
        }

        string pattern = patternElement.GetString()
            ?? throw new NodeConfigurationException(NothingSet);

        if (string.IsNullOrWhiteSpace(pattern))
        {
            throw new NodeConfigurationException(NothingSet);
        }

        try
        {
#pragma warning disable MA0023 // ExplicitCapture would break $1/$2 backreferences in replacement strings
            _regex = new Regex(pattern, RegexOptions.Compiled, TimeSpan.FromSeconds(2));
#pragma warning restore MA0023
        }
        catch (ArgumentException ex)
        {
            throw new NodeConfigurationException($"Rename (Regex): Invalid regex pattern '{pattern}': {ex.Message}", ex);
        }

        if (!config.TryGetValue("replacement", out JsonElement replacementElement) ||
            replacementElement.ValueKind == JsonValueKind.Null)
        {
            throw new NodeConfigurationException(NoReplacement);
        }

        _replacement = replacementElement.GetString()
            ?? throw new NodeConfigurationException(NoReplacement);

        if (config.TryGetValue("scope", out JsonElement scopeElement))
        {
            _scope = scopeElement.GetString() ?? "filename";
        }

        if (IsFullPath(_scope))
        {
            _replacement = NameRules.WithSeparator(_replacement, Path.DirectorySeparatorChar);
        }
        else if (NameRules.HasSeparator(_replacement))
        {
            throw new NodeConfigurationException(@"Rename (Regex): the replacement must not contain / or \ while Scope is filename. Set Scope to fullpath to make folders.");
        }

        if (WhyRefused(_replacement, _scope) is { } reason)
        {
            throw new NodeConfigurationException($"Rename (Regex): {reason}");
        }

        _logger.LogDebug("RenameRegex: configured with Pattern={Pattern}, Replacement={Replacement}, Scope={Scope}",
            _regex.ToString(), _replacement, _scope);
    }

    /// <summary>Whether the settings, as the user typed them, make folders with a separator of their own.</summary>
    internal static bool HasTypedFolders(IDictionary<string, JsonElement> config) =>
        IsFullPath(SettingValue.Of(config, "scope") ?? string.Empty) && NameRules.HasSeparator(SettingValue.Of(config, "replacement") ?? string.Empty);

    /// <summary>Whether settings that ran where the system allowed it are refused now for a character Windows does not take in a name.</summary>
    internal static bool RefusesCharacters(IDictionary<string, JsonElement> config) =>
        WhyRefused(SettingValue.Of(config, "replacement") ?? string.Empty, SettingValue.Of(config, "scope") ?? string.Empty) is not null;

    /// <summary>
    /// What is wrong with the characters of a replacement, in one sentence; null when nothing is. A drive it starts with is
    /// no part of a name when the whole path is replaced.
    /// </summary>
    public static string? WhyRefused(string replacement, string scope) =>
        NameRules.CheckCharacters(IsFullPath(scope) && StartsWithDrive().IsMatch(replacement) ? replacement[2..] : replacement);

    [GeneratedRegex(@"^[A-Za-z]:($|[/\\$])", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex StartsWithDrive();

    private static bool IsFullPath(string scope) => scope.Equals("fullpath", StringComparison.OrdinalIgnoreCase);

    // Puts in more than was matched, with the separators in it.
    [GeneratedRegex(@"(?<!\$)(?:\$\$)*\$[_`']", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex RepeatsPath();

    // One of these puts back what was matched; a second one can repeat a separator in it.
    [GeneratedRegex(@"(?<!\$)(?:\$\$)*\$[0-9{&+]", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex References();

    public Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            string oldName = job.FileName;
            string directory = job.DirectoryName;
            string newPath;

            if (IsFullPath(_scope))
            {
                if (StartsWithDrive().IsMatch(_replacement) && _regex.Match(job.CurrentPath) is { Success: true } first && (first.Index > 0 || first.NextMatch().Success))
                {
                    // Not at the start of the path, so it is no drive.
                    throw new InvalidOperationException(NameRules.CheckCharacters(_replacement));
                }

                job.MayMakeFoldersAtRun |= MakesFolders && job.PreviewMarker == PreviewMarker.Unresolved;
                newPath = _regex.Replace(job.CurrentPath, _replacement);
                string originalDir = Path.GetDirectoryName(job.CurrentPath) ?? string.Empty;

                try
                {
                    PathGuard.EnsureWithinDirectory(newPath, originalDir);
                }
                catch (InvalidOperationException)
                {
                    string resolvedNew = Path.GetFullPath(newPath);
                    string resolvedDir = Path.GetFullPath(originalDir);
                    _logger.LogWarning("RenameRegex: path traversal blocked — {ResolvedPath} escapes {SourceDirectory}", resolvedNew, resolvedDir);
                    job.Status = FileJobStatus.Failed;
                    job.ErrorMessage = $"RenameRegex: path traversal blocked — '{resolvedNew}' escapes source directory '{resolvedDir}'.";
                    return Task.FromResult<IEnumerable<FileJob>>(new[] { job });
                }

                // Both come from GetDirectoryName, which writes separators in one way.
                string newDir = Path.GetDirectoryName(newPath) ?? string.Empty;
                string folders = newDir.Length > originalDir.Length ? newDir[PathGuard.NormalizedRootPrefix(originalDir).Length..] : string.Empty;

                // The separator is given, as joining drops a file name that is empty and the last folder would take its place.
                string newName = Path.GetFileName(newPath);
                newPath = NameRules.Check(job, originalDir, oldName, folders.Length == 0 ? newName : Path.Join(folders, Path.DirectorySeparatorChar + newName));
            }
            else
            {
                string fileName = Path.GetFileName(job.CurrentPath);
                string newFileName = _regex.Replace(fileName, _replacement);

                if (newFileName.Contains("..", StringComparison.Ordinal))
                {
                    job.Status = FileJobStatus.Failed;
                    job.ErrorMessage = $"RenameRegex: replacement produced a path-like filename '{newFileName}'. Use fullpath scope for directory changes.";
                    return Task.FromResult<IEnumerable<FileJob>>(new[] { job });
                }

                newPath = NameRules.Check(job, directory, oldName, newFileName);
            }

            // The rename is logical: only the name changes; the output resolves name clashes.
            job.CurrentPath = newPath;
            job.NodeLog.Add($"RenameRegex: '{oldName}' → '{Path.GetRelativePath(directory, newPath)}'");

            IEnumerable<FileJob> result = new[] { job };
            return Task.FromResult(result);
        }
        catch (RegexMatchTimeoutException)
        {
            job.Status = FileJobStatus.Failed;
            job.ErrorMessage = "RenameRegex: regex match timed out — possible ReDoS pattern.";
            job.NodeLog.Add(job.ErrorMessage);
            return Task.FromResult<IEnumerable<FileJob>>(new[] { job });
        }
    }
}
