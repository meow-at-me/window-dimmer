# Dot-source from Compare-Engines.ps1 after the isolated copy has been made.
function Set-PaintProbe {
    param(
        [Parameter(Mandatory)][string] $Base,
        [Parameter(Mandatory)][ValidateSet('painted','clipped','noerase','dormant')][string] $Variant
    )
    $ErrorActionPreference = 'Stop'
    if ($env:GITHUB_ACTIONS -ne 'true' -or $env:DIMMER_RUNNER -ne 'github-hosted' -or
        $env:RUNNER_OS -ne 'Windows' -or !$env:GITHUB_WORKSPACE) { throw 'Hosted Windows only' }
    $Variant = $Variant.ToLowerInvariant()
    $root = (Get-Item -LiteralPath $Base).FullName
    $expected = [IO.Path]::GetFullPath((Join-Path $env:GITHUB_WORKSPACE "artifacts/variants/$Variant"))
    if ($root -ne $expected) { throw 'Paint probes require a separate variant checkout' }
    foreach ($path in 'artifacts','artifacts/variants',"artifacts/variants/$Variant") {
        if ((Get-Item -LiteralPath (Join-Path $env:GITHUB_WORKSPACE $path)).LinkType) { throw 'Linked variant directory' }
    }
    foreach ($path in 'src','tests','src/Shade.cs','src/Lightness.cs','tests/Uncover.cs') {
        if ((Get-Item -LiteralPath (Join-Path $root $path)).LinkType) { throw 'Linked paint probe path' }
    }
    $once = {
        param([string]$Source, [string]$Needle, [string]$Value)
        $at = $Source.IndexOf($Needle, [StringComparison]::Ordinal)
        if ($at -lt 0 -or $at -ne $Source.LastIndexOf($Needle, [StringComparison]::Ordinal)) {
            throw "Expected one paint probe anchor: $Needle"
        }
        $Source.Replace($Needle, $Value)
    }
    $shade = (Get-Content -LiteralPath "$root/src/Shade.cs" -Raw).ReplaceLineEndings("`n")
    $light = (Get-Content -LiteralPath "$root/src/Lightness.cs" -Raw).ReplaceLineEndings("`n")
    $test = (Get-Content -LiteralPath "$root/tests/Uncover.cs" -Raw).ReplaceLineEndings("`n")
    if ($Variant -eq 'clipped') {
        $shade = & $once $shade 'ClassName, "", popup,' 'ClassName, "", popup | 0x02000000u,'
    }
    $anchor = '        0x0084 => -1,'
    $shade = & $once $shade $anchor "        0x000F or 0x0014 => PaintProbe.Parent(hwnd, message, w, l),`n$anchor"
    $probe = @'

// UI thread writes all counters. The scanline reader only changes the phase
// on its first recognized stamp. A paint request does not imply presentation.
internal static class PaintProbe
{
    private static readonly string Variant = "__VARIANT__";
    [DllImport("gdi32.dll")] private static extern bool PtVisible(nint dc, int x, int y);

    private struct Counts
    {
        internal int Paint, Erase, WithChild, Hit, Blocked, Tick, Skipped, Align;
        public override string ToString() =>
            $"{Paint}/{Erase}/{WithChild}/{Hit}/{Blocked}/{Tick}/{Skipped}/{Align}";
    }
    private static readonly Counts[] Totals = new Counts[3];
    private static volatile int _phase = -1;
    private static nint _host;
    private static int _x, _y, _startErases, _startSkips, _unmarked, _wrongNoErase, _noSkip;

    internal static nint Parent(nint hwnd, uint message, nint w, nint l)
    {
        bool erase = message == 0x0014;
        bool child = erase && GetWindow(hwnd, 5) != 0; // GW_CHILD
        bool block = child && Variant == "noerase";
        int phase = _phase;
        if (phase >= 0 && hwnd == _host)
        {
            ref var c = ref Totals[phase];
            if (!erase) c.Paint++;
            else
            {
                c.Erase++;
                if (child) c.WithChild++;
                if (PtVisible(w, _x, _y)) c.Hit++;
                if (block) c.Blocked++;
            }
        }
        if (block) return 1;
        return DefWindowProc(hwnd, message, w, l);
    }

    internal static bool Allow(nint host, bool timer)
    {
        int phase = _phase;
        if (phase < 0 || host != _host) return true;
        ref var c = ref Totals[phase];
        if (!timer) { c.Align++; return true; }
        c.Tick++;
        if (phase != 0 || Variant != "dormant") return true;
        c.Skipped++;
        return false;
    }

    internal static void Reset(nint host, int x, int y)
    {
        _phase = -1;
        _host = host;
        _x = x;
        _y = y;
        Array.Clear(Totals);
        _unmarked = _wrongNoErase = _noSkip = 0;
    }

    internal static void Cover()
    {
        _startErases = Totals[0].Erase + Totals[1].Erase;
        _startSkips = Totals[0].Skipped;
        _phase = 0;
    }
    internal static void Reveal() => _phase = 1;
    internal static void Marked() => _phase = 2;
    internal static void Finish(bool wrong)
    {
        if (_phase != 2) _unmarked++;
        else if (wrong && Totals[0].Erase + Totals[1].Erase == _startErases) _wrongNoErase++;
        if (Totals[0].Skipped == _startSkips) _noSkip++;
        _phase = -1;
    }

    internal static bool Report(string label, int level)
    {
        bool hold = Variant == "dormant" && level == 125;
        Console.WriteLine($"PAINT {Variant} {label} paint/erase/withChild/hit/blocked/tick/skipped/align " +
            $"cover={Totals[0]} reveal={Totals[1]} tail={Totals[2]} wrong-no-erase={_wrongNoErase} " +
            $"unmarked={_unmarked} missed-holds={(hold ? _noSkip : 0)}");
        return _unmarked == 0 && (!hold || _noSkip == 0);
    }
}
'@
    $shade += "`n" + $probe.Replace('__VARIANT__', $Variant)
    # Leave the normal timer enabled. Only dormant suppresses timer requests
    # for this specific host between the cover and reveal requests.
    foreach ($isTimer in 'true','false') {
        $indent = if ($isTimer -eq 'true') { ' ' * 16 } else { ' ' * 12 }
        $call = 'InvalidateRect(_control, 0, false);'
        $light = & $once $light "`n$indent$call" "`n${indent}if (PaintProbe.Allow(_host, $isTimer)) $call"
    }
    $a = '                    int measured = -1;'
    $test = & $once $test $a "$a`n                    PaintProbe.Reset(layer, point.X - frame.Left, point.Y - frame.Top);"
    $a = '                        if (!SetWindowPos(front, Topmost,'
    $test = & $once $test $a "                        PaintProbe.Cover();`n$a"
    $a = '                        if (action == "hide")'
    $test = & $once $test $a "                        PaintProbe.Reveal();`n$a"
    $a = '                                first = sample;'
    $test = & $once $test $a "                                PaintProbe.Marked();`n$a"
    $a = '                        trials.Add(ObserveStamp(hwnd, Read, StampModels(expected, old, next), Reveal));'
    $test = & $once $test $a "$a`n                        PaintProbe.Finish(trials[^1].Wrong);"
    $a = '                    string label = $"{action} level={level}% excluded={excluded}";'
    $test = & $once $test $a "$a`n                    incomplete |= !PaintProbe.Report(label, level);"

    Set-Content -LiteralPath "$root/src/Shade.cs" -Value $shade -Encoding utf8
    Set-Content -LiteralPath "$root/src/Lightness.cs" -Value $light -Encoding utf8
    Set-Content -LiteralPath "$root/tests/Uncover.cs" -Value $test -Encoding utf8
}
