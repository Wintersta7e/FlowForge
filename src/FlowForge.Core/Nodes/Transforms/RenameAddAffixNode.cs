using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging;

namespace FlowForge.Core.Nodes.Transforms;

public class RenameAddAffixNode : ITransformNode
{
    private readonly ILogger<RenameAddAffixNode> _logger;

    public RenameAddAffixNode(ILogger<RenameAddAffixNode> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public string TypeKey => "RenameAddAffix";

    public static IReadOnlyList<ConfigField> ConfigSchema { get; } = new[]
    {
        new ConfigField("prefix", ConfigFieldType.String, Label: "Prefix", Description: "Text to prepend before filename"),
        new ConfigField("suffix", ConfigFieldType.String, Label: "Suffix", Description: "Text to append after filename (before extension)"),
    };

    private string _prefix = string.Empty;
    private string _suffix = string.Empty;

    public void Configure(IDictionary<string, JsonElement> config)
    {
        if (config.TryGetValue("prefix", out JsonElement prefixElement) &&
            prefixElement.ValueKind == JsonValueKind.String)
        {
            _prefix = prefixElement.GetString() ?? string.Empty;
        }

        if (config.TryGetValue("suffix", out JsonElement suffixElement) &&
            suffixElement.ValueKind == JsonValueKind.String)
        {
            _suffix = suffixElement.GetString() ?? string.Empty;
        }

        if (NameRules.HasSeparator(_prefix) || _prefix.Contains("..", StringComparison.Ordinal))
        {
            throw new NodeConfigurationException("Rename (Add Affix): 'prefix' must not contain path separators or '..' sequences.");
        }

        if (NameRules.HasSeparator(_suffix) || _suffix.Contains("..", StringComparison.Ordinal))
        {
            throw new NodeConfigurationException("Rename (Add Affix): 'suffix' must not contain path separators or '..' sequences.");
        }

        if ((NameRules.CheckCharacters(_prefix) ?? NameRules.CheckCharacters(_suffix)) is { } reason)
        {
            throw new NodeConfigurationException($"Rename (Add Affix): {reason}");
        }

        if (string.IsNullOrEmpty(_prefix) && string.IsNullOrEmpty(_suffix))
        {
            throw new NodeConfigurationException("Rename (Add Affix): no text to add is set. Write some under Prefix or Suffix ('prefix' or 'suffix' in the pipeline file).");
        }

        _logger.LogDebug("RenameAddAffix: configured with Prefix={Prefix}, Suffix={Suffix}", _prefix, _suffix);
    }

    /// <summary>Whether settings that ran where the system allowed it are refused now for a character Windows does not take in a name.</summary>
    internal static bool RefusesCharacters(IDictionary<string, JsonElement> config) =>
        NameRules.CheckCharacters(SettingValue.Of(config, "prefix") + SettingValue.Of(config, "suffix")) is not null;

    public Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        string oldName = job.FileName;
        string directory = job.DirectoryName;
        string nameWithoutExt = Path.GetFileNameWithoutExtension(job.CurrentPath);
        string extension = Path.GetExtension(job.CurrentPath);

        string newFileName = $"{_prefix}{nameWithoutExt}{_suffix}{extension}";
        string newPath = NameRules.Check(job, directory, oldName, newFileName);

        // The rename is logical: only the name changes; the output resolves name clashes.
        job.CurrentPath = newPath;
        job.NodeLog.Add($"RenameAddAffix: '{oldName}' → '{Path.GetFileName(newPath)}'");

        IEnumerable<FileJob> result = new[] { job };
        return Task.FromResult(result);
    }
}
