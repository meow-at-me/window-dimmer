using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Threading;

namespace WindowDimmer;

// Both panels use this surface. Direct launches and the original test fixtures
// still construct Brightness on their own dispatcher.
internal interface IPanelBrightness : IDisposable
{
    event Action? Changed;
    event Action<string>? Error;
    bool Paused { get; }
    int Count { get; }
    string Warning { get; }
    int Level(Target target);
    void Set(Target target, int value);
    void SetPaused(bool value);
    void Reset();
}

internal sealed partial class Brightness
{
    internal event Action<Target>? WorkerChanged;

    private void Notify(Target edited = default)
    {
        WorkerChanged?.Invoke(edited);
        Changed?.Invoke();
    }

    internal void CopyLevels(Dictionary<Target, int> levels)
    {
        _dispatcher.VerifyAccess();
        levels.Clear();
        foreach (var (target, shade) in _shades) levels.Add(target, shade.Level);
    }
}

internal sealed class WorkerBrightness : IPanelBrightness
{
    // The UI needs a wakeup, not a new DispatcherOperation for every edit.
    // Keep all state in the two buffers. The message carries no data or commands.
    private sealed class Notifications(WorkerBrightness worker) : NativeWindow
    {
        private const int Ready = 0x8001; // WM_APP + 1
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool PostMessageW(nint hwnd, int msg, nuint wParam, nint lParam);

