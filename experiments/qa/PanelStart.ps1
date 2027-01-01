# Dot-source on the hosted runner before building a disposable copy. Read the
# trace in the runner's temp directory after each successful PanelMemory quit.
function Set-PanelTrace {
    param([Parameter(Mandatory)][string]$Base)
    $ErrorActionPreference = 'Stop'
    if ($env:GITHUB_ACTIONS -ne 'true' -or $env:DIMMER_RUNNER -ne 'github-hosted' -or
        $env:RUNNER_OS -ne 'Windows' -or !$env:GITHUB_WORKSPACE) { throw 'Hosted Windows only' }

    $workspace = (Get-Item -LiteralPath $env:GITHUB_WORKSPACE).FullName
    $src = Get-Item -LiteralPath (Join-Path $Base 'src')
    for ($dir = $src; $dir.FullName -ne $workspace; $dir = $dir.Parent) {
        if (!$dir -or $dir.LinkType) { throw 'Expected an isolated source folder within the checkout' }
    }
    $appFile = Get-Item -LiteralPath (Join-Path $src.FullName 'App.xaml.cs')
    $panelFile = Get-Item -LiteralPath (Join-Path $src.FullName 'DimmerPanel.cs')
    if ($appFile.LinkType -or $panelFile.LinkType) { throw 'Linked panel sources' }

    function Add-TraceMarks([string]$source, [Collections.IDictionary]$edits) {
        if ($source.Contains('PanelTrace.')) { throw 'Panel trace already installed' }
        foreach ($key in $edits.Keys) {
            $pos = $source.IndexOf($key, [StringComparison]::Ordinal)
            if ($pos -lt 0 -or $pos -ne $source.LastIndexOf($key, [StringComparison]::Ordinal)) {
                throw "Expected a unique panel trace anchor for $key"
            }
            $source = $source.Replace($key, $edits[$key])
        }
        return $source
    }
    $app = Get-Content -LiteralPath $appFile.FullName -Raw -Encoding utf8
    $panel = Get-Content -LiteralPath $panelFile.FullName -Raw -Encoding utf8
    $create = 'var panel = new DimmerPanel(_brightness, _settings, openAtStartup: true);'
    $open = 'OpenPanel()'
    if ($app.Contains('_panel = new DimmerPanel(')) {
        $create = '_panel = new DimmerPanel(_brightness, _settings, openAtStartup: !background);'
        $open = '_panel.Open()'
    }
    $dispatch = "Dispatcher.BeginInvoke(() => { if (!_exiting) $open; }), null, Timeout.Infinite, false);"
    $app = Add-TraceMarks $app ([ordered]@{
        '_settings = Settings.Load();' = 'PanelTrace.Mark("host.start"); _settings = Settings.Load();'
        $dispatch = '{ PanelTrace.Mark("activate"); Dispatcher.BeginInvoke(() => { PanelTrace.Mark("dispatch"); if (!_exiting) ' + $open + '; }); }, null, Timeout.Infinite, false);'
        $create = 'PanelTrace.Mark("panel.create"); ' + $create + ' PanelTrace.Mark("panel.created");'
        'base.OnExit(e);' = 'PanelTrace.Save(); base.OnExit(e);'
    })
    # Only the activation callback runs off the UI thread. Keep timestamps and
    # constant labels in memory until exit, including for hot and idle reopens.
    $app += @'

internal static class PanelTrace
{
    private static readonly System.Collections.Generic.List<(long Tick, string Stage)> Events = new(96);
    internal static void Mark(string stage)
    {
        lock (Events) Events.Add((System.Diagnostics.Stopwatch.GetTimestamp(), stage));
    }
    internal static void Save()
    {
        lock (Events)
        {
            if (Events.Count == 0) return;
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DimmerPanel-Trace.tsv");
            using var log = new System.IO.StreamWriter(path, false);
            log.WriteLine("pid\topen\tticks\topen_ms\tstep_ms\tstage");
            double ms = 1000d / System.Diagnostics.Stopwatch.Frequency;
            int open = 0;
            long start = Events[0].Tick, last = start;
            foreach (var (tick, stage) in Events)
            {
                if (stage == "activate") { ++open; start = last = tick; }
                log.WriteLine(FormattableString.Invariant($"{Environment.ProcessId}\t{open}\t{tick}\t{(tick-start)*ms:F3}\t{(tick-last)*ms:F3}\t{stage}"));
                last = tick;
            }
        }
    }
}
'@
    $panel = Add-TraceMarks $panel ([ordered]@{
        'try { _startupEnvironment = _environment(); }' = 'try { PanelTrace.Mark("env.begin"); _startupEnvironment = _environment(); PanelTrace.Mark("env.return"); }'
        '_idle.Start();' = 'PanelTrace.Mark("panel.hidden"); _idle.Start();'
        '_idle.Tick += (_, _) => ReleaseBrowser();' = '_idle.Tick += (_, _) => { PanelTrace.Mark("idle.release"); ReleaseBrowser(); };'
        'if (IsVisible) { Fit(); ActivateFromTray();' = 'PanelTrace.Mark("panel.open"); if (IsVisible) { Fit(); ActivateFromTray();'
        'var hwnd = new WindowInteropHelper(this).EnsureHandle();' = 'var hwnd = new WindowInteropHelper(this).EnsureHandle(); PanelTrace.Mark("panel.hwnd");'
        '        Show();' = '        PanelTrace.Mark("panel.show"); Show(); PanelTrace.Mark("panel.shown");'
        'if (_browser != null || _basic != null) { Push(); return; }' = 'if (_browser != null || _basic != null) { PanelTrace.Mark(_basic != null ? "load.basic" : "load.reuse"); Push(); return; }'
        'int attempt = ++_attempt;' = 'PanelTrace.Mark(_startupEnvironment == null ? "load.new" : "load.prestarted"); int attempt = ++_attempt;'
        '_loading.Start();' = 'PanelTrace.Mark("browser.create"); _loading.Start();'
        'Content = browser;' = 'Content = browser; PanelTrace.Mark("browser.attached");'
        'var creation = _startupEnvironment ?? _environment();' = @'
if (_startupEnvironment == null) PanelTrace.Mark("env.begin");
            var creation = _startupEnvironment ?? _environment();
            if (_startupEnvironment == null) PanelTrace.Mark("env.return");
'@
        'var environment = await creation;' = 'PanelTrace.Mark(creation.IsCompleted ? "env.completed" : "env.await"); var environment = await creation; PanelTrace.Mark("env.ready");'
        'await browser.EnsureCoreWebView2Async(environment);' = @'
PanelTrace.Mark("controller.begin");
            var controller = browser.EnsureCoreWebView2Async(environment);
            PanelTrace.Mark("controller.return");
            await controller;
            PanelTrace.Mark("controller.ready");
'@
        'core.NavigateToString(Page.Value);' = 'PanelTrace.Mark("html.begin"); var html = Page.Value; PanelTrace.Mark("navigate.begin"); core.NavigateToString(html); PanelTrace.Mark("navigate.return");'
        'initialDocument = false;' = 'PanelTrace.Mark("navigate.starting"); initialDocument = false;'
        '_ready = true;' = 'PanelTrace.Mark("page.ready"); _ready = true;'
        'Web?.PostWebMessageAsJson(JsonSerializer.Serialize(state));' = 'PanelTrace.Mark("post.begin"); Web?.PostWebMessageAsJson(JsonSerializer.Serialize(state)); PanelTrace.Mark("post.return");'
        'UseBasicPanel(_attempt);' = 'UseBasicPanel(_attempt, "fallback.timeout");'
        'if (!e.IsSuccess) Dispatcher.BeginInvoke(() => UseBasicPanel(attempt));' = 'PanelTrace.Mark(e.IsSuccess ? "navigate.ok" : "navigate.error"); if (!e.IsSuccess) Dispatcher.BeginInvoke(() => UseBasicPanel(attempt, "fallback.navigation"));'
        'int attempt = _attempt;' = 'PanelTrace.Mark("post.error"); int attempt = _attempt;'
        '                    Dispatcher.BeginInvoke(() => UseBasicPanel(attempt));' = '                    Dispatcher.BeginInvoke(() => UseBasicPanel(attempt, "fallback.process"));'
        'Dispatcher.BeginInvoke(() => UseBasicPanel(attempt));' = 'Dispatcher.BeginInvoke(() => UseBasicPanel(attempt, "fallback.post"));'
        'UseBasicPanel(attempt);' = 'UseBasicPanel(attempt, "fallback.start");'
        'private void UseBasicPanel(int attempt)' = 'private void UseBasicPanel(int attempt, string reason)'
        'if (!IsVisible) return;' = 'PanelTrace.Mark(reason); if (!IsVisible) return;'
    })
    if ($env:DIMMER_RESTORES -eq 'true') {
        # Only the disposable restore build gets these probes. Pass the cause
        # explicitly so a nested WinEvent cannot overwrite a pending repair.
        $engine = Get-Item -LiteralPath (Join-Path $src.FullName 'Brightness.cs')
        if ($engine.LinkType) { throw 'Linked restore source' }
        $code = Get-Content -LiteralPath $engine.FullName -Raw -Encoding utf8
        $code = Add-TraceMarks $code ([ordered]@{
            '_repair.Tick += (_, _) => Refresh(maintenance: true);' = '_repair.Tick += (_, _) => Refresh(maintenance: true, origin: "repair");'
            'if (Count == 0 || id != 0 || child != 0) return;' = @'
RestoreTrace.Event(hwnd, type, time, id == 0 && child == 0);
        if (Count == 0 || id != 0 || child != 0) return;
'@
            'RefreshOne(target, false);' = 'RefreshOne(target, false, "direct", type);'
            'Refresh(checkClip: false);' = 'Refresh(checkClip: false, origin: "render.all");'
            'RefreshOne(_pendingTarget, false);' = 'RefreshOne(_pendingTarget, false, "render.one");'
            'internal void Refresh(bool checkClip = true, bool maintenance = false)' = 'internal void Refresh(bool checkClip = true, bool maintenance = false, string origin = "sync")'
            'RefreshOne(target, checkClip);' = 'RefreshOne(target, checkClip, origin);'
            'RefreshOne(target, true);' = 'RefreshOne(target, true, "retry");'
            'private void RefreshOne(Target target, bool checkClip)' = 'private void RefreshOne(Target target, bool checkClip, string origin, uint kind = 0)'
            'if (!_shades.TryGetValue(target, out var shade)) return;' = @'
int slot = RestoreTrace.Add(target.Hwnd, origin, kind);
        if (!_shades.TryGetValue(target, out var shade)) return;
'@
            'try { shade.Follow(target.Hwnd, Paused, checkClip); }' = @'
try
        {
            RestoreTrace.Before(slot, shade.Handle);
            shade.Follow(target.Hwnd, Paused, checkClip);
            RestoreTrace.After(slot, shade.Handle);
        }
'@
        })
        # Single writer on the brightness dispatcher. Nothing is formatted or
        # written to disk on the hot path. No window handles or captions in the log.
        $code += @'

internal static class RestoreTrace
{
    private static readonly nint Fixture;
    private static readonly (long Tick, string Route, uint Kind, int Age, long Begin, long End, bool Was, bool Now)[] Rows =
        new (long, string, uint, int, long, long, bool, bool)[4096];
    private static int count;
    static RestoreTrace()
    {
        if (!long.TryParse(Environment.GetEnvironmentVariable("DIMMER_RESTORE_HWND"), out long h) || h == 0) return;
        Fixture = (nint)h;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Save();
    }
    internal static int Add(nint h, string route, uint kind)
    {
        if (Fixture == 0 || h != Fixture) return -1;
        int i = count++;
        if (i >= Rows.Length) return -1;
        Rows[i] = (System.Diagnostics.Stopwatch.GetTimestamp(), route, kind, 0, 0, 0, false, false);
        return i;
    }
    internal static void Event(nint h, uint type, uint generated, bool window)
    {
        int i = Add(h, window ? "event" : "ignored", type);
        // dwmsEventTime is a coarse 32-bit uptime stamp, not a QPC timestamp.
        if (i >= 0) Rows[i].Age = unchecked(Environment.TickCount - (int)generated);
    }
    internal static void Before(int i, nint layer)
    {
        if (i < 0) return;
        Rows[i].Was = IsWindowVisible(layer);
        Rows[i].Begin = System.Diagnostics.Stopwatch.GetTimestamp();
    }
    internal static void After(int i, nint layer)
    {
        if (i < 0) return;
        Rows[i].End = System.Diagnostics.Stopwatch.GetTimestamp();
        Rows[i].Now = IsWindowVisible(layer);
    }
    private static void Save()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"DimmerRestore-{Environment.ProcessId}.tsv");
        using var log = new System.IO.StreamWriter(path, false);
        log.WriteLine("tick\troute\tkind\tage\tbegin\tend\twas\tnow");
        if (count > Rows.Length) { log.WriteLine("0\toverflow"); return; }
        for (int i = 0; i < count; i++)
        {
            var r = Rows[i];
            log.WriteLine(FormattableString.Invariant($"{r.Tick}\t{r.Route}\t{r.Kind:X}\t{r.Age}\t{r.Begin}\t{r.End}\t{(r.Was ? 1 : 0)}\t{(r.Now ? 1 : 0)}"));
        }
    }
}
'@
        Set-Content -LiteralPath $engine.FullName -Value $code -Encoding utf8 -NoNewline
    }
    Set-Content -LiteralPath $appFile.FullName -Value $app -Encoding utf8
    Set-Content -LiteralPath $panelFile.FullName -Value $panel -Encoding utf8 -NoNewline
}
