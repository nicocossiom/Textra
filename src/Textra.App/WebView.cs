using System.Text.Json;
using Avalonia.Controls;

namespace Textra.App;

internal interface IBrowser
{
    Control Control { get; }
    void Navigate(Uri address);
}

internal interface IBrowser<T> : IBrowser
{
    event Action<T>? Message;
}

internal abstract class WebViewHost : IBrowser, IDisposable
{
    private NativeWebView? _view;
    private bool _adapterCreated;
    private EventHandler<Avalonia.Controls.WebViewEnvironmentRequestedEventArgs>? _onEnvironment;
    private EventHandler<Avalonia.Controls.WebViewAdapterEventArgs>? _onAdapterCreated;
    private EventHandler<Avalonia.Controls.WebViewAdapterEventArgs>? _onAdapterDestroyed;
    private EventHandler<Avalonia.Controls.WebMessageReceivedEventArgs>? _onWebMessage;

    protected WebViewHost(bool lazy = false)
    {
        if (!lazy) EnsureView();
    }

    internal bool HasBrowser => _view != null;
    internal bool HasAdapter => _adapterCreated;

    protected NativeWebView EnsureView()
    {
        if (_view != null) return _view;
        var view = new NativeWebView();
        _onEnvironment = (_, e) =>
        {
            if (e is not Avalonia.Platform.WindowsWebView2EnvironmentRequestedEventArgs w) return;
            w.UserDataFolder = Path.Combine(Settings.Folder, "webview");
        };
        _onAdapterCreated = (_, _) =>
        {
            _adapterCreated = true;
            MainWindow.Register("browser created");
        };
        _onAdapterDestroyed = (_, _) => _adapterCreated = false;
        _onWebMessage = (_, e) =>
        {
            try { Receive(e.Body ?? ""); }
            catch (JsonException error) { MainWindow.Register(GetType().Name + ": " + error.Message); }
        };
        view.EnvironmentRequested += _onEnvironment;
        view.AdapterCreated += _onAdapterCreated;
        view.AdapterDestroyed += _onAdapterDestroyed;
        view.WebMessageReceived += _onWebMessage;
        return _view = view;
    }

    protected NativeWebView? ReleaseView()
    {
        if (_view is not { } view) return null;
        if (_onEnvironment != null) view.EnvironmentRequested -= _onEnvironment;
        if (_onAdapterCreated != null) view.AdapterCreated -= _onAdapterCreated;
        if (_onAdapterDestroyed != null) view.AdapterDestroyed -= _onAdapterDestroyed;
        if (_onWebMessage != null) view.WebMessageReceived -= _onWebMessage;
        _onEnvironment = null;
        _onAdapterCreated = null;
        _onAdapterDestroyed = null;
        _onWebMessage = null;
        _view = null;
        _adapterCreated = false;
        try { view.Stop(); }
        catch (Exception) { }
        return view;
    }

    public virtual void Dispose() => ReleaseView();

    protected virtual bool CanExecute => _view != null;
    public virtual Control Control => EnsureView();
    protected abstract void Receive(string message);
    public virtual void Navigate(Uri address) => EnsureView().Source = address;
    internal Task<string?> EvaluateForAutomation(string script) => CanExecute ? Execute(script) : Task.FromResult<string?>(null);
    protected Task<string?> Execute(string script) => _view == null ? Task.FromResult<string?>(null) : _view.InvokeScript(script);
}

internal abstract class WebViewHost<T> : WebViewHost, IBrowser<T>
{
    protected WebViewHost(bool lazy = false) : base(lazy) { }
    public event Action<T>? Message;
    protected virtual T Parse(string message) => BrowserScript.Read<T>(message);
    protected void Raise(T message) => Message?.Invoke(message);
    protected override void Receive(string message) => Raise(Parse(message));
}
