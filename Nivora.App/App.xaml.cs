using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Nivora.App.Services;
using Nivora.App.ViewModels;

namespace Nivora.App;

public partial class App : Application
{
    private const string MutexName = "NIVORA.SingleInstance.v1";
    private const string ActivateEventName = "NIVORA.Activate.v1";
    private Mutex? _mutex;
    private EventWaitHandle? _activateEvent;
    private AppServices? _services;
    private TrayService? _tray;
    private MainWindow? _window;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogCrash(args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => { LogCrash(args.Exception); args.SetObserved(); };

        // Single instance: a second launch brings the running window to front.
        bool elevatedRestart = e.Args.Contains("--elevated-restart");
        _mutex = new Mutex(true, MutexName, out bool created);
        if (!created)
        {
            if (elevatedRestart)
            {
                try { created = _mutex.WaitOne(TimeSpan.FromSeconds(8)); } catch (AbandonedMutexException) { created = true; }
            }
            if (!created)
            {
                try { EventWaitHandle.OpenExisting(ActivateEventName).Set(); } catch { }
                Shutdown();
                return;
            }
        }
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        var waiter = new Thread(() =>
        {
            while (_activateEvent.WaitOne())
            {
                if (_exiting) return;
                Dispatcher.BeginInvoke(ShowMainWindow);
            }
        }) { IsBackground = true, Name = "NIVORA activation" };
        waiter.Start();

        _services = new AppServices();
        Motion.SetUserEnabled(_services.Settings.AnimationsEnabled);
        ApplyAccent(_services.Settings.AccentTheme);

        var vm = new MainViewModel(_services);
        _tray = new TrayService(ShowMainWindow, ExitApplication);
        _tray.Visible = _tray.TrayModeActive = _services.Settings.TrayModeEnabled;
        vm.Settings.AppearanceChanged += () =>
        {
            _tray.Visible = _tray.TrayModeActive = _services.Settings.TrayModeEnabled;
            _window?.ApplyAppearance();
        };
        vm.SensorsDispatched += f => OnSensorsForTray(f);

        _window = new MainWindow(vm, _services);
        _window.Closing += (_, args) =>
        {
            if (_exiting) return;
            if (_services.Settings.TrayModeEnabled)
            {
                args.Cancel = true;
                _window.Hide();
                _services.Hub.ProcessesVisible = false;
            }
            else
            {
                args.Cancel = true;
                ExitApplication();
            }
        };
        MainWindow = _window;
        _window.Show();
        _services.Hub.Start();
    }

    private void OnSensorsForTray(Infrastructure.Monitoring.SensorFrame f)
    {
        if (_tray is null || _services is null) return;
        var s = _services.Settings;
        var gpu = f.Gpus.FirstOrDefault();
        _tray.SetTooltip($"NIVORA · CPU {Fmt.Percent(f.Cpu?.TotalLoad)} · GPU {Fmt.Percent(gpu?.LoadPercent)} · RAM {Fmt.Percent(f.Memory?.UsedPercent)}");
        if (!s.NotificationsEnabled) return;
        var cooldown = TimeSpan.FromMinutes(Math.Max(1, s.NotificationCooldownMinutes));
        if (f.Cpu?.PackageTemperatureC is double ct && ct >= s.CpuTempCriticalC)
            _tray.Notify("cpu-temp", "Высокая температура процессора", $"{ct:0} °C — выше порога {s.CpuTempCriticalC:0} °C.", cooldown);
        foreach (var g in f.Gpus)
            if (g.TemperatureC is double gt && gt >= s.GpuTempCriticalC)
                _tray.Notify("gpu-temp-" + g.Id, "Высокая температура видеокарты", $"{g.Name}: {gt:0} °C — выше порога {s.GpuTempCriticalC:0} °C.", cooldown);
        if (_services.Hub.LastIo is { } io)
            foreach (var d in io.Disks)
                if (d.TemperatureC is double dt && dt >= s.DiskTempCriticalC)
                    _tray.Notify("disk-temp-" + d.Index, "Высокая температура накопителя", $"{d.Model}: {dt:0} °C — выше порога {s.DiskTempCriticalC:0} °C.", cooldown);
    }

    public void ShowMainWindow()
    {
        if (_window is null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _window.Topmost = true;
        _window.Topmost = false;
    }

    public void ExitApplication()
    {
        if (_exiting) return;
        _exiting = true;
        try { _window?.Close(); } catch { }
        _tray?.Dispose();
        try { _services?.Dispose(); } catch { }
        try { _activateEvent?.Set(); } catch { }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Switches the accent family (Settings → Акцент). Values stay inside the NIVORA palette.</summary>
    public static void ApplyAccent(string accent)
    {
        var (main, strong, soft) = accent switch
        {
            "Indigo" => ("#4A5578", "#333B54", "#E1E4EE"),
            "Shu" => ("#B54C50", "#A63B42", "#F3DADA"),
            _ => ("#C2667D", "#A63B42", "#F4DCE2"),
        };
        var res = Current.Resources;
        res["AccentBrush"] = Frozen(main);
        res["AccentStrongBrush"] = Frozen(strong);
        res["AccentSoftBrush"] = Frozen(soft);
    }

    private static SolidColorBrush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash(e.Exception);
        e.Handled = true; // one failing component must not close the monitor
        try { Ui.Toast("Внутренняя ошибка: " + e.Exception.Message, true); } catch { }
    }

    private static void LogCrash(Exception? ex)
    {
        if (ex is null) return;
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NIVORA");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "errors.log"), $"[{DateTime.Now:O}] {ex}\n\n");
        }
        catch { }
    }
}
