using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    private static void Idle()
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var brightness = new Brightness();
        using var a = new Forms.Form();
        var target = new Target(a.Handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(a.Handle, out _));
        brightness.Set(target, 40);
        var panel = new DimmerPanel(brightness, new Settings(),
            () => [new WindowItem(target, "Notes", "Sample", null)])
            { ShowActivated = false, Topmost = false, Left = -6000, Top = -6000 };
        void Open()
        {
            panel.Reload();
            panel.Show();
            panel.LoadBrowser();
            var until = DateTime.UtcNow.AddSeconds(20);
            while (!panel.Ready && DateTime.UtcNow < until && panel.Content is not BasicPanel) Pump(60);
            Check(panel.Ready, "WebView2 ready for idle check");
        }
        try
        {
            Open();
            var first = panel.Web;
            panel.Hide();
            Pump(400);
            Open();
            Check(ReferenceEquals(first, panel.Web), "quick reopen keeps WebView2");
            panel.Hide();
            var deadline = DateTime.UtcNow.AddSeconds(52);
            while (panel.Content != null && DateTime.UtcNow < deadline) Pump(180);
            Check(panel.Content == null && panel.Web == null && !panel.Ready, "idle timer releases hidden WebView2");
            brightness.Set(target, 65);
            Open();
            Check(!ReferenceEquals(first, panel.Web) && brightness.Level(target) == 65, "cold reopen preserves the latest brightness");
        }
        finally { panel.Close(); }
    }

    private static void Fallback()
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var brightness = new Brightness();
        using var a = new Forms.Form();
        using var b = new Forms.Form();
        Target TargetOf(Forms.Form form) => new(form.Handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(form.Handle, out _));
        var first = TargetOf(a);
        var second = TargetOf(b);
        var samples = new List<WindowItem> {
            new(first, "Deck 1", "PowerPoint", null),
            new(second, "Deck 2", "PowerPoint", null)
        };
        DimmerPanel Start(Func<Task<CoreWebView2Environment>> factory, int timeout = 12000)
        {
            var panel = new DimmerPanel(brightness, new Settings { Theme = Appearance.Dark }, () => samples,
                environment: factory, loadTimeout: TimeSpan.FromMilliseconds(timeout), openAtStartup: true)
                { Topmost = false, Left = -6000, Top = -6000 };
            Check(!panel.ShowActivated, "opening a recovery panel must not take keyboard focus");
            Palette.Apply(panel, Appearance.Dark);
            panel.Show();
            panel.Reload();
            panel.LoadBrowser();
            Pump(200);
            Check(!panel.IsActive, "recovery panel stayed inactive");
            return panel;
        }
        void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(120);
        }
        int attempts = 0;
        Task<CoreWebView2Environment> FailOnce() => ++attempts == 1
            ? Task.FromException<CoreWebView2Environment>(new COMException("Simulated runtime unavailable"))
            : CoreWebView2Environment.CreateAsync(null, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowDimmer", "WebView2"));

        brightness.Set(first, 60);
        var panel = Start(FailOnce);
        Check(panel.Content is BasicPanel && !panel.Ready, "runtime initialization failure opens native controls");
        var basic = (BasicPanel)panel.Content;
        Check(basic.RowCount == 2 && basic.SliderFor(first).Value == 60, "fallback keeps current windows and levels");
        basic.SliderFor(second).Value = 35;
        Pump();
        Check(brightness.Level(first) == 60 && brightness.Level(second) == 35, "independent native controls");
        basic.SliderFor(second).Value = 125;
        Pump();
        Check(brightness.Level(first) == 60 && brightness.Level(second) == 125, "native lightness above 100%");
        var slider = basic.SliderFor(first);
        Check(slider.Template.FindName("PART_Track", slider) is Track track &&
            track.Thumb.ActualWidth == 14 && track.Value == 60 && track.Maximum == Brightness.Maximum,
            "native slider uses the thin track and follows the active level");
        Check(basic.WindowList.ScrollableHeight == 0, "two native controls fit without scrolling");
        Directory.CreateDirectory("artifacts");
        void Snapshot(string name)
        {
            basic.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)panel.Width * 2, (int)panel.Height * 2, 192, 192,
                System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(basic);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine("artifacts", $"basic-{name}.png"));
            encoder.Save(file);
        }
        foreach (var theme in new[] { Appearance.Light, Appearance.Dark })
        {
            Palette.Apply(panel, theme);
            Pump();
            Snapshot(theme.ToString());
        }
        Click((Button)((DockPanel)basic.Rows.Children[0]).Children[0]);
        Check(brightness.Level(first) == 100 && brightness.Level(second) == 125, "percentage restores just its own window");
        for (int n = 3; n <= 16; n++)
            samples.Add(new(new Target(0, 0, (uint)n), $"Deck {n} " + new string('W', 110), "PowerPoint", null));
        panel.Reload();
        Pump();
        basic.WindowList.ScrollToEnd();
        Pump();
        Check(basic.RowCount == 16 && basic.WindowList.VerticalOffset > 0 && basic.WindowList.ScrollableWidth == 0,
            "many native rows scroll vertically and long titles fit");
        Snapshot("Scrolled");
        samples.RemoveRange(2, samples.Count - 2);
        panel.Reload();
        Pump();
        basic.SliderFor(second).Value = 35;
        Click(basic.Pause);
        Check(brightness.Paused && !basic.SliderFor(first).IsEnabled, "native pause locks the sliders");
        Click(basic.Pause);
        Check(!brightness.Paused && basic.SliderFor(second).Value == 35, "native resume preserves both levels");
        Click(basic.ResetAll);
        Check(brightness.Count == 0 && basic.SliderFor(first).Value == 100 && basic.SliderFor(second).Value == 100,
            "native reset clears both windows");
        samples.RemoveAt(1);
        panel.Reload();
        Check(basic.RowCount == 1, "native list drops removed windows");
        panel.Hide();
        Pump();
        Check(basic.RowCount == 0, "hidden native panel clears titles");
        panel.Show();
        panel.Reload();
        basic.SliderFor(first).Value = 45;
        Click(basic.Retry);
        var until = DateTime.UtcNow.AddSeconds(20);
        while (!panel.Ready && DateTime.UtcNow < until && panel.Content is not BasicPanel) Pump(50);
        Check(panel.Ready && attempts == 2 && brightness.Level(first) == 45, "retry restores WebView2 without changing brightness");
        // A canceled navigation fires an actual WebView2 NavigationCompleted error.
        panel.Web!.Navigate("about:blank");
        until = DateTime.UtcNow.AddSeconds(5);
        while (panel.Content is not BasicPanel && DateTime.UtcNow < until) Pump(40);
        Check(panel.Content is BasicPanel restored && restored.SliderFor(first).Value == 45,
            "failed navigation falls back to native controls");
        panel.Close();
        var pending = new TaskCompletionSource<CoreWebView2Environment>();
        panel = Start(() => pending.Task, 60);
        var original = panel.Content;
        Check(original is BasicPanel, "startup timeout reaches native controls");
        pending.SetException(new COMException("Late completion"));
        Pump(180);
        Check(ReferenceEquals(panel.Content, original) && brightness.Level(first) == 45, "late completion cannot replace a recovered panel");
        panel.Close();
        pending = new TaskCompletionSource<CoreWebView2Environment>();
        panel = Start(() => pending.Task);
        panel.Close();
        pending.SetException(new COMException("Closed while loading"));
        Pump(180);
        Check(panel.Content == null && brightness.Level(first) == 45, "late callback after close is harmless");
    }
}
