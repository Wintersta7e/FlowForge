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

    /// <summary>A list written as JSON; the node reads the list itself, not text.</summary>
    JsonArray
}
