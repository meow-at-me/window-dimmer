using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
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
    internal Dictionary<Target, int> CopyLevels()
    {
        _dispatcher.VerifyAccess();
        var levels = new Dictionary<Target, int>(_shades.Count);
        foreach (var (target, shade) in _shades) levels.Add(target, shade.Level);
        return levels;
    }
}

internal sealed class WorkerBrightness : IPanelBrightness
{
    private sealed record State(bool Paused, string Warning, long ErrorId, Dictionary<Target, int> Levels);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly Dispatcher _owner;
    private readonly Thread _thread;
    private volatile bool _stopping;
    private State _view = new(false, "", 0, new());
    private long _reported;

    // Accessed only on the native STA, including constructor and cleanup.
    private Brightness _engine = null!;
    private Shortcuts _input = null!;
    private LevelPopup? _popup;
    private Settings? _settings;
    private bool _inputPaused;
    private State? _snapshot;
    private bool _pending;
    private long _errorId;

    internal WorkerBrightness()
    {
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
            _engine.Changed += Publish;
            _engine.Error += OnError;
        }, DispatcherPriority.Normal, CancellationToken.None, Timeout);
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
    private T OnOwner<T>(Func<T> work) =>
        _owner.Invoke(work, DispatcherPriority.Normal, CancellationToken.None, Timeout);

    private State Snapshot() =>
        _snapshot ??= new(_engine.Paused, _engine.Warning, _errorId, _engine.CopyLevels());

    private void Commit(Action write)
    {
        // Preserve the level acknowledged by the panel before returning to JS.
        _view = OnOwner(() => { write(); return Snapshot(); });
    }

    internal (bool Keys, bool Wheel) Configure(Settings source)
    {
        var copy = new Settings { Keys = source.Keys, Wheel = source.Wheel,
            Theme = source.Theme, ShowLevel = source.ShowLevel };
        return OnOwner(() =>
        {
            var old = _settings;
            _settings = copy;
            if (old == null || old.Keys != copy.Keys || old.Wheel != copy.Wheel) ApplyInput();
            if (!copy.ShowLevel) _popup?.Dismiss();
            if (old == null) _owner.BeginInvoke(DispatcherPriority.ApplicationIdle, Prepare);
            return (_input.KeyboardReady, _input.MouseReady);
        });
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
        ++_errorId;
        Publish();
    }

    private void Publish()
    {
        if (_stopping) return;
        if (_inputPaused != _engine.Paused)
        {
            _popup?.Dismiss();
            ApplyInput();
        }
        // During a UI stall, invalidate once and defer the copy until the UI
        // consumes it. Only the native dispatcher touches _pending and _snapshot.
        _snapshot = null;
        if (_pending) return;
        _pending = true;
        _ui.BeginInvoke(DispatcherPriority.Normal, Deliver);
    }

    private void Deliver()
    {
        if (_stopping) return;
        _view = OnOwner(() => { _pending = false; return Snapshot(); });
        // A second refusal can have the same text as an earlier dismissed error.
        if (_reported != _view.ErrorId)
        {
            _reported = _view.ErrorId;
            Error?.Invoke(Warning);
        }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_stopping) return;
        _stopping = true;
        try
        {
            _owner.Invoke(() =>
            {
                _engine.Changed -= Publish;
                _engine.Error -= OnError;
                _input.Dispose();
                _popup?.Close();
                _engine.Dispose();
            }, DispatcherPriority.Normal, CancellationToken.None, Timeout);
        }
        finally
        {
            _owner.BeginInvokeShutdown(DispatcherPriority.Send);
            if (!_thread.Join(Timeout)) throw new TimeoutException("Layer dispatcher failed to stop.");
        }
    }
}
