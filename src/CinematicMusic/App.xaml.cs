using System.Windows;
using System.Windows.Threading;
using CinematicMusic.Services;

namespace CinematicMusic;

public partial class App : Application
{
    private SingleInstance? _instance;
    private AppController? _controller;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instance = new SingleInstance();
        if (!_instance.IsFirst)
        {
            // Already running: ask the existing instance to show its displays.
            _instance.SignalFirstInstance();
            Shutdown();
            return;
        }

        DisablePowerThrottling();
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Unhandled (domain)", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task", args.Exception);
            args.SetObserved();
        };

        _controller = new AppController(Dispatcher);
        _instance.ListenForActivation(Dispatcher, () => _controller?.ShowFromUser());

        var launchedAtStartup = e.Args.Any(a => string.Equals(a, "--startup", StringComparison.OrdinalIgnoreCase));
        try
        {
            await _controller.StartAsync(launchedAtStartup);
        }
        catch (Exception ex)
        {
            Log.Error("Startup failed", ex);
            MessageBox.Show($"Cinematic Music could not start:\n\n{ex.Message}", "Cinematic Music", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <summary>
    /// Opt out of Windows 11 background throttling (EcoQoS / timer coalescing). The displays must
    /// keep updating while another app has focus, e.g. when the next song starts by itself.
    /// </summary>
    private static void DisablePowerThrottling()
    {
        try
        {
            var state = new Interop.NativeMethods.PROCESS_POWER_THROTTLING_STATE
            {
                Version = 1,
                ControlMask = Interop.NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED |
                              Interop.NativeMethods.PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION,
                StateMask = 0, // 0 = throttling OFF for the controlled policies
            };
            Interop.NativeMethods.SetProcessInformation(Interop.NativeMethods.GetCurrentProcess(),
                Interop.NativeMethods.ProcessPowerThrottling, ref state,
                (uint)System.Runtime.InteropServices.Marshal.SizeOf<Interop.NativeMethods.PROCESS_POWER_THROTTLING_STATE>());
        }
        catch
        {
            // Older Windows: nothing to opt out of.
        }
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Keep the visualizer alive: log and continue rather than crash mid-song.
        Log.Error($"Unhandled UI exception: {e.Exception}");
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }
}