        internal bool Post()
        {
            nint hwnd = Handle;
            return hwnd != 0 && PostMessageW(hwnd, Ready, 0, 0);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == Ready) worker.Deliver();
            else base.WndProc(ref message);
        }
    }

    private sealed class State
    {
        internal readonly Dictionary<Target, int> Levels = new();
        internal bool Paused;
        internal string Warning = "";
    }

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly Dispatcher _owner;
    private readonly Thread _thread;
    private readonly Notifications _notifications;
    private readonly Action _deliver;
    private volatile bool _stopping;

    // The UI reads _view without locking. Only the UI swaps the two buffers.
    // Never dispatch, call a subscriber or touch a window while holding _gate.
    private readonly Lock _gate = new();
    private State _view = new(), _next = new();
    private bool _fresh, _pending;
    private Target _edited;
    private int _level;
    private string? _firstError;
    private List<string>? _laterErrors;

    // Accessed only on the native STA, including constructor and cleanup.
    private Brightness _engine = null!;
    private Shortcuts _input = null!;
    private LevelPopup? _popup;
    private Settings? _settings;
    private bool _inputPaused;

    internal WorkerBrightness()
    {
        _deliver = Deliver;
        _notifications = new Notifications(this);
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() =>
        {
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { Name = "Dimmer layers", IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _owner = ready.Task.WaitAsync(Timeout).GetAwaiter().GetResult();
        _owner.Invoke(() =>
        {
            _engine = new Brightness();
            _input = new Shortcuts(Change);
            _engine.WorkerChanged += Publish;
            _engine.Error += OnError;
        }, DispatcherPriority.Normal, CancellationToken.None, Timeout);
        try { _notifications.CreateHandle(new CreateParams { Parent = -3 }); } // HWND_MESSAGE
        catch (Win32Exception) { /* Keep dispatcher delivery if the UI cannot create the window. */ }
    }

    public event Action? Changed;
    public event Action<string>? Error;
    public bool Paused => _view.Paused;
    public int Count => _view.Levels.Count;
    public string Warning => _view.Warning;
    public int Level(Target target) => _view.Levels.GetValueOrDefault(target, 100);
    public void Set(Target target, int value) => Commit(() => _engine.Set(target, value));
    public void SetPaused(bool value) => Commit(() => _engine.SetPaused(value));
    public void Reset() => Commit(() => _engine.Reset());

    // Match Shortcuts.AdjustAt so an already queued wheel step runs before a
    // subsequent slider edit, reset, pause or change of shortcut bindings.
    private void Commit(Action write)
    {
        if (_stopping) return;
        _owner.Invoke(write, DispatcherPriority.Normal, CancellationToken.None, Timeout);
        // Acknowledge the applied edit now. Its queued notification must not
        // swap the old view back in or consume a pending error prematurely.
        lock (_gate) TakeLatest();
    }

    private void TakeLatest()
    {
        if (!_fresh) return;
        if (_edited == default) (_view, _next) = (_next, _view);
        else
        {
            _view.Levels[_edited] = _level;
            _view.Paused = _next.Paused;
            _view.Warning = _next.Warning;
        }
        _fresh = false;
    }

    internal (bool Keys, bool Wheel) Configure(Settings source)
    {
        if (_stopping) return (false, false);
        var copy = new Settings { Keys = source.Keys, Wheel = source.Wheel,
            Theme = source.Theme, ShowLevel = source.ShowLevel };
        return _owner.Invoke(() =>
        {
            var old = _settings;
            _settings = copy;
            if (old == null || old.Keys != copy.Keys || old.Wheel != copy.Wheel) ApplyInput();
            if (!copy.ShowLevel) _popup?.Dismiss();
            if (old == null) _owner.BeginInvoke(DispatcherPriority.ApplicationIdle, Prepare);
            return (_input.KeyboardReady, _input.MouseReady);
        }, DispatcherPriority.Normal, CancellationToken.None, Timeout);
    }

    private void Prepare()
    {
        if (_stopping) return;
        if (_settings is { ShowLevel: true } s && (s.Keys != Mods.None || s.Wheel != Mods.None))
            (_popup ??= new()).Prepare(s.Theme);
        _engine.Prepare();
    }

    private void ApplyInput()
    {
        _input.Configure(_settings!, _engine.Paused);
        _inputPaused = _engine.Paused;
    }

    private void Change(Target target, int delta)
    {
        if (_stopping || _engine.Paused || !target.Alive || _settings is not { } s) return;
        _engine.Set(target, delta == 0 ? 100 : _engine.Level(target) + delta);
        if (s.ShowLevel && _engine.Warning.Length == 0)
            (_popup ??= new()).Display(target, _engine.Level(target), s.Theme);
    }

    private void OnError(string message)
    {
        if (message.Length != 0) _popup?.Dismiss();
        Publish(default, message);
    }

    private void Publish(Target edited) => Publish(edited, null);

    private void Publish(Target edited, string? error)
    {
        if (_stopping) return;
        if (_inputPaused != _engine.Paused)
        {
            _popup?.Dismiss();
            ApplyInput();
        }
        int level = edited == default ? 100 : _engine.Level(edited);
        lock (_gate)
        {
            // Keep one edit inline until the UI takes it. A second target
            // promotes the pending batch to a full snapshot exactly once.
            // Subsequent edits patch that snapshot without touching _view.
            if (level == 100 || (_fresh && _edited != default && _edited != edited))
            {
                _engine.CopyLevels(_next.Levels);
                _edited = default;
            }
            else if (_fresh && _edited == default) _next.Levels[edited] = level;
            else
            {
                _edited = edited;
                _level = level;
            }
            _next.Paused = _engine.Paused;
            _next.Warning = _engine.Warning;
            _fresh = true;
            // Brightness emits fixed warning strings and "" for recovery. Keep
            // each once in first-seen order even if errors alternate during a stall.
            if (error != null)
            {
                if (_firstError == null) _firstError = error;
                else if (error != _firstError && _laterErrors?.Contains(error) != true)
                    (_laterErrors ??= new()).Add(error);
            }
            if (_pending) return;
            _pending = true;
        }
        if (!_stopping && !_notifications.Post() && !_ui.HasShutdownStarted)
            _ui.BeginInvoke(DispatcherPriority.Normal, _deliver);
    }

    private void Deliver()
    {
        if (_stopping) return;
        string? first;
        string final;
        List<string>? later;
        lock (_gate)
        {
            if (!_pending) return;
            TakeLatest();
            _pending = false;
            first = _firstError;
            later = _laterErrors;
            final = _view.Warning;
            _firstError = null;
            _laterErrors = null;
        }
        if (first != null) Error?.Invoke(first);
        if (later != null)
            foreach (string message in later)
            {
                if (_stopping) return;
                Error?.Invoke(message);
            }
        // A warning may return after recovery. Use the snapshot from before
        // any subscriber could reenter and change the current warning.
        if (!_stopping && first != null && (later?[^1] ?? first) != final) Error?.Invoke(final);
        if (!_stopping) Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_stopping) return;
        _stopping = true;
        try
        {
            _owner.Invoke(() =>
            {
                _engine.WorkerChanged -= Publish;
                _engine.Error -= OnError;
                try { _input.Dispose(); }
                finally
                {
                    try { _popup?.Close(); }
                    finally { _engine.Dispose(); }
                }
            }, DispatcherPriority.Normal, CancellationToken.None, Timeout);
        }
        finally
        {
            try
            {
                _owner.BeginInvokeShutdown(DispatcherPriority.Send);
                if (!_thread.Join(Timeout)) throw new TimeoutException("Layer dispatcher failed to stop.");
            }
            finally
            {
                if (_notifications.Handle != 0) _notifications.DestroyHandle();
            }
        }
    }
}
