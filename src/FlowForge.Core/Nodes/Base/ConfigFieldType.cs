namespace FlowForge.Core.Nodes.Base;

/// <summary>
/// Defines the type of UI control to render for a node configuration field.
/// </summary>
public enum ConfigFieldType
{
    String,
    Int,
    Bool,
    FilePath,
    FolderPath,
    Select,
    MultiLine,

    /// <summary>The Filter's list of conditions: a form, or JSON text where the form has no rows for it. The node reads the list itself, not text.</summary>
    Conditions
}
