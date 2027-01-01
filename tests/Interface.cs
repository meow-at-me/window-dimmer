using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    private static void CheckSettingsAndWheel()
    {
        var a = new Target(1, 1, 1);
        var b = new Target(2, 1, 1);
        var wheel = new WheelSteps();
        Check(wheel.Take(a, 60) == 0 && wheel.Take(a, 60) == 1 && wheel.Take(a, -240) == -2, "high-resolution wheel");
        Check(wheel.Take(a, 60) == 0 && wheel.Take(b, 60) == 0 && wheel.Take(b, -60) == 0, "wheel remainder isolated");
        Check(wheel.Take(a, 60, 1000) == 0 && wheel.Take(a, 60, 2000) == 0 && wheel.Take(a, 60, 2030) == 1,
            "expired partial wheel steps do not carry over");
        string path = Path.GetTempFileName();
        try
        {
            var prefs = new Settings { Theme = Appearance.Dark, Wheel = Mods.CtrlShift, Keys = Mods.None, ShowLevel = false };
            Check(prefs.Save(path) && Settings.Load(path) is { Theme: Appearance.Dark, Wheel: Mods.CtrlShift, Keys: Mods.None, ShowLevel: false }, "settings round trip");
            File.WriteAllText(path, @"{""Wheel"":1}");
            Check(Settings.Load(path).Wheel == Mods.CtrlShift, "unsafe single modifier rejected");
            prefs.Wheel = Mods.AltShift;
            Check(prefs.Save(path) && Settings.Load(path).Wheel == Mods.AltShift, "saved wheel choice survives upgrade");
            File.WriteAllText(path, "broken");
            Check(Settings.Load(path).ShowLevel, "invalid file fallback");
        }
        finally { File.Delete(path); }
        string link = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".lnk");
        try
        {
            Check(Settings.SetAtLogin(true, link) && File.Exists(link), "startup shortcut in temporary folder");
            Check(Settings.SetAtLogin(false, link) && !File.Exists(link), "remove temporary shortcut");
        }
        finally { File.Delete(link); }
    }

    private static void Input()
    {
        using var input = new Shortcuts((_, _) => { });
        var prefs = new Settings();
        input.Configure(prefs, false);
        Check(input.MouseReady && input.KeyboardReady, "mouse and keyboard shortcuts register");
        using var other = new Shortcuts((_, _) => { });
        other.Configure(new Settings { Wheel = Mods.None }, false);
        Check(!other.KeyboardReady, "registration conflict detected");
        input.Configure(prefs, true);
        other.Configure(new Settings { Wheel = Mods.None }, false);
        Check(other.KeyboardReady, "pause releases hotkeys");
        var disabled = new Settings { Keys = Mods.None, Wheel = Mods.None };
        other.Configure(disabled, false);
        input.Configure(prefs, false);
        Check(input.KeyboardReady && input.MouseReady, "disabling both groups frees the original combination");
        input.Configure(disabled, false);
        const int blocker = 0x5060, check = 0x5061;
        Check(RegisterHotKey(0, blocker, (uint)prefs.Keys, 0x24), "reserve only the last key in the group");
        try
        {
            other.Configure(prefs, false);
            Check(!other.KeyboardReady && other.MouseReady, "partial hotkey conflict preserves the mouse");
            foreach (uint key in new uint[] { 0x21, 0x22 })
            {
                Check(RegisterHotKey(0, check, (uint)prefs.Keys, key), "roll back partial hotkey registration " + key);
                UnregisterHotKey(0, check);
            }
        }
        finally { UnregisterHotKey(0, blocker); }
        other.Configure(prefs, false);
        Check(other.KeyboardReady && other.MouseReady, "shortcut registration recovers after conflict clears");
    }

    // Dedicated desktop only. Observe focus changes on a real edit control
    // during startup and repeated adjustments, without injecting any input.
    private static void FocusRetention()
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var editor = new Forms.Form { Text = "Focus sample", Width = 420, Height = 220 };
        using var field = new Forms.TextBox { Text = "Keep this selection", Dock = Forms.DockStyle.Fill, Multiline = true };
        editor.Controls.Add(field);
        editor.Show();
        editor.Activate();
        field.Focus();
        field.Select(5, 4);
        Pump();
        bool Focused() => field.Focused && GetForegroundWindow() == editor.Handle && field.SelectedText == "this";
        Check(Focused(), "test editor owns the foreground and selection");
        int lost = 0;
        field.LostFocus += (_, _) => lost++;
        var target = new Target(editor.Handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(editor.Handle, out _));
        using var controller = new Brightness();
        var popup = new LevelPopup();
        var panel = new DimmerPanel(controller, new Settings(),
            () => [new WindowItem(target, "Editor", "Focus sample", null)], openAtStartup: true);
        // Count only this process's indicator. An unintended hide/show cycle
        // between two assertions would be invisible to an IsVisible check.
        int shown = 0, hidden = 0;
        EventProc observe = (_, kind, hwnd, id, child, _, _) =>
        {
            if (hwnd != popup.Handle || id != 0 || child != 0) return;
            if (kind == 0x8002) shown++;
            if (kind == 0x8003) hidden++;
        };
        var hook = SetWinEventHook(0x8002, 0x8003, 0, observe, (uint)Environment.ProcessId, 0, 0);
        try
        {
            Check(hook != 0, "monitor indicator visibility in the test process");
            popup.Prepare(Appearance.Light);
            controller.Prepare();
            panel.Open();
            var until = DateTime.UtcNow.AddSeconds(20);
            while (!panel.Ready && DateTime.UtcNow < until) Pump(50);
            Check(panel.Ready && Focused() && lost == 0, "launch keeps focus in the editor");
            panel.Open();
            panel.Hide();
            panel.Open();
            Pump();
            panel.Hide();
            Check(Focused() && lost == 0, "repeat launch and reopen preserve focus");
            foreach (int level in new[] { 75, 60, 40, 100, 115, 125, 150, 100 })
            {
                controller.Set(target, level);
                popup.Display(target, level);
                Pump(60);
                Check(controller.Level(target) == level && popup.IsVisible && Focused() && lost == 0,
                    $"editor keeps focus and selection with indicator at {level}%");
            }
            Pump(1100);
            Check(!popup.IsVisible && Focused() && lost == 0, "indicator timeout preserves focus");
            Check(shown == 1 && hidden == 1, $"eight adjustments produced {shown} indicator show and {hidden} hide");
            // Deliver only to this fixture's edit control. No global key injection.
            field.Clear();
            const string line = "Window Dimmer 0123456789 ";
            string expected = string.Concat(Enumerable.Repeat(line, 40));
            for (int i = 0; i < expected.Length; i++)
            {
                if (!PostMessage(field.Handle, 0x102, (int)expected[i], 1))
                    throw new InvalidOperationException("Could not queue fixture character");
                if (i % 10 != 0) continue;
                int level = i % 20 == 0 ? 55 : 65;
                controller.Set(target, level);
                popup.Display(target, level);
                Forms.Application.DoEvents();
            }
            Pump(150);
            Check(field.Text == expected && field.Focused && lost == 0 && GetForegroundWindow() == editor.Handle,
                $"editor received {expected.Length} directed characters in order during adjustments");
        }
        finally
        {
            if (hook != 0) UnhookWinEvent(hook);
            GC.KeepAlive(observe);
            panel.Close();
            popup.Close();
        }
    }

    private static void Preview()
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var brightness = new Brightness();
        using var a = new Forms.Form();
        using var b = new Forms.Form();
        using var c = new Forms.Form();
        using var d = new Forms.Form();
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string? Installed(string path) => File.Exists(path) ? path : null;
        var chrome = Installed(Path.Combine(programFiles, @"Google\Chrome\Application\chrome.exe"));
        var edge = Installed(Path.Combine(x86, @"Microsoft\Edge\Application\msedge.exe"));
        var kakao = Installed(Path.Combine(x86, @"Kakao\KakaoTalk\KakaoTalk.exe"));
        WindowItem SampleItem(Forms.Form window, string app, string title, string? icon, int level)
        {
            var target = new Target(window.Handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(window.Handle, out _));
            brightness.Set(target, level);
            return new WindowItem(target, title, app, icon);
        }
        // Fixed examples, independent of the user's actual desktop and window titles.
        var samples = new List<WindowItem>
        {
            SampleItem(a, "Chrome", "Research notes.pdf", chrome, 60),
            SampleItem(b, "Chrome", "YouTube Music", chrome, 100),
            SampleItem(c, "KakaoTalk", "Design team", kakao, 40),
            SampleItem(d, "Microsoft Edge", "Reading list", edge, 125)
        };
        Directory.CreateDirectory("artifacts");
        string preferences = Path.GetFullPath(Path.Combine("artifacts", "preview-settings.json"));
        var panel = new DimmerPanel(brightness, new Settings { Theme = Appearance.Light }, () => samples, preferences)
        {
            Topmost = false, Left = -6000, Top = -6000
        };
        panel.Reload();
        panel.Show();
        panel.LoadBrowser();
        void Until(Func<bool> done)
        {
            var deadline = DateTime.UtcNow.AddSeconds(25);
            while (!done() && DateTime.UtcNow < deadline) Pump(30);
            if (!done()) throw new TimeoutException("WebView2 did not respond: " + (panel.Content as TextBlock)?.Text);
        }
        Until(() => panel.Web != null);
        var web = panel.Web!;
        string Eval(string js)
        {
            Task<string> task = web.ExecuteScriptAsync(js);
            Until(() => task.IsCompleted);
            return task.GetAwaiter().GetResult();
        }
        Until(() => panel.Ready);
        Pump(450);
        Check(!panel.ShowActivated && !panel.IsActive, "loading the full panel preserves keyboard focus");
        Check(Eval("document.querySelectorAll('[role=slider]').length") == "4", "real React sliders rendered in WebView2");
        BitmapSource Save(string name)
        {
            Pump(320);
            using var stream = new MemoryStream();
            var task = web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            Until(() => task.IsCompleted);
            task.GetAwaiter().GetResult();
            File.WriteAllBytes(Path.Combine("artifacts", name + ".png"), stream.ToArray());
            stream.Position = 0;
            return BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }
        void Click(string selector)
        {
            Check(Eval("(() => {const el=document.querySelector('" + selector + "');if(!el)return false; el.click(); return true;})()") == "true",
                "button " + selector);
            Pump(180);
        }
        void Theme(string theme)
        {
            Eval("[...document.querySelectorAll('[role=tab]')].find(x => x.textContent === '" + theme +
                "').dispatchEvent(new MouseEvent('mousedown', {button:0,bubbles:true}))");
            Pump(160);
            Check(Settings.Load(preferences).Theme.ToString() == theme, theme + " preference persists");
        }

        var light = Save("light");
        Click("[aria-label=\"Settings\"]");
        Save("settings");
        Theme("Dark");
        Click("[aria-label=\"Back\"]");
        var dark = Save("dark");
        Comparison(light, dark);
        panel.ShortcutStatus(false, false);
        Pump(220);
        Check(Eval("document.querySelector('[role=alert]').innerText.includes('Keyboard and wheel')") == "true" &&
            Eval("document.querySelector('footer').innerText.includes('adjusted')") == "true", "no unavailable shortcut advertised");
        panel.ShortcutStatus(true, false);
        Pump(180);
        Check(Eval("document.querySelector('footer').innerText.includes('PgUp')") == "true", "keyboard hint when mouse is unavailable");
        panel.ShortcutStatus(true, true);
        Pump(180);
        Check(Eval("!document.querySelector('[role=alert]') && document.querySelector('footer').innerText.includes('Scroll')") == "true",
            "restored mouse hint and no stale warning");
        void Send(string data)
        {
            Eval("for(const command of [" + data + "]) window.chrome.webview.postMessage(command)");
            Pump(140);
        }
        Send("null,'bad',{action:'level',value:'no'},{action:'unknown'}, {action:'level',id:1,value:11}," +
             "{action:'level',id:1,value:0},{action:'level',id:1,value:155},{action:'level',id:1}," +
             "{action:'level',id:99999999,value:25},{action:'indicator'},{action:'theme',option:'1'}");
        Check(brightness.Level(samples[0].Target) == 60 && brightness.Count == 3 &&
            Settings.Load(preferences) is { Theme: Appearance.Dark, ShowLevel: true }, "invalid panel messages ignored");
        Eval("document.querySelector('[role=slider]').dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowLeft',bubbles:true}))");
        Pump(200);
        Check(brightness.Level(samples[0].Target) == 55 && brightness.Level(samples[1].Target) == 100, "slider controls the correct window");
        Send("{action:'level',id:2,value:130}");
        Check(brightness.Level(samples[1].Target) == 130 && brightness.Level(samples[0].Target) == 55,
            "adjusting above 100% leaves the first window unchanged");
        Check(Eval("document.querySelectorAll('[role=slider]')[1].getAttribute('aria-valuenow')") == "\"130\"" &&
            Eval("document.querySelectorAll('[role=slider]')[0].getAttribute('aria-valuenow')") == "\"55\"",
            "compact level updates reach the correct two sliders");
        Click("[aria-label=\"Pause dimming\"]");
        Check(brightness.Paused && Eval("document.querySelectorAll('[data-slot=slider][data-disabled]').length") == "4",
            "pause disables sliders");
        Send("{action:'level',id:1,value:25}");
        Check(brightness.Level(samples[0].Target) == 55, "a queued update cannot adjust a paused window");
        Click("footer button");
        Check(brightness.Count == 0 && !brightness.Paused, "reset all");
        Send("{action:'level',id:1,value:25}");
        Check(brightness.Level(samples[0].Target) == 25, "valid command reaches first live row");
        var old = samples[0];
        samples.RemoveAt(0);
        panel.Reload();
        samples.Add(old);
        panel.Reload();
        Send("{action:'level',id:1,value:90}");
        Check(brightness.Level(old.Target) == 25, "delayed command cannot target a recycled row");
        brightness.Reset();
        Click("[aria-label=\"Settings\"]");
        using (var file = new FileStream(preferences, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Send("{action:'theme',option:'Light'}");
            Check(Eval("document.querySelector('[role=alert]').innerText.includes('Unable to save')") == "true",
                "locked settings file shows a save warning");
        }
        Theme("Dark");
        Check(Eval("!document.querySelector('[role=alert]')") == "true", "save warning clears on recovery");
        Theme("Light");
        Theme("System");
        Click("[aria-label=\"Show brightness indicator\"]");
        Check(!Settings.Load(preferences).ShowLevel, "indicator switch");
        bool didQuit = false;
        panel.ExitRequested += () => didQuit = true;
        Click("[aria-label=\"Quit Window Dimmer\"]");
        Check(didQuit && panel.IsVisible, "quit reaches the native host before the panel closes");
        panel.Close();
        PopupAppearance();
    }

    private static void PopupAppearance()
    {
        var popup = new LevelPopup();
        try
        {
            foreach (var theme in new[] { Appearance.Light, Appearance.Dark })
            {
                popup.Prepare(theme);
                var bitmap = popup.Render(100, theme == Appearance.Dark, 1);
                int background = bitmap.GetPixel(6, 28).A;
                int text = 0;
                for (int y = 10; y < 46; y++)
                for (int x = 144; x < 194; x++)
                    text = Math.Max(text, (int)bitmap.GetPixel(x, y).A);
                Check(background is >= 228 and <= 231 && text == 255 && !popup.IsVisible,
                    $"{theme} popup background alpha {background}, opaque percentage alpha {text}");
                var shorter = popup.Render(10, theme == Appearance.Dark, 1);
                Check(ReferenceEquals(bitmap, shorter) && shorter.GetPixel(90, 28) != shorter.GetPixel(48, 28),
                    "reuse one bitmap and erase the old bar");
                Check(popup.Render(50, theme == Appearance.Dark, 2).Width == 404, "rebuild canvas at double DPI");
                popup.Dismiss();
            }
        }
        finally { popup.Close(); }
    }

    private static void Comparison(BitmapSource light, BitmapSource dark)
    {
        var page = new Grid
        {
            Width = 924, Height = 496,
            Background = new LinearGradientBrush(Color.FromRgb(244, 244, 245), Color.FromRgb(229, 229, 231), 20)
        };
        void Add(BitmapSource source, HorizontalAlignment alignment) => page.Children.Add(new Border
        {
            Background = new ImageBrush(source), Margin = new Thickness(38, 0, 38, 0), HorizontalAlignment = alignment,
            Width = 410, Height = 432, CornerRadius = new CornerRadius(14),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 22, ShadowDepth = 6, Direction = 270, Opacity = 0.14, Color = Color.FromRgb(26, 26, 26)
            }
        });
        Add(light, HorizontalAlignment.Left);
        Add(dark, HorizontalAlignment.Right);
        page.Measure(new Size(page.Width, page.Height));
        page.Arrange(new System.Windows.Rect(0, 0, page.Width, page.Height));
        page.UpdateLayout();
        var view = new RenderTargetBitmap(1848, 992, 192, 192, PixelFormats.Pbgra32);
        view.Render(page);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(view));
        using var file = File.Create(Path.Combine("artifacts", "preview.png"));
        png.Save(file);
    }

}
