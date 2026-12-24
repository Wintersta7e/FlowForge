namespace FlowForge.Core.Imaging;

/// <summary>
/// Runs what a library needs before its first use: exactly once, in the given order, however many threads arrive.
/// A library that did not load is asked for nothing more, and every later caller hears the same.
/// </summary>
internal sealed class EngineStart
{
    private readonly Lock _gate = new();
    private readonly Func<bool> _loaded;
    private readonly Action[] _steps;
    private bool? _ready;

    public EngineStart(Func<bool> loaded, params Action[] steps)
    {
        _loaded = loaded;
        _steps = steps;
    }

    /// <summary>True once every step has run; false when the library is not there.</summary>
    public bool Ensure()
    {
        lock (_gate)
        {
            if (_ready is null)
            {
                bool loaded = _loaded();
                if (loaded)
                {
                    Array.ForEach(_steps, step => step());
                }

                _ready = loaded;
            }

            return _ready.Value;
        }
    }
}
