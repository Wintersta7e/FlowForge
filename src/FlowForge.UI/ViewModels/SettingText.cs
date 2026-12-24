using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using FlowForge.Core.Nodes.Base;

namespace FlowForge.UI.ViewModels;

/// <summary>A node setting as the text a box shows, and back: the one place the inspector and a job's page read what was typed.</summary>
internal static class SettingText
{
    // The box shows letters and quotes as they are typed, not as the file escapes them.
    private static readonly JsonSerializerOptions AsTyped = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>All settings of a node as one text, the same whatever order they were set in.</summary>
    public static string Of(IDictionary<string, JsonElement> config) => string.Join(',', config
        .OrderBy(setting => setting.Key, StringComparer.Ordinal)
        .Select(setting => $"{setting.Key}={setting.Value.GetRawText()}"));

    /// <summary>
    /// The text a box shows for a setting. A list stands one entry per line, whether the file holds it as a list or,
    /// from an older build, as text.
    /// </summary>
    public static string? Show(ConfigFieldType type, JsonElement setting)
    {
        string? text = Show(setting);
        return type == ConfigFieldType.Conditions && TryReadArray(text, out JsonElement list)
            ? $"[{string.Join(",\n ", list.EnumerateArray().Select(entry => JsonSerializer.Serialize(entry, AsTyped)))}]"
            : text;
    }

    // A yes-or-no value must be the capitalized "True"/"False" form BoolStringConverter round-trips;
    // GetRawText yields lowercase, which would count as a change and loop.
    private static string? Show(JsonElement setting) => setting.ValueKind switch
    {
        JsonValueKind.String => setting.GetString(),
        JsonValueKind.True => "True",
        JsonValueKind.False => "False",
        _ => setting.GetRawText(),
    };

    /// <summary>
    /// Reads a box. False when the setting cannot take the text, so a raw text never lands in a number's or a
    /// yes-or-no value's place; <paramref name="setting"/> is null when the text clears the setting.
    /// </summary>
    public static bool TryRead(ConfigFieldType type, string? text, out JsonElement? setting)
    {
        setting = null;

        // An emptied number or list box clears the setting; there is no other way to unset one.
        if (text is null || (type is ConfigFieldType.Int or ConfigFieldType.Conditions && string.IsNullOrWhiteSpace(text)))
        {
            return true;
        }

        switch (type)
        {
            case ConfigFieldType.Int when TryParseInt(text, out int number):
                setting = JsonSerializer.SerializeToElement(number);
                return true;
            case ConfigFieldType.Bool when bool.TryParse(text, out bool yes):
                setting = JsonSerializer.SerializeToElement(yes);
                return true;
            case ConfigFieldType.Conditions when TryReadArray(text, out JsonElement list):
                setting = list;
                return true;
            case ConfigFieldType.Int or ConfigFieldType.Bool or ConfigFieldType.Conditions:
                return false;
            default:
                setting = JsonSerializer.SerializeToElement(text);
                return true;
        }
    }

    /// <summary>What to say under a box of the inspector whose text was refused.</summary>
    public static string Refused(ConfigFieldType type, IDictionary<string, JsonElement> config, string key) =>
        $"{WhatItTakes(type)} The pipeline keeps {(!config.TryGetValue(key, out JsonElement kept) ? "no value" : type == ConfigFieldType.Conditions ? "what it had" : kept.GetRawText())}.";

    /// <summary>The same on a job's page, for someone who has never seen a pipeline.</summary>
    public static string RefusedOnPage(ConfigFieldType type, IDictionary<string, JsonElement> config, string key) =>
        $"{WhatItTakes(type)} It stays {(!config.TryGetValue(key, out JsonElement kept) ? "empty" : type == ConfigFieldType.Conditions ? "as it was" : kept.GetRawText())}.";

    private static string WhatItTakes(ConfigFieldType type) => type == ConfigFieldType.Conditions
        ? "This is not a whole list: check its quotes, commas and brackets."
        : "Whole numbers only.";

    private static bool TryReadArray(string? text, out JsonElement array)
    {
        array = default;
        try
        {
            array = JsonSerializer.Deserialize<JsonElement>(text ?? "null");
        }
        catch (JsonException)
        {
            // Half-typed text ends up here with every key.
        }

        return array.ValueKind == JsonValueKind.Array;
    }

    // Reads a number the way the user writes it: with their culture's thousands separators, so every
    // keystroke of "1,920" parses and the pipeline never keeps a prefix of it.
    private static bool TryParseInt(string text, out int number) =>
        int.TryParse(text, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out number);
}
