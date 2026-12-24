using System.Text.Json;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Nodes.Transforms;
using FlowForge.UI.UndoRedo;
using FlowForge.UI.ViewModels;
using FluentAssertions;

namespace FlowForge.Tests.ViewModels;

/// <summary>The Filter's form: which rows it shows for what a file holds, what it offers, and what an edit leaves alone.</summary>
public class FilterFormViewModelTests
{
    private const string TextChoices = "is, is not, contains, starts with, ends with, fits the pattern";

    private readonly List<IUndoableCommand> _edits = [];

    [Theory]
    [InlineData("File ending", TextChoices)]
    [InlineData("File name", TextChoices)]
    [InlineData("Size", "larger than, smaller than")]
    [InlineData("Created", "from, before")]
    [InlineData("Changed", "from, before")]
    public void Each_field_offers_exactly_its_comparisons(string field, string choices)
    {
        FilterRowViewModel row = Form("""[{"field":"width","operator":"bigger","value":"1"}]""").Rows.Single();
        row.FieldChoices.Should().Equal("File ending", "File name", "Size", "Created", "Changed");

        row.FieldChoice = field;

        row.OperatorChoices.Should().Equal(choices.Split(", "));
        row.OperatorChoice.Should().Be(row.OperatorChoices[0], "a comparison the field does not have gives way to its first");
        row.Value.Should().Be("1");
    }

    [Theory]
    [InlineData("extension", "endsWith", "File name", "filename", "endsWith")]
    [InlineData("createdAt", "lessthan", "Size", "size", "lessthan")]
    [InlineData("filename", "contains", "Changed", "modifiedAt", "greaterthan")]
    [InlineData("size", "equals", "Created", "createdAt", "greaterthan")]
    [InlineData("width", "lessthan", "Size", "size", "lessthan")]
    public void Another_field_keeps_the_value_and_the_comparison_it_has(string field, string op, string choice, string newField, string newOp)
    {
        Dictionary<string, JsonElement> config = Config($$"""[{"field":"{{field}}","operator":"{{op}}","value":"as typed","note":1.50}]""");
        FilterFormViewModel form = Form(config);

        form.Rows.Single().FieldChoice = choice;

        config["conditions"].GetRawText().Should().Be($$"""[{"field":"{{newField}}","operator":"{{newOp}}","value":"as typed","note":1.50}]""");
        _edits.Should().ContainSingle();
    }

    /// <summary>Whatever a file holds is shown without touching it, and an edit of one condition leaves the others as they are.</summary>
    [Theory]
    [InlineData("""{"field":"width","operator":"greaterthan","value":"4000"}""")]
    [InlineData("""{"field":"size","operator":"bigger","value":"10MB"}""")]
    [InlineData("""{"field":"Size","operator":"GreaterThan","value":"10 apples","unit":"fruit","more":[1.0,{"a":null}]}""")]
    [InlineData("""{"field":"size","operator":"equals","value":"1000"}""")]
    [InlineData("""{"field":"size","operator":"lessthan","value":1e3}""")]
    [InlineData("""{"field":null,"value":["a"]}""")]
    [InlineData("""{"field":"filename","operator":"contains","value":"one\nJ\u00f6rg's\ttwo"}""")]
    [InlineData("{}")]
    public void Odd_condition_survives_being_shown_and_its_neighbour_being_edited(string odd)
    {
        const string neighbour = """{"field":"extension","operator":"equals","value":".jpg"}""";
        string list = $"[{odd},{neighbour}]";
        foreach (string held in new[] { list, JsonSerializer.Serialize(list) })
        {
            _edits.Clear();
            Dictionary<string, JsonElement> config = Config(held);
            string before = config["conditions"].GetRawText();
            FilterFormViewModel form = Form(config);
            FilterRowViewModel row = form.Rows[0];

            // What a list box reports while it is filled: nothing, and what it already shows.
            row.FieldChoice = null;
            row.FieldChoice = row.FieldChoice;
            row.OperatorChoice = null;
            row.OperatorChoice = row.OperatorChoice;
            row.Value = row.Value;

            config["conditions"].GetRawText().Should().Be(before);
            _edits.Should().BeEmpty();

            form.Rows[1].Value = ".png";

            JsonElement.DeepEquals(config["conditions"], Json($"[{odd},{neighbour.Replace("jpg", "png", StringComparison.Ordinal)}]")).Should().BeTrue();
            _edits.Single().Undo();
            config["conditions"].GetRawText().Should().Be(before);
        }
    }

