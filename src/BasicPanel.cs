using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace WindowDimmer;

// A dependency-free recovery UI. It deliberately uses the same Brightness instance
// as the normal panel, so switching views never discards a live dimmer.
internal sealed class BasicPanel : DockPanel
{
    private readonly Brightness _brightness;
    private readonly StackPanel _list = new();
    private readonly Dictionary<Target, (TextBlock Label, Slider Slider, Button Reset)> _rows = new();
    private readonly TextBlock _warning = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private bool _updating;
    internal Button Retry { get; }
    internal Button Pause { get; }
    internal Button ResetAll { get; }
    internal Slider SliderFor(Target target) => _rows[target].Slider;
    internal int RowCount => _rows.Count;

    internal BasicPanel(Brightness brightness, Action retry, Action hide, Action quit)
    {
        _brightness = brightness;
        Margin = new Thickness(14);
        var header = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        var close = ActionButton("Hide", hide);
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(new TextBlock
        {
            Text = "Window Dimmer", FontSize = 17, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        Children.Add(header);

        var actions = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        actions.Children.Add(Pause = ActionButton("Pause", () => brightness.SetPaused(!brightness.Paused)));
        actions.Children.Add(ResetAll = ActionButton("Reset all", brightness.Reset));
        actions.Children.Add(Retry = ActionButton("Retry panel", retry));
        actions.Children.Add(ActionButton("Quit", quit));
        Children.Add(actions);
        var body = new StackPanel();
        body.Children.Add(new TextBlock
        {
            Text = "Basic controls · The full panel couldn't load. Retry or repair Microsoft Edge WebView2.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 6)
        });
        body.Children.Add(_warning);
        body.Children.Add(_list);
        Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        SetResourceReference(TextBlock.ForegroundProperty, "Ink");
    }

    private static Button ActionButton(string label, Action action)
    {
        var button = new Button { Content = label, Margin = new Thickness(2), Padding = new Thickness(8, 5, 8, 5) };
        button.Click += (_, _) => action();
        return button;
    }

    public void Sync(IReadOnlyList<WindowItem> items, string warning)
    {
        _updating = true;
        try
        {
            _warning.Text = warning;
            Pause.Content = _brightness.Paused ? "Resume" : "Pause";
            ResetAll.IsEnabled = _brightness.Count > 0 || _brightness.Paused;
            if (!_rows.Keys.SequenceEqual(items.Select(i => i.Target)) || _list.Children.Count == 0)
            {
                _list.Children.Clear();
                _rows.Clear();
                foreach (var item in items)
                {
                    var target = item.Target;
                    var label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 10, 2, 0) };
                    _list.Children.Add(label);
                    var line = new DockPanel();
                    var reset = ActionButton("100%", () => _brightness.Set(target, 100));
                    reset.Width = 60;
                    reset.ToolTip = "Reset to 100%";
                    SetDock(reset, Dock.Right);
                    line.Children.Add(reset);
                    var slider = new Slider
                    {
                        Minimum = 10, Maximum = Brightness.Maximum, SmallChange = 5, LargeChange = 10,
                        TickFrequency = 5, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    slider.ValueChanged += (_, _) =>
                    {
                        if (!_updating && !_brightness.Paused) _brightness.Set(target, (int)slider.Value);
                    };
                    line.Children.Add(slider);
                    _list.Children.Add(line);
                    _rows[target] = (label, slider, reset);
                }
                if (items.Count == 0) _list.Children.Add(new TextBlock { Text = "Open a window to adjust its brightness." });
            }
            foreach (var item in items)
            {
                var row = _rows[item.Target];
                row.Label.Text = item.App + "   " + item.Title;
                AutomationProperties.SetName(row.Slider, row.Label.Text);
                row.Slider.IsEnabled = row.Reset.IsEnabled = !_brightness.Paused;
                row.Slider.Value = _brightness.Level(item.Target);
                row.Reset.Content = $"{row.Slider.Value}%";
            }
        }
        finally { _updating = false; }
    }
}
