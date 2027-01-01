# Diagnostic-only instrumentation on an ephemeral checkout. No trace code in the product.
$ErrorActionPreference = 'Stop'
if ($env:DIMMER_RUNNER -ne 'github-hosted' -or $env:GITHUB_ACTIONS -ne 'true') { throw 'Hosted runner required' }
@'
using System;
using System.Diagnostics;
namespace WindowDimmer;
internal static class TraceBoost
{
    private static readonly (string name, long tick)[] Points = new (string,long)[96];
    private static int _count;
    public static void Begin()
    {
        _count = 1;
        Points[0] = ("begin", Stopwatch.GetTimestamp());
    }
    public static void Mark(string name)
    {
        if (_count > 0 && _count < Points.Length) Points[_count++] = (name, Stopwatch.GetTimestamp());
    }
    public static void Dump(int trial)
    {
        int n = _count;
        _count = 0;
        Console.Write($"TRACE {trial}");
        for (int j = 1; j < n; j++)
            Console.Write($" {Points[j].name}={Stopwatch.GetElapsedTime(Points[j-1].tick, Points[j].tick).TotalMilliseconds:F2}");
        Console.WriteLine();
    }
}
'@ | Set-Content src/TraceBoost.cs
function Add-TracePoint($file, $anchor, $extra) {
    $text = Get-Content $file -Raw
    if ($text.IndexOf($anchor) -lt 0 -or $text.IndexOf($anchor) -ne $text.LastIndexOf($anchor)) {
        throw "Update trace for $file $anchor"
    }
    $text.Replace($anchor, "$anchor $extra") | Set-Content $file
}
Add-TracePoint src/Brightness.cs 'if (Count == 1) StartTracking();' 'TraceBoost.Mark("acquire");'
Add-TracePoint src/Brightness.cs 'if (shade.Level != level) shade.Set(level);' 'TraceBoost.Mark("alpha");'
Add-TracePoint src/Brightness.cs 'if (!CheckExclusion(target, shade)) return;' 'TraceBoost.Mark("exclude");'
Add-TracePoint src/Shade.cs 'nint previous = GetWindow(target, Prev);' 'TraceBoost.Mark("band");'
Add-TracePoint src/Shade.cs 'Clip(target, frame, square, dpi);' 'TraceBoost.Mark("clip");'
Add-TracePoint src/Lightness.cs 'frame.Height, NoZOrder | NoActivate)) return false;' 'TraceBoost.Mark("resize");'
Add-TracePoint src/Lightness.cs 'if (!MagSetWindowSource(_control, frame)) return false;' 'TraceBoost.Mark("source");'
Add-TracePoint src/Shade.cs 'uint flags = Passive;' 'TraceBoost.Mark("invalidate");'
Add-TracePoint src/Shade.cs '_last = frame;' 'TraceBoost.Mark("show");'
$path = 'tests/Latency.cs'
$code = Get-Content $path -Raw
$code.Replace('controller.Set(target, 125);', 'TraceBoost.Begin(); controller.Set(target, 125); TraceBoost.Mark("applied");') | Set-Content $path
Add-TracePoint tests/Latency.cs '"Repeat boost through DWM", Now());' 'TraceBoost.Mark("flush"); TraceBoost.Dump(i);'
dotnet run --project tests -c Release -- --latency
if ($LASTEXITCODE) { exit $LASTEXITCODE }
dotnet run --project tests -c Release --no-build -- --latency --cold
