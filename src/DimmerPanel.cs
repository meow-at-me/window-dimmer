using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace WindowDimmer;

// Windows owns the window list, target validation, shortcuts and dimming. The WebView
// can send a small set of commands for the windows in the current panel only.
internal sealed class DimmerPanel : Window
{
    private readonly Brightness _brightness;
    private readonly Settings _settings;
    private readonly Func<List<WindowItem>> _windows;
    private readonly string? _preferencesFile;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromSeconds(45) };
    private readonly Dictionary<string, string?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private List<WindowItem> _items = [];
    private WebView2? _browser;
    private bool _ready, _settingsOpen, _login, _pending;
    private double _maxHeight = 800;
    private string _warning = "", _shortcuts = "";
    internal event Action? SettingsChanged;
    internal event Action? ExitRequested;
    internal CoreWebView2? Web => _browser?.CoreWebView2;
    internal bool Ready => _ready;

    public DimmerPanel(Brightness brightness, Settings settings, Func<List<WindowItem>>? windows = null,
        string? preferencesFile = null)
    {
        _brightness = brightness;
        _settings = settings;
        _windows = windows ?? WindowCatalog.List;
        _preferencesFile = preferencesFile;
        Title = "Window Dimmer";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 410;
        Height = 432;
        _brightness.Changed += ScheduleUpdate;
        _brightness.Error += Warn;
        _refresh.Tick += (_, _) => { if (!_settingsOpen) Reload(); };
        _idle.Tick += (_, _) => ReleaseBrowser();
        Deactivated += (_, _) =>
        {
            // Moving focus into the embedded browser can deactivate the WPF window.
            // Only an actual click outside the panel should dismiss it.
            if (!IsVisible || (Native.GetAsyncKeyState(1) >= 0 && Native.GetAsyncKeyState(2) >= 0)) return;
            var handle = new WindowInteropHelper(this).Handle;
            if (!Native.GetCursorPos(out var pointer) || !Native.GetWindowRect(handle, out var frame)) return;
            if (pointer.X < frame.Left || pointer.X >= frame.Right ||
                pointer.Y < frame.Top || pointer.Y >= frame.Bottom) Hide();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                _idle.Stop();
                _refresh.Start();
            }
            else
            {
                _refresh.Stop();
                _items.Clear();
                _icons.Clear();
                Push();
                _idle.Start();
            }
        };
        Closed += (_, _) =>
        {
            _brightness.Changed -= ScheduleUpdate;
            _brightness.Error -= Warn;
            _refresh.Stop();
            ReleaseBrowser();
        };
    }

    public void Open()
    {
        if (IsVisible) { Activate(); return; }
        _settingsOpen = false;
        _login = Settings.AtLogin();
        _warning = _shortcuts;
        Native.GetCursorPos(out var point);
        var work = Native.Monitor(Native.MonitorFromPoint(point, 2)).Work;
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        Native.SetWindowPos(hwnd, Native.Topmost, work.Left + 2, work.Top + 2, 0, 0, Native.NoSize | Native.NoActivate);
        double scale = Math.Max(1, Native.GetDpiForWindow(hwnd) / 96d);
        Width = Math.Min(410, Math.Max(345, work.Width / scale - 24));
        _maxHeight = Math.Max(240, work.Height / scale - 24);
        ApplyAppearance();
        Reload();
        int x = work.Right - (int)Math.Round((Width + 12) * scale);
        int y = work.Bottom - (int)Math.Round((Height + 12) * scale);
        Native.SetWindowPos(hwnd, Native.Topmost, x, y, 0, 0, Native.NoSize | Native.NoActivate);
        Show();
        Activate();
        LoadBrowser();
    }

    private void ApplyAppearance()
    {
        Palette.Apply(this, _settings.Theme);
        SetResourceReference(BackgroundProperty, "Canvas");
        var handle = new WindowInteropHelper(this).Handle;
        int dark = Palette.IsDark(_settings.Theme) ? 1 : 0, round = 2;
        Native.DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        Native.DwmSetWindowAttribute(handle, 33, ref round, sizeof(int));
    }

    internal async void LoadBrowser()
    {
        if (_browser != null) { Push(); return; }
        var browser = new WebView2
        {
            DefaultBackgroundColor = Palette.IsDark(_settings.Theme) ? Color.FromArgb(13, 13, 13) : Color.White,
            AllowExternalDrop = false
        };
        _browser = browser;
        Content = browser;
        try
        {
            string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WindowDimmer", "WebView2");
            var environment = await CoreWebView2Environment.CreateAsync(null, profile);
            if (_browser != browser) return;
            await browser.EnsureCoreWebView2Async(environment);
            if (_browser != browser) return;
            var core = browser.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = true;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            // NavigateToString can raise a data: navigation with about:blank as its document URI.
            bool initialDocument = true;
            core.NavigationStarting += (_, e) =>
            {
                e.Cancel = !initialDocument || !(e.Uri == "about:blank" || e.Uri.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase));
                initialDocument = false;
            };
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.WebMessageReceived += Receive;
            using var stream = typeof(DimmerPanel).Assembly.GetManifestResourceStream("panel.html")!;
            using var reader = new StreamReader(stream);
            core.NavigateToString(reader.ReadToEnd());
        }
        catch (Exception e)
        {
            if (_browser != browser) return;
            ReleaseBrowser();
            var message = new TextBlock
            {
                Text = "Window Dimmer needs Microsoft Edge WebView2 to show its controls. " +
                    "Install or repair the WebView2 Runtime, then reopen this panel. " +
                    "Shortcuts and the tray menu still work.\n\n" + e.GetType().Name,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24), FontSize = 14
            };
            message.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            Content = message;
        }
    }

    private void ReleaseBrowser()
    {
        _idle.Stop();
        _ready = false;
        var old = _browser;
        _browser = null;
        if (old != null)
        {
            Content = null;
            old.Dispose();
        }
    }

    private void Fit()
    {
        int extra = _warning == "" ? 0 : 60;
        double height = Math.Min(_maxHeight, (_settingsOpen ? 548 : 128 + 76 * Math.Clamp(_items.Count, 2, 6)) + extra);
        if (Math.Abs(height - Height) < 0.1) return;
        if (IsVisible)
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            var work = Native.Monitor(Native.MonitorFromWindow(hwnd, 2)).Work;
            double scale = Native.GetDpiForWindow(hwnd) / 96d;
            if (Native.GetWindowRect(hwnd, out var frame))
            {
                int y = Math.Max(work.Top, frame.Bottom - (int)Math.Round(height * scale));
                Native.SetWindowPos(hwnd, 0, frame.Left, y, 0, 0, Native.NoZOrder | Native.NoSize | Native.NoActivate);
            }
        }
        Height = height;
    }

    internal void Reload()
    {
        // Keep rows stable while open even when the foreground window changes.
        var current = _windows();
        var indices = _items.Select((w, i) => (w.Target, i)).ToDictionary(x => x.Target, x => x.i);
        _items = current.OrderBy(w => indices.GetValueOrDefault(w.Target, int.MaxValue)).ToList();
        Fit();
        Push();
    }

    private string? IconFor(string? path)
    {
        if (path == null || path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        if (_icons.TryGetValue(path, out string? cached)) return cached;
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null) return null;
            using var bitmap = icon.ToBitmap();
            using var memory = new MemoryStream();
            bitmap.Save(memory, ImageFormat.Png);
            return _icons[path] = "data:image/png;base64," + Convert.ToBase64String(memory.ToArray());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Runtime.InteropServices.ExternalException)
        { return _icons[path] = null; }
    }

    private void ScheduleUpdate()
    {
        if (_pending || !IsVisible) return;
        _pending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _pending = false;
            Push();
        });
    }

    private void Push()
    {
        if (!_ready || Web is not { } core) return;
        var state = new
        {
            theme = _settings.Theme.ToString(), dark = Palette.IsDark(_settings.Theme),
            wheel = Settings.Label(_settings.Wheel), keys = Settings.Label(_settings.Keys),
            indicator = _settings.ShowLevel, login = _login, paused = _brightness.Paused,
            settings = _settingsOpen, warning = _warning, count = _brightness.Count,
            windows = _items.Select(item => new
            {
                id = item.Target.Hwnd.ToInt64(), app = item.App, title = item.Title,
                level = _brightness.Level(item.Target), icon = IconFor(item.IconPath)
            })
        };
        core.PostWebMessageAsJson(JsonSerializer.Serialize(state));
    }

    private sealed record Command(string? action, long id, int value, string? option);

    private void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.Source != "about:blank") return;
        Command? cmd;
        try { cmd = JsonSerializer.Deserialize<Command>(e.WebMessageAsJson); }
        catch (JsonException) { return; }
        if (cmd == null) return;
        if (cmd.action == "ready")
        {
            _ready = true;
            Push();
            return;
        }
        if (!IsVisible || !_ready) return;
        switch (cmd.action)
        {
            case "level":
                if (_brightness.Paused || cmd.value is < 10 or > 100 || cmd.value % 5 != 0) return;
                var item = _items.Find(w => w.Target.Hwnd.ToInt64() == cmd.id);
                if (item != null) _brightness.Set(item.Target, cmd.value);
                return;
            case "pause": _brightness.SetPaused(!_brightness.Paused); return;
            case "reset": _brightness.Reset(); return;
            case "settings": _settingsOpen = true; Fit(); Push(); return;
            case "back": _settingsOpen = false; Reload(); return;
            case "hide": Hide(); return;
            case "quit": Dispatcher.BeginInvoke(() => ExitRequested?.Invoke()); return;
            case "drag":
                Dispatcher.BeginInvoke(() =>
                {
                    if (IsVisible && Native.GetAsyncKeyState(1) < 0)
                    {
                        Native.ReleaseCapture();
                        Native.SendMessage(new WindowInteropHelper(this).Handle, 0xA1, 2, 0);
                    }
                });
                return;
            case "theme":
                if (!Enum.TryParse(cmd.option, out Appearance theme) || !Enum.IsDefined(theme)) return;
                _settings.Theme = theme;
                ApplyAppearance();
                break;
            case "wheel":
            case "keys":
                var options = Settings.Choices.Where(m => Settings.Label(m) == cmd.option).ToArray();
                if (options.Length != 1) return;
                if (cmd.action == "wheel") _settings.Wheel = options[0];
                else _settings.Keys = options[0];
                SettingsChanged?.Invoke();
                break;
            case "indicator": _settings.ShowLevel = cmd.value == 1; break;
            case "login":
                if (!Settings.SetAtLogin(cmd.value == 1)) Warn("Could not update your startup shortcut.");
                _login = Settings.AtLogin();
                Push();
                return;
            default: return;
        }
        if (!_settings.Save(_preferencesFile)) Warn("Unable to save settings. Changes will last until you quit.");
        Push();
    }

    internal void ShortcutStatus(bool keyboard, bool mouse)
    {
        _shortcuts = !keyboard ? "Keyboard shortcut unavailable. Choose a different combination in Settings."
            : !mouse ? "Wheel shortcut unavailable. You can still use the sliders." : "";
        Warn(_shortcuts);
    }

    private void Warn(string warning)
    {
        _warning = warning;
        Fit();
        ScheduleUpdate();
    }
}
