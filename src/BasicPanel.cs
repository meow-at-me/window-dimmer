using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace WindowDimmer;

// A dependency-free recovery UI. It deliberately uses the same Brightness instance
// as the normal panel, so switching views never discards a live dimmer.
internal sealed partial class BasicPanel : DockPanel
{
    private readonly IPanelBrightness _brightness;
    private readonly Dictionary<Target, (TextBlock Label, Slider Slider, Button Reset)> _rows = new();
    private bool _updating;
    internal Slider SliderFor(Target target) => _rows[target].Slider;
    internal int RowCount => _rows.Count;

    internal BasicPanel(IPanelBrightness brightness, Action retry, Action hide, Action quit)
    {
        _brightness = brightness;
        InitializeComponent();
        Pause.Click += (_, _) => brightness.SetPaused(!brightness.Paused);
        ResetAll.Click += (_, _) => brightness.Reset();
        Retry.Click += (_, _) => retry();
        ClosePanel.Click += (_, _) => hide();
        Quit.Click += (_, _) => quit();
    }

    public void Sync(IReadOnlyList<WindowItem> items, string warning)
    {
        _updating = true;
        try
        {
            Warning.Text = warning;
            Warning.Visibility = string.IsNullOrEmpty(warning) ? Visibility.Collapsed : Visibility.Visible;
            Pause.Content = _brightness.Paused ? "Resume" : "Pause";
            ResetAll.IsEnabled = _brightness.Count > 0 || _brightness.Paused;
            if (!_rows.Keys.SequenceEqual(items.Select(i => i.Target)) || Rows.Children.Count == 0)
            {
                Rows.Children.Clear();
                _rows.Clear();
                foreach (var item in items)
                {
                    var target = item.Target;
                    var line = new DockPanel { Margin = new Thickness(0, 12, 0, 10) };
                    var reset = new Button { Width = 55, Height = 25, Padding = new Thickness(2), FontSize = 12,
                        FontFamily = new System.Windows.Media.FontFamily("Consolas"), ToolTip = "Reset to 100%" };
                    reset.SetResourceReference(Button.BorderBrushProperty, "Rim");
                    reset.Click += (_, _) => _brightness.Set(target, 100);
                    SetDock(reset, Dock.Right);
                    line.Children.Add(reset);
                    var label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                    line.Children.Add(label);
                    Rows.Children.Add(line);
                    var slider = new Slider
                    {
                        Minimum = 10, Maximum = Brightness.Maximum, SmallChange = 5, LargeChange = 10,
                        TickFrequency = 5, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true,
                        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 5)
                    };
                    slider.ValueChanged += (_, _) =>
                    {
                        if (!_updating && !_brightness.Paused) _brightness.Set(target, (int)slider.Value);
                    };
                    Rows.Children.Add(slider);
                    _rows[target] = (label, slider, reset);
                }
                if (items.Count == 0) Rows.Children.Add(new TextBlock { Text = "Open a window to adjust its brightness." });
            }
            foreach (var item in items)
            {
                var row = _rows[item.Target];
                if (!Equals(row.Label.Tag, item))
                {
                    row.Label.Tag = item;
                    row.Label.Inlines.Clear();
                    row.Label.Inlines.Add(new System.Windows.Documents.Run(item.App) { FontWeight = FontWeights.SemiBold, FontSize = 14 });
                    var title = new System.Windows.Documents.Run("   " + item.Title);
                    title.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                    row.Label.Inlines.Add(title);
                    AutomationProperties.SetName(row.Slider, item.App + " " + item.Title);
                    AutomationProperties.SetName(row.Reset, $"Reset {item.App} {item.Title} to 100%");
                }
                row.Slider.IsEnabled = row.Reset.IsEnabled = !_brightness.Paused;
                row.Slider.Value = _brightness.Level(item.Target);
                row.Reset.Content = $"{row.Slider.Value}%";
            }
        }
        finally { _updating = false; }
    }
}
