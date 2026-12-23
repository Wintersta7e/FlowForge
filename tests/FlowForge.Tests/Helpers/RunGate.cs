using Avalonia.Threading;
using Microsoft.Extensions.Logging;

namespace FlowForge.Tests.Helpers;

/// <summary>
/// A log sink that, once armed, holds the first message logged off the UI thread until it is
/// released: a run logs from the thread pool, so it stays in progress while held.
/// </summary>
internal sealed class RunGate : ILoggerProvider, ILogger
{
    private static readonly TimeSpan HoldLimit = TimeSpan.FromSeconds(20);

    private readonly ManualResetEventSlim _released = new();
    private int _armed;
    private int _holding;

    public bool IsHolding => Volatile.Read(ref _holding) == 1;

    public void Arm() => Volatile.Write(ref _armed, 1);

    public void Release() => _released.Set();

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (Dispatcher.UIThread.CheckAccess() || Interlocked.Exchange(ref _armed, 0) == 0)
        {
            return;
        }

        Volatile.Write(ref _holding, 1);
        _released.Wait(HoldLimit);
    }

    public void Dispose()
    {
        _released.Set();
        _released.Dispose();
    }
}
