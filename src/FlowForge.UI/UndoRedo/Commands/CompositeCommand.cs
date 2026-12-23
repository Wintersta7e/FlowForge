using System.Collections.Generic;

namespace FlowForge.UI.UndoRedo.Commands;

public sealed class CompositeCommand : IUndoableCommand
{
    private readonly IReadOnlyList<IUndoableCommand> _commands;

    public string Description { get; }

    public CompositeCommand(IReadOnlyList<IUndoableCommand> commands, string description)
    {
        _commands = commands;
        Description = description;
    }

    /// <summary>
    /// One command doing these setting changes and then <paramref name="next"/>'s, or null when the two do not
    /// change the same settings in the same order.
    /// </summary>
    public CompositeCommand? TryMerge(CompositeCommand next)
    {
        if (_commands.Count != next._commands.Count)
        {
            return null;
        }

        var merged = new List<IUndoableCommand>();
        for (int i = 0; i < _commands.Count; i++)
        {
            if (_commands[i] is not ChangeConfigCommand change
                || next._commands[i] is not ChangeConfigCommand later
                || change.TryMerge(later) is not { } both)
            {
                return null;
            }

            merged.Add(both);
        }

        return new CompositeCommand(merged, next.Description);
    }

    public void Execute()
    {
        for (int i = 0; i < _commands.Count; i++)
        {
            _commands[i].Execute();
        }
    }

    public void Undo()
    {
        for (int i = _commands.Count - 1; i >= 0; i--)
        {
            _commands[i].Undo();
        }
    }
}
