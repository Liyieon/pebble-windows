using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PebbleCursor.Core;

namespace PebbleCursor;

/// <summary>Size, speed and distance as in the playground, plus the switches. Every change works at once and is saved.</summary>
sealed class SettingsWindow : Window
{
    static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0xEC, 0xEE, 0xF2)), Dim = new SolidColorBrush(Color.FromRgb(0xA9, 0xAE, 0xB8));
    readonly StackPanel list = new() { Margin = new Thickness(24, 20, 24, 24) };

    public SettingsWindow(App app)
    {
        var s = app.Settings;
        Title = "Pebble 游標"; Width = 380; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(0x17, 0x18, 0x1C)); Foreground = Ink; FontFamily = new FontFamily("Segoe UI, Microsoft JhengHei UI"); FontSize = 14;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/PebbleCursor;component/cursor.ico"));
        Content = list;
        Check("顯示 Pebble", app.HotKeyWorks ? "Ctrl+Alt+M" : null, s.Shown, app.Show);
        Slide("大小", 56, 180, 4, s.Size, v => $"{v:0} px", v => s.Size = v);
        Slide("跟隨速度", .4, 1.8, .1, s.Pace, v => $"{v:0.0}×", v => s.Pace = v);
        Slide("和游標的距離", .7, 2, .1, s.Gap, v => $"{v:0.0}×", v => s.Gap = v);
        Check("反應 Claude 的狀態", "只讀取 Claude Code 的對話紀錄", s.Claude, v => { s.Claude = v; app.Changed(); });
        Check("全螢幕時躲起來", null, s.HideFullscreen, v => { s.HideFullscreen = v; app.Changed(); });
        Check("開機時啟動", null, Autostart.IsOn, Autostart.Set);

        void Slide(string name, double min, double max, double step, double now, Func<double, string> show, Action<double> set)
        {
            var row = new DockPanel { Margin = new Thickness(0, 14, 0, 4) }; var value = new TextBlock { Text = show(now), FontWeight = FontWeights.SemiBold };
            DockPanel.SetDock(value, Dock.Right); row.Children.Add(value); row.Children.Add(new TextBlock { Text = name, Foreground = Dim });
            var bar = new Slider { Minimum = min, Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true, SmallChange = step, LargeChange = step * 2, Value = now };
            System.Windows.Automation.AutomationProperties.SetName(bar, name);
            bar.ValueChanged += (_, e) => { var v = Math.Round(e.NewValue, 1); value.Text = show(v); set(v); app.Changed(); };
            list.Children.Add(row); list.Children.Add(bar);
        }
        void Check(string name, string? note, bool now, Action<bool> set)
        {
            var text = new StackPanel(); text.Children.Add(new TextBlock { Text = name, Foreground = Ink });
            if (note is not null) text.Children.Add(new TextBlock { Text = note, Foreground = Dim, FontSize = 12 });
            var box = new CheckBox { Content = text, IsChecked = now, Margin = new Thickness(0, 12, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
            box.Click += (_, _) => set(box.IsChecked == true); list.Children.Add(box);
        }
    }
}
