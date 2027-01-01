using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using System.Linq;

namespace SmartTeachIsland;

/// <summary>CI 同款提醒窗：无系统标题栏、圆角深色卡、顶部居中、自动消失。</summary>
public sealed class RemindWindow : Window
{
    private readonly DispatcherTimer _life;

    public RemindWindow(string title, string message, string glyph, bool topmost)
    {
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Background = Brushes.Transparent;
        Topmost = topmost;
        ShowInTaskbar = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Focusable = false;

        var accent = Color.Parse("#2EC4A6");

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };

        var badge = new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(46, accent.R, accent.G, accent.B)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets"),
                FontSize = 21,
                Foreground = new SolidColorBrush(accent),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        grid.Children.Add(badge);

        var text = new StackPanel { Spacing = 5, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 19,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            FontFamily = new FontFamily("Microsoft YaHei UI,Segoe UI")
        });
        text.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.Parse("#C7CBD2")),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 560,
            LineHeight = 20
        });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.Parse("#F2161922")),
            BorderBrush = new SolidColorBrush(Color.Parse("#26FFFFFF")),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(24, 20),
            Child = grid
        };
        Content = card;

        Opacity = 0;
        card.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(160) } };

        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            var area = Screens.Primary?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
            var sc = RenderScaling <= 0 ? 1 : RenderScaling;
            var w = (int)(Bounds.Width * sc);
            var h = (int)(Bounds.Height * sc);
            if (w <= 0) w = (int)(620 * sc);
            if (h <= 0) h = (int)(100 * sc);
            Position = new PixelPoint(area.X + Math.Max(0, (area.Width - w) / 2), area.Y + 80);
            Opacity = 1;
        }, DispatcherPriority.Loaded);

        _life = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _life.Tick += (_, _) =>
        {
            _life.Stop();
            Opacity = 0;
            DispatcherTimer.RunOnce(Close, TimeSpan.FromMilliseconds(220));
        };
        Opened += (_, _) => _life.Start();
        Closed += (_, _) => _life.Stop();

        PointerPressed += (_, _) =>
        {
            _life.Stop();
            Opacity = 0;
            DispatcherTimer.RunOnce(Close, TimeSpan.FromMilliseconds(150));
        };
    }
}

/// <summary>全屏强调特效：无边框、不挡操作、自动淡出。</summary>
public sealed class EffectOverlay : Window
{
    public EffectOverlay()
    {
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        IsHitTestVisible = false;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;

        var accent = Color.Parse("#2EC4A6");
        Content = new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(46, accent.R, accent.G, accent.B), 0),
                    new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 0.55)
                }
            }
        };

        Opened += (_, _) =>
        {
            var area = Screens.Primary?.Bounds ?? new PixelRect(0, 0, 1920, 1080);
            Position = new PixelPoint(area.X, area.Y);
            Width = area.Width / Math.Max(RenderScaling, 0.1);
            Height = area.Height / Math.Max(RenderScaling, 0.1);
            Opacity = 1;
            var fade = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            var steps = 0;
            fade.Tick += (_, _) =>
            {
                steps++;
                Opacity = Math.Max(0, 1 - steps / 30.0);
                if (steps >= 30)
                {
                    fade.Stop();
                    Close();
                }
            };
            fade.Start();
        };
    }

    public static void Play()
    {
        try { new EffectOverlay().Show(); } catch { }
    }
}

/// <summary>上下课/放学提醒引擎：盯课表时刻，到点弹 CI 同款提醒。</summary>
public static class ReminderEngine
{
    private static DispatcherTimer? _timer;
    private static IslandConfig? _cfg;
    private static readonly HashSet<string> _fired = new();

    public static void Attach(IslandConfig cfg)
    {
        _cfg = cfg;
        Detach();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    public static void Detach()
    {
        _timer?.Stop();
        _timer = null;
    }

    private static void Tick()
    {
        // 触发文件：写一行文本即弹一条提醒（外部/自动化自检用）
        try
        {
            var trig = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SmartTeachPen", "data", "plugins", "ink.kina.stp.island", "remind.now");
            if (System.IO.File.Exists(trig))
            {
                var t = System.IO.File.ReadAllText(trig).Trim();
                System.IO.File.Delete(trig);
                if (!string.IsNullOrWhiteSpace(t)) Reminders.Show("提醒", t, "\uE7ED");
            }
        }
        catch { }

        if (_cfg is null || !Reminders.Cfg.Enabled) return;
        var now = DateTime.Now;
        var day = now.ToString("yyyyMMdd");
        if (now.Second != 0) return;

        var periods = _cfg.Periods;
        if (periods is null || periods.Count == 0) return;

        for (var i = 0; i < periods.Count; i++)
        {
            var p = periods[i];
            if (TimeOf(now, p.Start) is { } st && now.Hour == st.Hours && now.Minute == st.Minutes)
            {
                var key = $"{day}-start-{i}";
                if (_fired.Add(key))
                {
                    var subject = SubjectOf(now, i);
                    Reminders.ShowProvider("lesson", "上课提醒",
                        string.IsNullOrWhiteSpace(subject) ? "上课时间到了，请回到座位。" : $"《{subject}》上课时间到了，请回到座位。");
                    if (Reminders.Cfg.Voice) Speak($"上课提醒，{subject}，现在开始上课");
                }
            }

            if (TimeOf(now, p.End) is { } et && now.Hour == et.Hours && now.Minute == et.Minutes)
            {
                var key = $"{day}-end-{i}";
                if (_fired.Add(key))
                {
                    if (i == periods.Count - 1)
                    {
                        Reminders.ShowProvider("school-end", "放学提醒", "今天的课程已经结束，请整理好物品，路上注意安全。");
                        if (Reminders.Cfg.Voice) Speak("放学提醒，今天的课程已经结束");
                    }
                    else
                    {
                        Reminders.ShowProvider("lesson", "下课提醒", "下课时间到了，记得休息一下。");
                    }
                }
            }
        }
    }

    private static string SubjectOf(DateTime now, int index)
    {
        try
        {
            var wd = ((int)now.DayOfWeek + 6) % 7;
            var rows = _cfg?.Subjects;
            if (rows is null || rows.Count <= wd || index >= rows[wd].Count) return "";
            return rows[wd][index] ?? "";
        }
        catch { return ""; }
    }

    private static TimeSpan? TimeOf(DateTime now, string hhmm)
    {
        if (string.IsNullOrWhiteSpace(hhmm)) return null;
        return TimeSpan.TryParse(hhmm.Trim(), out var t) ? t : null;
    }

    private static void Speak(string text)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "powershell",
                Arguments = $"-NoProfile -Command \"Add-Type -AssemblyName System.Speech; $s=New-Object System.Speech.Synthesis.SpeechSynthesizer; $s.Rate=0; $s.Speak('{text.Replace("'", "''")}')\"",
                CreateNoWindow = true,
                UseShellExecute = false
            };
            System.Diagnostics.Process.Start(psi);
        }
        catch { }
    }
}



