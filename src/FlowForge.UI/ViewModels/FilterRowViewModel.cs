using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlowForge.Core.Nodes.Transforms;

namespace FlowForge.UI.ViewModels;

/// <summary>
/// One condition of the Filter's form. It holds the condition as the file has it and changes only the part that is
/// edited, so what the form does not know survives beside it.
/// </summary>
public sealed partial class FilterRowViewModel : ViewModelBase
{
    private readonly FilterFormViewModel _form;

    // One for the whole row: typing in its box is one step until something else is edited.
    private readonly object _typing = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFirst))]
    [NotifyPropertyChangedFor(nameof(Name))]
    [NotifyPropertyChangedFor(nameof(FieldName))]
    [NotifyPropertyChangedFor(nameof(OperatorName))]
    [NotifyPropertyChangedFor(nameof(ValueName))]
    [NotifyPropertyChangedFor(nameof(RemoveName))]
    private int _number;

    internal FilterRowViewModel(FilterFormViewModel form, JsonElement condition, int number)
    {
        _form = form;
        _number = number;
        Condition = condition;
        OperatorChoices = ChoicesFor(KnownField);
    }

    public bool IsFirst => Number == 1;

    public string Name => $"Condition {Number}";

    public string FieldName => $"{Name}: what to look at";

    public string OperatorName => $"{Name}: how to compare";

    public string ValueName => $"{Name}: value";

    public string RemoveName => $"Remove condition {Number}";

    public IReadOnlyList<string> FieldChoices { get; } = FilterWords.FieldLabels;

    public IReadOnlyList<string> OperatorChoices { get; private set; }

    /// <summary>What the condition looks at, as the list has it; null for something that is not on it.</summary>
    public string? FieldChoice
    {
        get => KnownField is { } known ? FilterWords.LabelOf(known) : null;
        set
        {
            // The box also reports what it was just shown, and "nothing" for a value it does not list. Neither is an edit.
            if (value is null || string.Equals(value, FieldChoice, StringComparison.Ordinal))
            {
                return;
            }

            FilterField chosen = FilterNode.Fields.First(known => string.Equals(FilterWords.LabelOf(known), value, StringComparison.Ordinal));
            JsonElement changed = With(Condition, "field", chosen.Key);
            Change(OfferedOperator(chosen) is null ? With(changed, "operator", chosen.Operators[0]) : changed, new object());
        }
    }

    /// <summary>How it compares, as the list has it; null for something that is not on it.</summary>
    public string? OperatorChoice
    {
        get => OfferedOperator(KnownField) is { } op ? FilterWords.LabelOf(op, KnownField) : null;
        set
        {
            if (value is null || string.Equals(value, OperatorChoice, StringComparison.Ordinal))
            {
                return;
            }

            string op = OperatorsFor(KnownField).First(known => string.Equals(FilterWords.LabelOf(known, KnownField), value, StringComparison.Ordinal));
            Change(With(Condition, "operator", op), new object());
        }
    }

    /// <summary>What the file has in place of a field on the list; null when it is on it.</summary>
    public string? FieldNote => KnownField is null ? OnOneLine(Part("field")) : null;

    /// <summary>What the file has in place of a comparison on the list. One that still runs has its plain word.</summary>
    public string? OperatorNote => OperatorChoice is not null || Part("operator") is not { } held ? null
        : FilterNode.Operators.FirstOrDefault(known => Is(known, held)) is { } op ? FilterWords.LabelOf(op, KnownField)
        : OnOneLine(held);

    public bool IsFieldOffList => FieldNote is not null;

    public bool IsOperatorOffList => OperatorNote is not null;

    public string Value
    {
        get => Part("value") ?? string.Empty;
        set
        {
            if (!string.Equals(value ?? string.Empty, Value, StringComparison.Ordinal))
            {
                Change(With(Condition, "value", value ?? string.Empty), _typing);
            }
        }
    }

    public string? Example => KnownField?.Example;

    /// <summary>What is wrong with the condition, or worth knowing about it.</summary>
    public string? Message => FilterWords.For(Finding, Part("field"), Part("operator"));

    public bool HasMessage => Message is not null;

    /// <summary>The message stops no run.</summary>
    public bool IsHint => Finding == FilterFinding.EndingWithoutDot;

    public bool IsValueWrong => Finding is FilterFinding.ValueMissing or FilterFinding.NotASize or FilterFinding.NotADate or FilterFinding.NotAPattern;

    // The message as each box's help text, on the box it is about.
    public string? FieldHelp => Finding is FilterFinding.FieldMissing or FilterFinding.FieldUnknown ? Message : null;

    public string? OperatorHelp => Finding is FilterFinding.OperatorMissing or FilterFinding.OperatorUnknown ? Message : null;

    public string? ValueHelp => IsValueWrong || IsHint ? Message : null;

    internal JsonElement Condition { get; private set; }

    private FilterFinding Finding => FilterNode.Check(Condition);

    private FilterField? KnownField => Part("field") is { } held ? FilterNode.Fields.FirstOrDefault(known => Is(known.Key, held)) : null;

    // Beside a field that is not on the list any comparison may stand: the next field may have it.
    private static IReadOnlyList<string> OperatorsFor(FilterField? field) => field?.Operators ?? FilterNode.Operators;

    private static List<string> ChoicesFor(FilterField? field) => OperatorsFor(field).Select(op => FilterWords.LabelOf(op, field)).ToList();

    private static bool Is(string name, string held) => string.Equals(name, held, StringComparison.OrdinalIgnoreCase);

    private static string? OnOneLine(string? text) =>
        text is null ? null : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // Written out by hand: everything else in the condition stays as it is and where it is.
    private static JsonElement With(JsonElement condition, string part, string text)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            bool written = false;
            foreach (JsonProperty property in condition.EnumerateObject())
            {
                if (!property.NameEquals(part))
                {
                    property.WriteTo(writer);
                }
                else if (!written)
                {
                    writer.WriteString(part, text);
                    written = true;
                }
            }

            if (!written)
            {
                writer.WriteString(part, text);
            }

            writer.WriteEndObject();
        }

        var reader = new Utf8JsonReader(buffer.WrittenSpan);
        return JsonElement.ParseValue(ref reader);
    }

    private string? OfferedOperator(FilterField? field) =>
        Part("operator") is { } held ? OperatorsFor(field).FirstOrDefault(known => Is(known, held)) : null;

    // A part as text; one that is not text, which no run takes, as the file writes it.
    private string? Part(string part) => !Condition.TryGetProperty(part, out JsonElement element) ? null
        : element.ValueKind == JsonValueKind.String ? element.GetString()
        : element.GetRawText();

    private void Change(JsonElement condition, object part)
    {
        FilterField? before = KnownField;
        Condition = condition;
        _form.Store("Change a condition", part);

        // The list first: a list box shows its choice only when it is on the list.
        if (before != KnownField)
        {
            OperatorChoices = ChoicesFor(KnownField);
            OnPropertyChanged(nameof(OperatorChoices));
        }

        OnPropertyChanged(string.Empty);
    }

    [RelayCommand]
    private void Remove() => _form.Remove(this);
}