    [Theory]
    [InlineData("[1]")]
    [InlineData("""["extension equals .jpg"]""")]
    [InlineData("""[{"field":"size","operator":"lessthan","value":"1"},null]""")]
    [InlineData("""{"field":"size","operator":"lessthan","value":"1"}""")]
    [InlineData("\"half a [list\"")]
    [InlineData("\"\"")]
    [InlineData("5")]
    public void List_without_rows_keeps_the_text_box(string held)
    {
        Dictionary<string, JsonElement> config = Config(held);

        FilterFormViewModel.For(Conditions, config, _edits.Add).Should().BeNull();
        config["conditions"].GetRawText().Should().Be(held);
    }

    [Theory]
    [InlineData("""{"field":"size","operator":"greaterthan","value":"10 apples"}""", "This is not a size. Write a number with KB, MB or GB, such as 10MB.", true, false)]
    [InlineData("""{"field":"createdAt","operator":"lessthan","value":"01.05.2026"}""", "This is not a date. Write year-month-day, such as 2026-05-01.", true, false)]
    [InlineData("""{"field":"width","operator":"greaterthan","value":"4000"}""", "FlowForge cannot look at \"width\". Pick something from the list.", false, false)]
    [InlineData("""{"field":"size","operator":"bigger","value":"4000"}""", "FlowForge cannot compare with \"bigger\". Pick something from the list.", false, false)]
    [InlineData("""{"field":"filename","operator":"matches","value":"("}""", "This pattern cannot be read. Letters and digits always work; put \\ before any other sign.", true, false)]
    [InlineData("""{"field":"size","operator":"lessthan","value":1000}""", "This value cannot be read. Type it again.", true, false)]
    [InlineData("""{"value":"4000"}""", "Pick what to look at.", false, false)]
    [InlineData("""{"field":"size","value":"4000"}""", "Pick how to compare.", false, false)]
    [InlineData("""{"field":"extension","operator":"equals","value":"jpg"}""", "Endings start with a dot, such as .jpg.", false, true)]
    [InlineData("""{"field":"size","operator":"equals","value":"4000"}""", null, false, false)]
    public void Row_says_what_is_wrong_with_it(string condition, string? message, bool valueWrong, bool hint)
    {
        FilterRowViewModel row = Form($"[{condition}]").Rows.Single();

        row.Message.Should().Be(message);
        row.IsValueWrong.Should().Be(valueWrong);
        row.IsHint.Should().Be(hint);
        new[] { row.FieldHelp, row.OperatorHelp, row.ValueHelp }.OfType<string>().Should().Equal(message is null ? [] : [message], "one box carries the message as its help text");
    }

    [Fact]
    public void Everything_the_filter_knows_has_plain_words()
    {
        foreach (FilterField field in FilterNode.Fields)
        {
            FilterWords.LabelOf(field).Should().NotBe(field.Key);
            field.Operators.Should().OnlyContain(op => FilterNode.Operators.Contains(op));
            field.Operators.Select(op => FilterWords.LabelOf(op, field)).Should().OnlyHaveUniqueItems();
        }

        FilterNode.Operators.Where(op => string.Equals(FilterWords.LabelOf(op, null), op, StringComparison.Ordinal)).Should().Equal("contains");
        foreach (FilterFinding finding in Enum.GetValues<FilterFinding>().Where(finding => finding != FilterFinding.None))
        {
            FilterWords.For(finding, "a", "b").Should().NotBeNullOrEmpty();
        }
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("all", false)]
    [InlineData("any", true)]
    [InlineData("none", true)]
    public void Form_without_rows_says_when_it_needs_one(string? match, bool needsOne)
    {
        Dictionary<string, JsonElement> config = Config("[]");
        if (match is not null)
        {
            config["match"] = JsonSerializer.SerializeToElement(match);
        }

        FilterFormViewModel form = Form(config);
        form.Problem.Should().Be(needsOne ? "Add a condition, or choose \"all\"." : null);

        form.AddCommand.Execute(null);
        form.Problem.Should().BeNull();

        form.Rows.Single().RemoveCommand.Execute(null);
        form.Problem.Should().Be(needsOne ? "Add a condition, or choose \"all\"." : null);
        config["conditions"].GetRawText().Should().Be("[]");
    }

    private static ConfigField Conditions => FilterNode.ConfigSchema.Single(setting => setting.Type == ConfigFieldType.Conditions);

    private static JsonElement Json(string text) => JsonSerializer.Deserialize<JsonElement>(text);

    private static Dictionary<string, JsonElement> Config(string conditions) => new(StringComparer.Ordinal) { ["conditions"] = Json(conditions) };

    private FilterFormViewModel Form(string conditions) => Form(Config(conditions));

    private FilterFormViewModel Form(Dictionary<string, JsonElement> config) => FilterFormViewModel.For(Conditions, config, _edits.Add)!;
}
