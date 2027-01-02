using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace WindowDimmer;

internal sealed partial class DimmerPanel : Window
{
    private readonly IPanelBrightness _brightness;
    private readonly Settings _settings;
    private readonly Func<List<WindowItem>> _windows;
    private readonly string? _preferencesFile;
    private readonly DispatcherTimer _refresh = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromSeconds(2) };
    private readonly ObservableCollection<Row> _rows = [];
    private readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private List<WindowItem> _items = [];
    private bool _pending, _settingsOpen, _dark, _saveFailed, _startupFailed;
    private bool _syncingSwitches;
    private bool _keysReady = true, _wheelReady = true;
    internal event Action? SettingsChanged;
    internal event Action? ExitRequested;

    // Keep the host's constructor contract. No browser needs preloading on launch.
    internal DimmerPanel(IPanelBrightness brightness, Settings settings, Func<List<WindowItem>>? windows = null,
        string? preferencesFile = null, bool openAtStartup = false)
    {
        _brightness = brightness;
        _settings = settings;
        _windows = windows ?? (() => WindowCatalog.List(_items));
        _preferencesFile = preferencesFile;
        InitializeComponent();
        Rows.ItemsSource = _rows;
        Pause.Click += (_, _) => brightness.SetPaused(!brightness.Paused);
        ResetAll.Click += (_, _) => brightness.Reset();
        Quit.Click += (_, _) => Dispatcher.BeginInvoke(() => ExitRequested?.Invoke());
        Dismiss.Click += (_, _) => Hide();
        Options.Click += (_, _) => SetPage(true);
        Back.Click += (_, _) => SetPage(false);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (_settingsOpen) SetPage(false);
            else Hide();
        };

        Choices(Themes, Enum.GetValues<Appearance>(), settings.Theme, a => a.ToString(), theme =>
        {
            settings.Theme = theme;
            SettingsChanged?.Invoke();
            ApplyAppearance();
        });
        Choices(WheelKeys, Settings.Choices, settings.Wheel, Settings.Label, value =>
        {
            settings.Wheel = value;
            SettingsChanged?.Invoke();
        });
        Choices(PageKeys, Settings.Choices, settings.Keys, Settings.Label, value =>
        {
            settings.Keys = value;
            SettingsChanged?.Invoke();
        });
        // UI Automation can toggle the state without raising Click. Observe the
        // same state changes for automation, mouse and keyboard exactly once.
        Indicator.Checked += SwitchChanged;
        Indicator.Unchecked += SwitchChanged;
        SignIn.Checked += SwitchChanged;
        SignIn.Unchecked += SwitchChanged;

        brightness.Changed += ScheduleUpdate;
        brightness.Error += OnError;
        _refresh.Tick += (_, _) =>
        {
            if (_settings.Theme == Appearance.System && _dark != Palette.IsDark(_settings.Theme))
                ApplyAppearance();
            if (!_settingsOpen) Reload();
        };
        Deactivated += (_, _) =>
        {
            if (!IsVisible || (Native.GetAsyncKeyState(1) >= 0 && Native.GetAsyncKeyState(2) >= 0)) return;
            if (!Native.GetCursorPos(out var pointer) || !Native.GetWindowRect(Handle, out var frame)) return;
            if (pointer.X < frame.Left || pointer.X >= frame.Right ||
                pointer.Y < frame.Top || pointer.Y >= frame.Bottom) Hide();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { _refresh.Start(); return; }
            _refresh.Stop();
            _rows.Clear();
            _items = [];
            _icons.Clear();
            ListScroll.ScrollToHome();
        };
        Closed += (_, _) =>
        {
            _refresh.Stop();
            brightness.Changed -= ScheduleUpdate;
            brightness.Error -= OnError;
        };
    }

    private nint Handle => new WindowInteropHelper(this).Handle;

    internal void Open(nint foreground = 0)
    {
        if (!IsVisible)
        {
            Native.GetCursorPos(out var point);
            var work = PanelPlacement.WorkArea(Native.MonitorFromPoint(point, 2));
            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            Native.SetWindowPos(hwnd, Native.Topmost, work.Left + 2, work.Top + 2, 0, 0,
                Native.NoSize | Native.NoActivate);
            ApplyAppearance();
            SetPage(false);
            Show();
        }
        Fit();
        if (foreground != 0 && Native.GetForegroundWindow() == foreground) Activate();
    }

    private void SetPage(bool settings)
    {
        bool focus = IsActive && IsKeyboardFocusWithin;
        _settingsOpen = settings;
        Heading.Text = settings ? "Settings" : "Window Dimmer";
        Back.Visibility = Preferences.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
        WindowsPage.Visibility = Options.Visibility = Pause.Visibility = Logo.Visibility =
            settings ? Visibility.Collapsed : Visibility.Visible;
        if (settings)
        {
            SyncSwitches();
            Preferences.ScrollToHome();
            UpdateControls();
            Fit();
        }
        else Reload();
        if (focus) (settings ? Back : Options).Focus();
    }

    private void SyncSwitches(bool? requestedSignIn = null)
    {
        // Opening Settings only reads the current values. Keep the guard in
        // place through the shell call and any rollback after a failed write.
        if (_syncingSwitches) return;
        _syncingSwitches = true;
        try
        {
            if (requestedSignIn is bool enabled) _startupFailed = !Settings.SetAtLogin(enabled);
            SignIn.IsChecked = Settings.AtLogin();
            Indicator.IsChecked = _settings.ShowLevel;
        }
        finally { _syncingSwitches = false; }
    }

    private void SwitchChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingSwitches || !IsVisible || !_settingsOpen || sender != e.OriginalSource ||
            sender is not CheckBox box || box.IsChecked is not bool value) return;
        if (box == Indicator && value != _settings.ShowLevel)
        {
            _settings.ShowLevel = value;
            SettingsChanged?.Invoke();
            Save();
        }
        else if (box == SignIn)
        {
            SyncSwitches(value);
            UpdateControls();
        }
    }

    private void MovePanel(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void Fit()
    {
        nint hwnd = Handle;
        if (hwnd == 0) return;
        int height = (_settingsOpen ? 548 : 128 + 76 * Math.Clamp(_rows.Count, 2, 6)) +
            (Warning.Text.Length == 0 ? 0 : 60);
        var work = PanelPlacement.WorkArea(Native.MonitorFromWindow(hwnd, 2));
        double scale = Math.Max(1, Native.GetDpiForWindow(hwnd) / 96d);
        Native.Rect? current = IsVisible && Native.GetWindowRect(hwnd, out var frame) ? frame : null;
        var bounds = PanelPlacement.Fit(work, current, scale, height);
        if (bounds == current) return;
        Width = bounds.Width / scale;
        Height = bounds.Height / scale;
        Native.SetWindowPos(hwnd, 0, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
            Native.NoZOrder | Native.NoActivate);
    }

    private void ApplyAppearance()
    {
        Palette.Apply(this, _settings.Theme);
        _dark = Palette.IsDark(_settings.Theme);
        int dark = _dark ? 1 : 0, round = 2;
        Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        Native.DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    private void Choices<T>(UniformGrid group, T[] values, T current, Func<T, string> label, Action<T> apply)
    {
        foreach (T value in values)
        {
            var option = new RadioButton { Content = label(value), IsChecked = EqualityComparer<T>.Default.Equals(value, current) };
            AutomationProperties.SetName(option, $"{AutomationProperties.GetName(group)}, {option.Content}");
            AutomationProperties.SetAutomationId(option, $"{group.Name}_{value}");
            option.IsTabStop = option.IsChecked == true;
            option.Checked += (_, _) =>
            {
                foreach (RadioButton item in group.Children) item.IsTabStop = item == option;
                apply(value);
                Save();
            };
            group.Children.Add(option);
        }
        group.PreviewKeyDown += (_, e) =>
        {
            if (e.OriginalSource is not RadioButton currentOption) return;
            int i = group.Children.IndexOf(currentOption), n = group.Children.Count;
            int index = e.Key switch
            {
                Key.Left or Key.Up => (i + n - 1) % n,
                Key.Right or Key.Down => (i + 1) % n,
                Key.Home => 0, Key.End => n - 1, _ => -1
            };
            if (index < 0) return;
            e.Handled = true;
            var next = (RadioButton)group.Children[index];
            next.Focus();
            next.IsChecked = true;
        };
    }

    private void Save()
    {
        _saveFailed = !_settings.Save(_preferencesFile);
        UpdateControls();
    }

    internal void ShortcutStatus(bool keyboard, bool mouse)
    {
        _keysReady = keyboard;
        _wheelReady = mouse;
        if (IsVisible) ScheduleUpdate();
    }

    private void OnError(string _) => ScheduleUpdate();

    private void ScheduleUpdate()
    {
        if (_pending || !IsVisible) return;
        _pending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _pending = false;
            if (!IsVisible) return;
            foreach (var row in _rows) row.Refresh();
            UpdateControls();
        });
    }

    private void UpdateControls()
    {
        bool paused = _brightness.Paused;
        Pause.Content = paused ? "\uE768" : "\uE769";
        AutomationProperties.SetName(Pause, paused ? "Resume dimming" : "Pause dimming");
        ResetAll.IsEnabled = _brightness.Count != 0 || paused;
        Rows.IsEnabled = !paused;
        bool wheel = _wheelReady && _settings.Wheel != Mods.None;
        bool keys = _keysReady && _settings.Keys != Mods.None;
        Hint.Text = _settingsOpen ? "Window Dimmer 0.1.3" : paused ? "Dimming paused"
            : wheel ? Settings.Label(_settings.Wheel) + " + Scroll"
            : keys ? Settings.Label(_settings.Keys) + " + PgUp / PgDn" : $"{_brightness.Count} adjusted";
        Hint.ToolTip = _settingsOpen || paused ? null : wheel ? "Middle-click with the same keys to reset."
            : keys ? "Press Home with the same keys to reset." : null;

        string message = _brightness.Warning.Length > 0 ? _brightness.Warning
            : _saveFailed ? "Unable to save settings. Changes will last until you quit."
            : _startupFailed ? "Could not update your startup shortcut."
            : !_keysReady && !_wheelReady ? "Keyboard and wheel shortcuts unavailable. You can still use the sliders."
            : !_keysReady ? "Keyboard shortcut unavailable. Choose a different combination in Settings."
            : !_wheelReady ? "Wheel shortcut unavailable. You can still use the sliders." : "";
        if (message == Warning.Text) return;
        Warning.Text = message;
        Warning.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Fit();
        if (IsVisible && message.Length > 0 && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(Warning)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    // Keep surviving controls in place when a window moves in z-order, opens or
    // closes. A retained binding from a removed row cannot change a new window.
    internal void Reload()
    {
        var latest = _windows();
        if (!_items.SequenceEqual(latest))
        {
            var pending = latest.ToDictionary(w => w.Target);
            for (int i = _rows.Count - 1; i >= 0; i--)
            {
                if (pending.Remove(_rows[i].Item.Target, out var item)) _rows[i].Update(item);
                else _rows.RemoveAt(i);
            }
            foreach (var item in latest)
                if (pending.ContainsKey(item.Target)) _rows.Add(new Row(this, item));
            _items = latest;
            var paths = latest.Select(item => item.IconPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var path in _icons.Keys)
                if (!paths.Contains(path)) _icons.Remove(path);
        }
        Empty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateControls();
        Fit();
    }

    private ImageSource? IconFor(string? path)
    {
        if (path == null || path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        if (_icons.TryGetValue(path, out var cached)) return cached;
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null) return _icons[path] = null;
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return _icons[path] = bitmap;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or ExternalException or InvalidOperationException)
        { return _icons[path] = null; }
    }

    private void ResetOne(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Row row }) Adjust(row, 100);
    }

    private void Adjust(Row row, double value)
    {
        if (!IsVisible || _settingsOpen || _brightness.Paused || !_rows.Contains(row) || !double.IsFinite(value)) return;
        var target = row.Item.Target;
        if (!target.Alive) return;
        int level = 5 * (int)Math.Round(Math.Clamp(value, 10, Brightness.Maximum) / 5);
        if (level != _brightness.Level(target)) _brightness.Set(target, level);
        // A rejected layer or off-step automation request needs the actual value
        // after WPF finishes its two-way binding write.
        if (value != _brightness.Level(target))
            Dispatcher.BeginInvoke(DispatcherPriority.Render, () => { if (_rows.Contains(row)) row.Refresh(true); });
    }

    private sealed class Row(DimmerPanel panel, WindowItem item) : INotifyPropertyChanged
    {
        private int _level = panel._brightness.Level(item.Target);
        public WindowItem Item { get; private set; } = item;
        public ImageSource? Icon { get; private set; } = panel.IconFor(item.IconPath);
        public string Identity => $"{Item.App} — {Item.Title}";
        public string ResetName => $"Reset {Identity} to 100%";
        public double Level { get => _level; set => panel.Adjust(this, value); }
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void Update(WindowItem current)
        {
            if (Item == current) return;
            if (Item.IconPath != current.IconPath) Icon = panel.IconFor(current.IconPath);
            Item = current;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }

        internal void Refresh(bool force = false)
        {
            int level = panel._brightness.Level(Item.Target);
            if (level == _level && !force) return;
            _level = level;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Level)));
        }
    }
}
