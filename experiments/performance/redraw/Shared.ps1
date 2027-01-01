# Share the native trial's source guards, child checks and failure handling.
function Set-SharedTimer {
    param([Parameter(Mandatory)][string]$Base)
    $ErrorActionPreference = 'Stop'
    . (Join-Path $PSScriptRoot 'Timer.ps1')
    $clock = @'
    [ThreadStatic] private static DispatcherTimer? _clock;
    [ThreadStatic] private static Lightness[]? _visible;
    private bool Running;

    private bool Start()
    {
        if (Running) return true;
        if (_clock == null)
        {
            _clock = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
            _clock.Tick += Tick;
        }
        if (!(_running ??= new()).TryAdd(_host, this)) return false;
        Running = true;
        _visible = null;
        _clock.Start();
        return true;
    }

    public void Stop()
    {
        if (!Running) return;
        Running = false;
        if (_running == null || !_running.TryGetValue(_host, out var layer) || layer != this) return;
        _running.Remove(_host);
        _visible = null;
        if (_running.Count == 0) _clock?.Stop();
    }

    private static void Tick(object? sender, EventArgs args)
    {
        // Redraw can remove a layer. Rebuild the snapshot only on membership changes.
        if (_running == null) return;
        foreach (var layer in _visible ??= [.. _running.Values])
            if (layer.Running) layer.Redraw();
    }
'@
    Set-ClockTrial -Base $Base -SharedClock $clock
}
