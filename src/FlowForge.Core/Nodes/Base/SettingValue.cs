using System.Text.Json;

namespace FlowForge.Core.Nodes.Base;

/// <summary>Reads a setting so that a value of the wrong kind is seen and can be quoted, instead of counting as missing.</summary>
internal static class SettingValue
{
    /// <summary>The setting as text, a number as it is written; null when it is missing, null or blank, which all mean "not set".</summary>
    internal static string? Of(IDictionary<string, JsonElement> config, string key)
    {
        if (!config.TryGetValue(key, out JsonElement element) || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        string text = element.ValueKind == JsonValueKind.String ? element.GetString()! : element.GetRawText();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }
}
