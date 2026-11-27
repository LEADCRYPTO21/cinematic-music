using System.Threading;
using System.Windows.Threading;

namespace CinematicMusic.Services;

/// <summary>Ensures one running instance; a second launch asks the first to show itself.</summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\CinematicMusic.SingleInstance";
    private const string EventName = @"Local\CinematicMusic.Activate";
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _event;
    private RegisteredWaitHandle? _wait;

    public SingleInstance()
    {
        _mutex = new Mutex(true, MutexName, out var created);
        IsFirst = created;
        _event = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
    }

    public bool IsFirst { get; }

    public void SignalFirstInstance() => _event.Set();

    public void ListenForActivation(Dispatcher dispatcher, Action onActivate)
    {
        _wait = ThreadPool.RegisterWaitForSingleObject(_event, (_, _) => dispatcher.BeginInvoke(onActivate), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        _event.Dispose();
        if (IsFirst)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }
        _mutex.Dispose();
    }
}
