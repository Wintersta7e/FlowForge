namespace FlowForge.Core.Nodes.Transforms;

/// <summary>What <see cref="FilterNode.Check"/> finds in one condition. All but <see cref="None"/> and <see cref="EndingWithoutDot"/> stop a run.</summary>
public enum FilterFinding
{
    None,

    /// <summary>The condition has no field written as text.</summary>
    FieldMissing,

    /// <summary>The condition has no operator written as text.</summary>
    OperatorMissing,

    /// <summary>The condition has no value written as text.</summary>
    ValueMissing,

    FieldUnknown,
    OperatorUnknown,
    NotASize,
    NotADate,
    NotAPattern,

    /// <summary>It runs, but no file has an ending without a dot.</summary>
    EndingWithoutDot,
}
