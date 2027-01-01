using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows;
using Forms = System.Windows.Forms;

namespace WindowDimmer;

public partial class App : Application
{
    private EventWaitHandle? _activate;
    private RegisteredWaitHandle? _wait;
    private Settings _settings = null!;
    private Brightness _brightness = null!;
    private Shortcuts _input = null!;
    private DimmerPanel? _panel;
    private LevelPopup? _popup;
    private Forms.NotifyIcon _tray = null!;
    private Forms.ToolStripMenuItem _pause = null!;
    private bool _paused;
    private int _trayCount = -1;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        // WPF paints only small, static surfaces. Avoid keeping a second GPU
        // device for them. WebView2 and the native color effect render separately.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        base.OnStartup(e);
        bool background = e.Args.Contains("--background");
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset,
            @"Local\WindowDimmer.Open.v1", out bool first);
        if (!first)
        {
            if (!background) _activate.Set();
            Shutdown();
            return;
        }

        _settings = Settings.Load();
        _brightness = new Brightness();
        if (!background) CreatePanel();
        _input = new Shortcuts(Change);
        _brightness.Changed += UpdateTray;
        CreateTray();
        _brightness.Error += OnDimmingError;
        Configure();
        _wait = ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) =>
            Dispatcher.BeginInvoke(() => { if (!_exiting) OpenPanel(); }), null, Timeout.Infinite, false);
        if (!background) OpenPanel();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () =>
        {
            if (_exiting) return;
            if (_settings.ShowLevel && (_settings.Keys != Mods.None || _settings.Wheel != Mods.None))
                (_popup ??= new()).Prepare(_settings.Theme);
            _brightness.Prepare();
        });
    }

    private void CreatePanel()
    {
        var panel = new DimmerPanel(_brightness, _settings, openAtStartup: true);
        _panel = panel;
        MainWindow = panel;
        panel.SettingsChanged += Configure;
        panel.ExitRequested += Quit;
        panel.Closing += (_, args) =>
        {
            if (_exiting) return;
            args.Cancel = true;
            panel.Hide();
        };
    }

    private void OpenPanel(bool fromTray = false)
    {
        // The first panel can take time to construct. The user may have
        // switched to a different window before it is ready to activate.
        nint foreground = fromTray ? Native.GetForegroundWindow() : 0;
        if (_panel == null)
        {
            CreatePanel();
            _panel!.ShortcutStatus(_input.KeyboardReady, _input.MouseReady);
        }
        _panel.Open(foreground);
    }

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip
        {
            ShowImageMargin = false, Renderer = new TrayRenderer(_settings)
        };
        menu.Items.Add("Open Window Dimmer", null, (_, _) => OpenPanel(fromTray: true));
        _pause = new Forms.ToolStripMenuItem("Pause dimming", null, (_, _) => _brightness.SetPaused(!_brightness.Paused));
        menu.Items.Add(_pause);
        menu.Items.Add("Reset all", null, (_, _) => _brightness.Reset());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit Window Dimmer", null, (_, _) => Quit());
        foreach (Forms.ToolStripItem item in menu.Items)
            if (item is Forms.ToolStripMenuItem) item.Padding = new Forms.Padding(8, 5, 8, 5);
        using var resource = GetResourceStream(new Uri("pack://application:,,,/WindowDimmer;component/Dimmer.ico")).Stream;
        using var icon = new Icon(resource, 32, 32);
        _tray = new Forms.NotifyIcon
        {
            Icon = (Icon)icon.Clone(), Text = "Window Dimmer",
            ContextMenuStrip = menu, Visible = true
        };
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) OpenPanel(fromTray: true);
        };
    }

    private void Configure()
    {
        _input.Configure(_settings, _brightness.Paused);
        _panel?.ShortcutStatus(_input.KeyboardReady, _input.MouseReady);
    }

    private void Change(Target target, int delta)
    {
        if (_brightness.Paused || !target.Alive || _exiting) return;
        _brightness.Set(target, delta == 0 ? 100 : _brightness.Level(target) + delta);
        if (_settings.ShowLevel && _brightness.Warning.Length == 0)
            (_popup ??= new()).Display(target, _brightness.Level(target), _settings.Theme);
    }

    private void OnDimmingError(string message)
    {
        if (message.Length != 0) _popup?.Dismiss();
        UpdateTray();
    }

    private void UpdateTray()
    {
        int count = _brightness.Warning.Length > 0 ? -2 : _brightness.Count;
        if (_paused == _brightness.Paused && _trayCount == count) return;
        _trayCount = count;
        if (_paused != _brightness.Paused)
        {
            _paused = _brightness.Paused;
            _popup?.Dismiss();
            Configure();
        }
        _pause.Text = _paused ? "Resume dimming" : "Pause dimming";
        _tray.Text = _brightness.Warning.Length > 0 ? "Adjustment failed. Open Window Dimmer for details." :
            _paused ? "Window Dimmer · Paused" : $"Window Dimmer · {_brightness.Count} adjusted";
    }

    private void Quit()
    {
        _exiting = true;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        _wait?.Unregister(null);
        _activate?.Dispose();
        _input?.Dispose();
        _popup?.Close();
        if (_brightness != null)
        {
            _brightness.Changed -= UpdateTray;
            _brightness.Error -= OnDimmingError;
            _brightness.Dispose();
        }
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.ContextMenuStrip?.Dispose();
            _tray.Icon?.Dispose();
            _tray.Dispose();
        }
        base.OnExit(e);
    }
}
