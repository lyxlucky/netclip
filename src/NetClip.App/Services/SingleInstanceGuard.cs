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

    public bool IsPrimaryInstance { get; }
    public event EventHandler? ActivationRequested;

    public SingleInstanceGuard(ILogger<SingleInstanceGuard>? logger = null)
    {
        _logger = logger ?? NullLogger<SingleInstanceGuard>.Instance;
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        IsPrimaryInstance = createdNew;
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);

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
        _cts.Cancel();
        _listenerThread?.Join(TimeSpan.FromSeconds(1));
        _cts.Dispose();
        _activateEvent.Dispose();
        if (IsPrimaryInstance)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
            }
        }

        _mutex.Dispose();
    }
}
