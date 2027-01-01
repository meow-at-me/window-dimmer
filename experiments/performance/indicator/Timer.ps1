# Dot-source after creating a disposable Windows CI build tree.
function Set-IndicatorTrial {
    param(
        [Parameter(Mandatory)][string] $Base,
        [Parameter(Mandatory)][ValidateSet('control','deadline','draw')][string] $Variant
    )
    $ErrorActionPreference = 'Stop'
    if ($env:GITHUB_ACTIONS -ne 'true' -or $env:DIMMER_RUNNER -ne 'github-hosted' -or
        $env:RUNNER_OS -ne 'Windows' -or !$env:GITHUB_WORKSPACE) { throw 'Hosted Windows only' }
    $root = (Get-Item -LiteralPath $Base).FullName
    $expected = [IO.Path]::GetFullPath((Join-Path $env:GITHUB_WORKSPACE "artifacts/variants/$Variant"))
    $file = Get-Item -LiteralPath (Join-Path $root 'src/LevelPopup.cs')
    if ($file.LinkType) { throw 'Linked indicator source' }
    for ($dir = $file.Directory; $dir; $dir = $dir.Parent) {
        if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked indicator directory' }
        if ($dir.FullName -eq $env:GITHUB_WORKSPACE -and $root -eq $expected) { break }
        if ($dir.FullName -eq $env:RUNNER_TEMP -and $root -ne $env:RUNNER_TEMP) { break }
    }
    if (!$dir) { throw 'Indicator trials require an isolated variant copy' }

    $source = (Get-Content -LiteralPath $file.FullName -Raw).ReplaceLineEndings([string][char]10)
    $once = {
        param([string]$Old, [string]$New)
        $Old = $Old.ReplaceLineEndings([string][char]10)
        $at = $source.IndexOf($Old, [StringComparison]::Ordinal)
        if ($at -lt 0 -or $at -ne $source.LastIndexOf($Old, [StringComparison]::Ordinal)) {
            throw "Expected one indicator anchor: $Old"
        }
        $source.Replace($Old, $New.ReplaceLineEndings([string][char]10))
    }
    # The integrated source already contains both changes. Undo each one
    # independently in the copies used as controls.
    if ($Variant -in 'control','draw') {
        $fields = @'
    private const int DismissAfterMs = 950;
    private readonly DispatcherTimer _timer = new();
    private long _displayedAt;
'@
        $source = & $once $fields '    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(950) };'
        $tick = @'
        _timer.Tick += (_, _) =>
        {
            double remaining = DismissAfterMs - System.Diagnostics.Stopwatch.GetElapsedTime(_displayedAt).TotalMilliseconds;
            if (remaining <= 0) Dismiss();
            else _timer.Interval = TimeSpan.FromMilliseconds(Math.Ceiling(remaining));
        };
'@
        $source = & $once $tick '        _timer.Tick += (_, _) => Dismiss();'
        $restart = @'
        _timer.Stop();
        _timer.Start();
'@
        $display = @'
        // Only the first display schedules work. A tick checks the most recent display.
        _displayedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!_timer.IsEnabled)
        {
            _timer.Interval = TimeSpan.FromMilliseconds(DismissAfterMs);
            _timer.Start();
        }
'@
        $source = & $once $display $restart
    }
    if ($Variant -in 'control','deadline') {
        $before = @'
        using var surface = new SolidBrush(Color.FromArgb(230, dark ? Color.FromArgb(13, 13, 13) : Color.White));
        using var ink = new SolidBrush(dark ? Color.WhiteSmoke : Color.FromArgb(17, 17, 17));
        using var rim = new Pen(dark ? Color.FromArgb(43, 43, 43) : Color.FromArgb(229, 229, 229));
        using var track = new SolidBrush(dark ? Color.FromArgb(48, 48, 48) : Color.FromArgb(222, 222, 222));
        void Fill(Brush brush, RectangleF rect, float radius, Pen? border = null)
        {
            using var path = new GraphicsPath();
            path.AddRoundedRectangle(rect, new SizeF(radius, radius));
            g.FillPath(brush, path);
            if (border != null) g.DrawPath(border, path);
        }
        Fill(surface, new RectangleF(.5f, .5f, 201, 55), 14, rim);
        Fill(track, new RectangleF(46, 26, 88, 4), 2);
        Fill(ink, new RectangleF(46, 26, 88f * level / Brightness.Maximum, 4), 2);
'@
        $after = @'
        using var ink = new SolidBrush(Color.FromArgb(230, dark ? Color.FromArgb(13, 13, 13) : Color.White));
        using var rim = new Pen(dark ? Color.FromArgb(43, 43, 43) : Color.FromArgb(229, 229, 229));
        using var path = new GraphicsPath();
        void Fill(RectangleF rect, float radius, Pen? border = null)
        {
            path.Reset();
            path.AddRoundedRectangle(rect, new SizeF(radius, radius));
            g.FillPath(ink, path);
            if (border != null) g.DrawPath(border, path);
        }
        Fill(new RectangleF(.5f, .5f, 201, 55), 14, rim);
        ink.Color = dark ? Color.FromArgb(48, 48, 48) : Color.FromArgb(222, 222, 222);
        Fill(new RectangleF(46, 26, 88, 4), 2);
        ink.Color = dark ? Color.WhiteSmoke : Color.FromArgb(17, 17, 17);
        Fill(new RectangleF(46, 26, 88f * level / Brightness.Maximum, 4), 2);
'@
        $source = & $once $after $before
    }
    Set-Content -LiteralPath $file.FullName -Value $source -Encoding utf8 -NoNewline
}
