using System.Threading;
using System.Windows;

namespace ExplorerABC;

internal sealed class LaunchOptions
{
    public long Hwnd { get; private set; }
    public string? StateFile { get; private set; }
    public bool NoSelect { get; private set; }
    public bool ForceHwnd => Hwnd != 0;

    public static LaunchOptions Parse(string[] args)
    {
        var o = new LaunchOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a.Equals("--hwnd", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                string v = args[++i].Trim();
                try
                {
                    o.Hwnd = v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                        ? Convert.ToInt64(v, 16)
                        : long.Parse(v);
                }
                catch { o.Hwnd = 0; }
            }
            else if (a.Equals("--state-file", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                o.StateFile = args[++i];
            }
            else if (a.Equals("--no-select", StringComparison.OrdinalIgnoreCase))
            {
                // Backward-compatible mode: jump/scroll only, never change the current selection.
                o.NoSelect = true;
            }
        }
        return o;
    }
}

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Log.StartSession();
        var options = LaunchOptions.Parse(args);
        Log.Info($"ExplorerABC starting: args='{string.Join(" ", args)}' hwnd={options.Hwnd} stateFile='{options.StateFile}' noSelect={options.NoSelect}");

        Mutex? mutex = null;
        if (!options.ForceHwnd)
        {
            try
            {
                mutex = new Mutex(true, @"Local\ExplorerABC.SingleInstance", out bool createdNew);
                if (!createdNew)
                {
                    Log.Info("another ExplorerABC instance is already running; exiting");
                    mutex.Dispose();
                    return 0;
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"single-instance mutex unavailable: {ex.Message}");
                mutex = null;
            }
        }

        if (!string.IsNullOrEmpty(options.StateFile))
        {
            try
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(options.StateFile));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            }
            catch (Exception ex)
            {
                Log.Warn($"cannot create QA state directory: {ex.Message}");
            }
        }

        try
        {
            var app = new ExplorerABCApp(options, mutex);
            return app.Run();
        }
        catch (Exception ex)
        {
            Log.Error("fatal", ex);
            try { mutex?.ReleaseMutex(); } catch { }
            try { mutex?.Dispose(); } catch { }
            return 1;
        }
    }
}

internal sealed class ExplorerABCApp
{
    private readonly LaunchOptions _options;
    private readonly Mutex? _mutex;
    private Application? _app;
    private OverlayWindow? _overlay;
    private TargetToastWindow? _toast;
    private BridgeClient? _bridge;
    private TrayIcon? _tray;
    private ExplorerController? _controller;
    private CancellationTokenSource? _cts;
    private bool _exiting;
    private bool _mutexOwned;

    public ExplorerABCApp(LaunchOptions options, Mutex? mutex)
    {
        _options = options;
        _mutex = mutex;
        _mutexOwned = mutex != null;
    }

    public int Run()
    {
        _app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        _app.Startup += OnStartup;
        _app.Exit += OnExit;
        _app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Error("dispatcher unhandled exception", e.Exception);
            e.Handled = true;
        };
        try
        {
            return _app.Run();
        }
        catch (Exception ex)
        {
            Log.Error("application run failed", ex);
            return 1;
        }
    }

    private void OnStartup(object sender, StartupEventArgs e)
    {
        try
        {
            _overlay = new OverlayWindow();
            _overlay.CreateOffscreen();
            _toast = new TargetToastWindow();
            _toast.CreateOffscreen();
            _bridge = new BridgeClient();
            _bridge.ExtractScript();

            _tray = new TrayIcon(showBalloon: !_options.ForceHwnd);
            _tray.RefreshRequested += () => _controller?.Refresh();
            _tray.ExitRequested += RequestExit;

            _controller = new ExplorerController(
                _bridge, _overlay, _toast, _options.Hwnd, _options.StateFile, _tray.SetStatus,
                autoSelect: !_options.NoSelect);

            _cts = new CancellationTokenSource();
            _ = _controller.RunAsync(_cts.Token);

            // Warm up the helper in the background so the first attach is quick.
            _ = Task.Run(async () =>
            {
                try
                {
                    await _bridge.PingAsync().ConfigureAwait(false);
                    Log.Info("bridge warm-up ping ok");
                }
                catch (Exception ex)
                {
                    Log.Warn($"bridge warm-up failed: {ex.Message}");
                }
            });

            Log.Info("startup complete");
        }
        catch (Exception ex)
        {
            Log.Error("startup failed", ex);
            RequestExit();
        }
    }

    private void RequestExit()
    {
        if (_exiting) return;
        _exiting = true;
        Log.Info("exit requested");
        try { _cts?.Cancel(); } catch { }
        try { _overlay?.HideBar(); } catch { }
        try { _toast?.HideToast(); } catch { }
        _ = CleanupAndShutdownAsync();
    }

    private async Task CleanupAndShutdownAsync()
    {
        try
        {
            if (_bridge != null) await _bridge.QuitAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Log.Warn($"bridge shutdown: {ex.Message}");
        }
        try { _controller?.Dispose(); } catch { }
        try { _tray?.Dispose(); } catch { }
        try { _toast?.Close(); } catch { }
        try { _overlay?.Close(); } catch { }
        try { _app?.Shutdown(); } catch { }
    }

    private void OnExit(object sender, ExitEventArgs e)
    {
        try { _cts?.Cancel(); } catch { }
        try { _tray?.Dispose(); } catch { }
        try
        {
            if (_mutexOwned) _mutex?.ReleaseMutex();
        }
        catch { }
        try { _mutex?.Dispose(); } catch { }
        Log.Info("exit complete");
    }
}
