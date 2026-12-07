using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace NetClip.App.Services;

public sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = @"Local\NetClip_SingleInstance_Mutex_v1";
    private const string EventName = @"Local\NetClip_ShowWindow_Event_v1";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activateEvent;
    private readonly ILogger<SingleInstanceGuard> _logger;
    private readonly CancellationTokenSource _cts = new();
    private Thread? _listenerThread;
    private int _disposed;

    public bool IsPrimaryInstance { get; }
    public event EventHandler? ActivationRequested;

    public SingleInstanceGuard(ILogger<SingleInstanceGuard>? logger = null)
        : this(MutexName, EventName, logger)
    {
    }

    public static (string MutexName, string EventName) ResolveNames(string? instanceId)
    {
        var sanitized = AppLaunchOptions.SanitizeInstanceId(instanceId);
        if (string.IsNullOrEmpty(sanitized))
        {
            return (MutexName, EventName);
        }

        return ($"{MutexName}_{sanitized}", $"{EventName}_{sanitized}");
    }

    public static SingleInstanceGuard Create(string? instanceId, ILogger<SingleInstanceGuard>? logger = null)
    {
        var (mutexName, eventName) = ResolveNames(instanceId);
        return new SingleInstanceGuard(mutexName, eventName, logger);
    }

    internal SingleInstanceGuard(string mutexName, string eventName, ILogger<SingleInstanceGuard>? logger = null)
    {
        _logger = logger ?? NullLogger<SingleInstanceGuard>.Instance;
        _mutex = new Mutex(initiallyOwned: true, mutexName, out var createdNew);
        IsPrimaryInstance = createdNew;
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);

        if (IsPrimaryInstance)
        {
            _listenerThread = new Thread(ListenLoop)
            {
                Name = "NetClip.SingleInstanceListener",
                IsBackground = true
            };
            _listenerThread.Start();
        }
    }

    public void SignalPrimaryInstance()
    {
        try
        {
            _activateEvent.Set();
        }
        catch (Exception ex)
        {
            _logger.SingleInstanceSignalFailed(ex);
        }
    }

    private void ListenLoop()
    {
        var handles = new WaitHandle[] { _activateEvent, _cts.Token.WaitHandle };
        while (!_cts.IsCancellationRequested)
        {
            var signaled = WaitHandle.WaitAny(handles);
            if (signaled == 0)
            {
                _logger.SingleInstanceActivationReceived();
                ActivationRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                break;
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        try { _listenerThread?.Join(TimeSpan.FromSeconds(1)); } catch { }
        try { _cts.Dispose(); } catch { }
        try { _activateEvent.Dispose(); } catch { }
        if (IsPrimaryInstance)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        try { _mutex.Dispose(); } catch { }
    }
}
