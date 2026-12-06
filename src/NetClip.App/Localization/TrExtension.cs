using Avalonia;
using Avalonia.Data;
using Avalonia.Threading;
using NetClip.Core.Localization;
using NetClip.Core.Models;

namespace NetClip.App.Localization;

/// <summary>
/// Avalonia 12 zero-reflection reactive localization markup extension.
/// Usage in AXAML: <c>Text="{loc:Tr Settings.General.LaunchAtStartup}"</c>.
/// Returns <see cref="BindingBase"/> so compiled bindings remain enabled and subscriptions
/// automatically dispose when controls detach from the visual tree.
/// </summary>
public sealed class TrExtension
{
    public TrExtension()
    {
    }

    public TrExtension(string key)
    {
        Key = key;
    }

    public string Key { get; set; } = string.Empty;

    public BindingBase ProvideValue(IServiceProvider serviceProvider) => UiLoc.Bind(Key);
}

/// <summary>
/// Reactive Avalonia UI binding helpers over <see cref="Loc"/>.
/// </summary>
public static class UiLoc
{
    public static BindingBase Bind(string key) => new LocalizedStringObservable(key).ToBinding();

    public static void DispatchToUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }

    private sealed class LocalizedStringObservable(string key) : IObservable<string>
    {
        public IDisposable Subscribe(IObserver<string> observer)
        {
            var subscription = new Subscription(key, observer);
            observer.OnNext(Loc.T(key));
            return subscription;
        }

        private sealed class Subscription : IDisposable
        {
            private readonly string _key;
            private readonly IObserver<string> _observer;
            private int _disposed;

            public Subscription(string key, IObserver<string> observer)
            {
                _key = key;
                _observer = observer;
                Loc.LanguageChanged += OnLanguageChanged;
            }

            private void OnLanguageChanged(object? sender, AppLanguage _)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                var next = Loc.T(_key);
                if (Dispatcher.UIThread.CheckAccess())
                {
                    if (Volatile.Read(ref _disposed) == 0)
                    {
                        _observer.OnNext(next);
                    }
                }
                else
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (Volatile.Read(ref _disposed) == 0)
                        {
                            _observer.OnNext(next);
                        }
                    });
                }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    Loc.LanguageChanged -= OnLanguageChanged;
                }
            }
        }
    }
}
