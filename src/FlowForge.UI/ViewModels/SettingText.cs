using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using FlowForge.Core.Nodes.Base;

namespace FlowForge.UI.ViewModels;

/// <summary>A node setting as the text a box shows, and back: the one place the inspector and a job's page read what was typed.</summary>
internal static class SettingText
{
    /// <summary>All settings of a node as one text, the same whatever order they were set in.</summary>
    public static string Of(IDictionary<string, JsonElement> config) => string.Join(',', config
        .OrderBy(setting => setting.Key, StringComparer.Ordinal)
        .Select(setting => $"{setting.Key}={setting.Value.GetRawText()}"));

    // A yes-or-no value must be the capitalized "True"/"False" form BoolStringConverter round-trips;
    // GetRawText yields lowercase, which would count as a change and loop.
    public static string? Show(JsonElement setting) => setting.ValueKind switch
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

        // An emptied number box clears the setting; there is no other way to unset a number.
        if (text is null || (type == ConfigFieldType.Int && string.IsNullOrWhiteSpace(text)))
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
            case ConfigFieldType.Int or ConfigFieldType.Bool:
                return false;
            default:
                setting = JsonSerializer.SerializeToElement(text);
                return true;
        }
    }

    /// <summary>What to say under a number box whose text was refused.</summary>
    public static string NotANumber(IDictionary<string, JsonElement> config, string key) => config.TryGetValue(key, out JsonElement kept)
        ? $"Whole numbers only. The pipeline keeps {kept.GetRawText()}."
        : "Whole numbers only. The pipeline keeps no value.";

    // Reads a number the way the user writes it: with their culture's thousands separators, so every
    // keystroke of "1,920" parses and the pipeline never keeps a prefix of it.
    private static bool TryParseInt(string text, out int number) =>
        int.TryParse(text, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out number);
}
