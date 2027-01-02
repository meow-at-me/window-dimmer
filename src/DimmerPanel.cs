using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace WindowDimmer;

// Windows owns the window list, target validation, shortcuts and dimming. The WebView
// can send a small set of commands for the windows in the current panel only.
internal sealed class DimmerPanel : Window
{
    private readonly IPanelBrightness _brightness;
    private readonly Settings _settings;
    private readonly Func<List<WindowItem>> _windows;
    private readonly string? _preferencesFile;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(2) };
    // Keep a quick hide/reopen cheap, then release the browser process tree.
    private readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromSeconds(45) };
    private readonly DispatcherTimer _loading = new();
    private readonly Func<Task<CoreWebView2Environment>> _environment;
    private Task<CoreWebView2Environment>? _startupEnvironment;
    private readonly Dictionary<string, string?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Target, long> _rowIds = new();
    private readonly Dictionary<long, int> _sent = new();
    private readonly Dictionary<long, int> _changes = new();
    // Reuse the one immutable page across WebView lifetimes. Re-reading it on
    // every open would allocate several large strings, even for an empty list.
    private static readonly Lazy<string> Page = new(() =>
    {
        using var stream = typeof(DimmerPanel).Assembly.GetManifestResourceStream("panel.html")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });
    private long _nextRowId;
    private long _levelAck;
    private List<WindowItem> _items = [];
    private WebView2? _browser;
    private int _attempt;
    private BasicPanel? _basic;
    private bool _ready, _settingsOpen, _login, _pending;
    private bool _keysReady = true, _wheelReady = true;
    private bool _positioned;
    private bool? _appliedDark;
    private string _warning = "", _shortcuts = "";
    internal event Action? SettingsChanged;
    internal event Action? ExitRequested;
    internal CoreWebView2? Web => _browser?.CoreWebView2;
    internal bool Ready => _ready;

    public DimmerPanel(IPanelBrightness brightness, Settings settings, Func<List<WindowItem>>? windows = null,
        string? preferencesFile = null, Func<Task<CoreWebView2Environment>>? environment = null,
        TimeSpan? loadTimeout = null, bool openAtStartup = false)
    {
        _brightness = brightness;
        _settings = settings;
        _windows = windows ?? (() => WindowCatalog.List(_items));
        _preferencesFile = preferencesFile;
        _environment = environment ?? (() => CoreWebView2Environment.CreateAsync(null,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WindowDimmer", "WebView2")));
        // On an interactive launch the browser can start while the tray and
        // shortcuts are set up. A sign-in launch must not start any WebViews.
        if (openAtStartup)
        {
            try { _startupEnvironment = _environment(); }
            catch (Exception e) when (e is not OutOfMemoryException)
            { _startupEnvironment = Task.FromException<CoreWebView2Environment>(e); }
        }
        _loading.Interval = loadTimeout ?? TimeSpan.FromSeconds(12);
        _loading.Tick += (_, _) => { if (!_ready) UseBasicPanel(_attempt); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _basic != null) Hide(); };
        Title = "Window Dimmer";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        // A slow startup or a second launch can finish after the user has
        // started typing in another app. Only a direct tray click may activate.
        ShowActivated = false;
        Topmost = true;
        Width = 410;
        Height = 432;
        _brightness.Changed += ScheduleUpdate;
        _brightness.Error += Warn;
        _refresh.Tick += (_, _) => { if (!_settingsOpen) Reload(ifChanged: true); };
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
                SetBrowserActivity();
                _refresh.Start();
            }
            else
            {
                _refresh.Stop();
                _items.Clear();
                _rowIds.Clear();
                _sent.Clear();
                _changes.Clear();
                _icons.Clear();
                Push();
                _idle.Start();
                // Wait until WPF has hidden the child HWND before suspending it.
                Dispatcher.BeginInvoke(DispatcherPriority.Background, SetBrowserActivity);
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

    private async void SetBrowserActivity()
    {
        if (!_ready) return;
        try
        {
            if (Web is not { } browser) return;
            browser.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            if (!IsVisible) await browser.TrySuspendAsync();
            // WebView2 resumes automatically when the panel becomes visible.
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or NotImplementedException or NotSupportedException)
        {
            // Older runtimes and a browser that exited while hiding can skip
            // this hint. The idle timer still disposes the entire control.
        }
    }

    public void Open(nint foreground = 0)
    {
        if (IsVisible) { Fit(); ActivateFromTray(); return; }
        _settingsOpen = false;
        _login = Settings.AtLogin();
        _warning = _brightness.Warning.Length > 0 ? _brightness.Warning : _shortcuts;
        Native.GetCursorPos(out var point);
        var work = PanelPlacement.WorkArea(Native.MonitorFromPoint(point, 2));
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        Native.SetWindowPos(hwnd, Native.Topmost, work.Left + 2, work.Top + 2, 0, 0, Native.NoSize | Native.NoActivate);
        _positioned = true;
        ApplyAppearance();
        Reload();
        Show();
        Fit();
        ActivateFromTray();
        LoadBrowser();

        void ActivateFromTray()
        {
            if (foreground != 0 && Native.GetForegroundWindow() == foreground) Activate();
        }
    }

    private void ApplyAppearance()
    {
        bool useDark = Palette.IsDark(_settings.Theme);
        if (_appliedDark != useDark)
        {
            Palette.Apply(this, useDark ? Appearance.Dark : Appearance.Light);
            SetResourceReference(BackgroundProperty, "Canvas");
            _appliedDark = useDark;
        }
        // Native attributes belong to the HWND and can fail independently.
        var handle = new WindowInteropHelper(this).Handle;
        int dark = useDark ? 1 : 0, round = 2;
        Native.DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        Native.DwmSetWindowAttribute(handle, 33, ref round, sizeof(int));
    }

    internal void LoadBrowser()
    {
        if (_browser != null || _basic != null) { Push(); return; }
        int attempt = ++_attempt;
        // A retry can originate in WinForms or before WPF has entered its message loop.
        // Capture the dispatcher context for both WebView2 awaits and the error path.
        Dispatcher.BeginInvoke(() => StartBrowser(attempt));
    }

    private async void StartBrowser(int attempt)
    {
        if (attempt != _attempt || !IsVisible) return;
        _loading.Start();
        try
        {
            var browser = new WebView2
            {
                DefaultBackgroundColor = Palette.IsDark(_settings.Theme) ? Color.FromArgb(13, 13, 13) : Color.White,
                AllowExternalDrop = false
            };
            _browser = browser;
            Content = browser;
            var creation = _startupEnvironment ?? _environment();
            _startupEnvironment = null;
            var environment = await creation;
            if (attempt != _attempt) return;
            await browser.EnsureCoreWebView2Async(environment);
            if (attempt != _attempt) return;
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
            core.WebMessageReceived += (sender, e) =>
            {
                if (attempt == _attempt) Receive(sender, e);
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess) Dispatcher.BeginInvoke(() => UseBasicPanel(attempt));
            };
            core.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                    CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                    Dispatcher.BeginInvoke(() => UseBasicPanel(attempt));
            };
            core.NavigateToString(Page.Value);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            UseBasicPanel(attempt);
        }
    }

    private void UseBasicPanel(int attempt)
    {
        if (attempt != _attempt) return;
        ReleaseBrowser();
        if (!IsVisible) return;
        _settingsOpen = false;
        _basic = new BasicPanel(_brightness, () =>
        {
            ReleaseBrowser();
            LoadBrowser();
        }, Hide, () => ExitRequested?.Invoke());
        Content = _basic;
        Reload();
    }

    private void ReleaseBrowser()
    {
        ++_attempt;
        _loading.Stop();
        _idle.Stop();
        _ready = false;
        _levelAck = 0;
        _startupEnvironment = null;
        var old = _browser;
        _browser = null;
        _basic = null;
        Content = null;
        try { old?.Dispose(); }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            // An exited WebView2 process can no longer release its controller.
        }
    }

    private void Fit()
    {
        int extra = _warning == "" ? 0 : 60;
        int height = (_settingsOpen ? 548 : (_basic != null ? 204 : 128) + 76 * Math.Clamp(_items.Count, 2, 6)) + extra;
        if (!_positioned) { Height = height; return; }
        nint hwnd = new WindowInteropHelper(this).Handle;
        var work = PanelPlacement.WorkArea(Native.MonitorFromWindow(hwnd, 2));
        double scale = Math.Max(1, Native.GetDpiForWindow(hwnd) / 96d);
        Native.Rect? current = IsVisible && Native.GetWindowRect(hwnd, out var frame) ? frame : null;
        var bounds = PanelPlacement.Fit(work, current, scale, height);
        if (bounds == current) return;
        Width = bounds.Width / scale;
        Height = bounds.Height / scale;
        Native.SetWindowPos(hwnd, 0, bounds.Left, bounds.Top, bounds.Width, bounds.Height, Native.NoZOrder | Native.NoActivate);
    }

    internal void Reload(bool ifChanged = false)
    {
        // Keep rows stable while open even when the foreground window changes.
        var current = _windows();
        if (ifChanged && _items.SequenceEqual(current)) { Fit(); return; }
        // There is no prior order to preserve on first open or after hiding.
        List<WindowItem> ordered;
        if (_items.Count == 0) ordered = [.. current];
        else
        {
            var indices = _items.Select((w, i) => (w.Target, i)).ToDictionary(x => x.Target, x => x.i);
            ordered = current.OrderBy(w => indices.GetValueOrDefault(w.Target, int.MaxValue)).ToList();
        }
        if (ifChanged && _items.SequenceEqual(ordered)) { Fit(); return; }
        _items = ordered;
        if (_icons.Count != 0)
        {
            var paths = _items.Select(item => item.IconPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var path in _icons.Keys)
                if (!paths.Contains(path)) _icons.Remove(path);
        }
        // A closed window's handle can be recycled while a slider message is in flight.
        var active = _items.Select(w => w.Target).ToHashSet();
        foreach (var old in _rowIds.Keys.Where(t => !active.Contains(t)).ToList()) _rowIds.Remove(old);
        foreach (var target in active)
            if (!_rowIds.ContainsKey(target)) _rowIds.Add(target, ++_nextRowId);
        Fit();
        // Open resumes the hidden browser and sends the complete list in
        // LoadBrowser. Avoid serializing the same titles and icons twice.
        if (IsVisible || _basic != null) Push();
    }

    private string? IconFor(string? path)
    {
        if (path == null || path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        if (_icons.TryGetValue(path, out string? cached)) return cached;
        try
        {
            if (WindowCatalog.MediaPlayerIcon(path) is { } logo) return _icons[path] = logo;
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null) return null;
            using var bitmap = icon.ToBitmap();
            using var memory = new MemoryStream();
            bitmap.Save(memory, ImageFormat.Png);
            return _icons[path] = "data:image/png;base64," + Convert.ToBase64String(memory.GetBuffer(), 0, (int)memory.Length);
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
            Push(levelsOnly: true);
        });
    }

    private void Push(bool levelsOnly = false)
    {
        if (_basic != null)
        {
            _basic.Sync(_items, _warning);
            return;
        }
        if (!_ready) return;
        if (!levelsOnly) _sent.Clear();
        _changes.Clear();
        foreach (var item in _items)
        {
            long id = _rowIds[item.Target];
            int level = _brightness.Level(item.Target);
            if (_sent.TryGetValue(id, out int previous) && previous == level) continue;
            _sent[id] = level;
            if (levelsOnly) _changes[id] = level;
        }
        var state = new
        {
            ack = _levelAck,
            theme = _settings.Theme.ToString(), dark = Palette.IsDark(_settings.Theme),
            wheel = Settings.Label(_settings.Wheel), keys = Settings.Label(_settings.Keys),
            keysReady = _keysReady, wheelReady = _wheelReady,
            indicator = _settings.ShowLevel, login = _login, paused = _brightness.Paused,
            settings = _settingsOpen, warning = _warning, count = _brightness.Count,
            // Avoid serializing every title and PNG for each step of a drag.
            levels = levelsOnly ? _changes : null,
            windows = levelsOnly ? null : _items.Select(item => new
            {
                id = _rowIds[item.Target], app = item.App, title = item.Title,
                level = _sent[_rowIds[item.Target]], icon = IconFor(item.IconPath)
            })
        };
        try { Web?.PostWebMessageAsJson(JsonSerializer.Serialize(state)); }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            int attempt = _attempt;
            Dispatcher.BeginInvoke(() => UseBasicPanel(attempt));
        }
    }

    private sealed record Command(string? action, long id, int? value, string? option, long? seq = null);

    private void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.Source != "about:blank") return;
        Command? cmd;
        try { cmd = JsonSerializer.Deserialize<Command>(e.WebMessageAsJson); }
        catch (JsonException) { return; }
        if (cmd == null) return;
        if (cmd.action == "ready")
        {
            _loading.Stop();
            _ready = true;
            Push();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, SetBrowserActivity);
            return;
        }
        if (!IsVisible || !_ready) return;
        if (cmd.action is "indicator" or "login" && cmd.value is not (0 or 1)) return;
        switch (cmd.action)
        {
            case "level":
                if (cmd.seq is long seq && (seq <= _levelAck || seq > 9_007_199_254_740_991L)) return;
                if (cmd.value is not int level || level is < 10 or > Brightness.Maximum || level % 5 != 0) return;
                var item = _items.Find(w => _rowIds[w.Target] == cmd.id);
                if (item == null) return;
                if (!_brightness.Paused) _brightness.Set(item.Target, level);
                if (cmd.seq is long processed)
                {
                    // Even a rejected or unchanged level needs a reply. Keep the existing batching.
                    _levelAck = processed;
                    ScheduleUpdate();
                }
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
                if (!Enum.TryParse(cmd.option, out Appearance theme) || !Enum.IsDefined(theme) || theme.ToString() != cmd.option) return;
                _settings.Theme = theme;
                ApplyAppearance();
                break;
            case "wheel":
            case "keys":
                var options = Settings.Choices.Where(m => Settings.Label(m) == cmd.option).ToArray();
                if (options.Length != 1) return;
                if (cmd.action == "wheel") _settings.Wheel = options[0];
                else _settings.Keys = options[0];
                break;
            case "indicator": _settings.ShowLevel = cmd.value == 1; break;
            case "login":
                if (!Settings.SetAtLogin(cmd.value == 1)) Warn("Could not update your startup shortcut.");
                _login = Settings.AtLogin();
                Push();
                return;
            default: return;
        }
        SettingsChanged?.Invoke();
        const string saveError = "Unable to save settings. Changes will last until you quit.";
        if (!_settings.Save(_preferencesFile)) Warn(saveError);
        else if (_warning == saveError) Warn(_brightness.Warning);
        Push();
    }

    internal void ShortcutStatus(bool keyboard, bool mouse)
    {
        _keysReady = keyboard;
        _wheelReady = mouse;
        _shortcuts = !keyboard && !mouse ? "Keyboard and wheel shortcuts unavailable. You can still use the sliders."
            : !keyboard ? "Keyboard shortcut unavailable. Choose a different combination in Settings."
            : !mouse ? "Wheel shortcut unavailable. You can still use the sliders." : "";
        Warn(_brightness.Warning);
    }

    private void Warn(string warning)
    {
        _warning = warning.Length > 0 ? warning : _shortcuts;
        Fit();
        ScheduleUpdate();
    }
}
