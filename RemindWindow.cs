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

/// <summary>CI 同款横幅提醒：贴着顶栏下沿、与顶栏同宽同色，左边图标圆牌、中间标题+正文、底部倒计时条。</summary>
public sealed class RemindWindow : Window
{
    private const double LifeMsDefault = 5000;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int w, int h, uint flags);

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001, SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;

    /// <summary>用 Win32 精确定位（Avalonia 的 Position 对这类窗不可靠）。</summary>
    public void PlaceTo(int x, int y)
    {
        try
        {
            if (TryGetPlatformHandle() is { Handle: var h } && h != IntPtr.Zero)
                SetWindowPos(h, Topmost ? HWND_TOPMOST : IntPtr.Zero, x, y, 0, 0,
                    SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            else
                Position = new PixelPoint(x, y);
        }
        catch { }
    }

    private readonly DispatcherTimer _life;
    private readonly Border _fill = new();
    private double _barWidth;
    private readonly double _lifeMs;

    public RemindWindow(string title, string message, string glyph, bool topmost, double seconds = 5)
    {
        _lifeMs = seconds > 0 ? seconds * 1000 : LifeMsDefault;
        SystemDecorations = SystemDecorations.None;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Background = Brushes.Transparent;
        Topmost = topmost;
        ShowInTaskbar = false;
        CanResize = false;
        SizeToContent = SizeToContent.Manual;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Focusable = false;

        var accent = Color.Parse("#2EC4A6");

        // 与顶栏同宽：顶栏已经排好版就用它的实际宽度
        var sc = 1.0;
        var barW = 0.0;
        try
        {
            var scr = Screens.Primary;
            if (scr is not null && scr.Scaling > 0)
            {
                sc = scr.Scaling;
                if (IslandBar.LastRect.Width > 0) barW = IslandBar.LastRect.Width / sc;
            }
        }
        catch { }
        Width = Math.Max(320, barW);
        Height = 78;
        _barWidth = Width - 36;

        var badge = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(19),
            Background = new SolidColorBrush(Color.FromArgb(40, accent.R, accent.G, accent.B)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets"),
                FontSize = 18,
                Foreground = new SolidColorBrush(accent),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var text = new StackPanel { Spacing = 3, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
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
            LineHeight = 19
        });

        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), VerticalAlignment = VerticalAlignment.Center };
        line.Children.Add(badge);
        Grid.SetColumn(text, 1);
        line.Children.Add(text);

        _fill.HorizontalAlignment = HorizontalAlignment.Left;
        _fill.CornerRadius = new CornerRadius(2);
        _fill.Background = new SolidColorBrush(accent);
        _fill.Width = _barWidth;

        var track = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 8) };
        track.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.Parse("#26FFFFFF")),
            CornerRadius = new CornerRadius(2)
        });
        track.Children.Add(_fill);

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        root.Children.Add(line);
        Grid.SetRow(track, 1);
        root.Children.Add(track);

        Content = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.Parse("#CC1B1E22")),
            Padding = new Thickness(18, 10, 18, 0),
            Child = root
        };

        // 从顶栏下沿滑下来 + 淡入
        Opacity = 0;
        RenderTransform = new TranslateTransform(0, -10);
        Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(180) },
            new DoubleTransition { Property = TranslateTransform.YProperty, Duration = TimeSpan.FromMilliseconds(180) }
        };

        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            // 这时才拿得到真实的 RenderScaling：按顶栏实际宽度对齐
            var sc2 = RenderScaling <= 0 ? 1 : RenderScaling;
            var px = IslandBar.LastRect.Width;
            if (px > 0)
            {
                var want = Math.Max(320, px / sc2);
                if (Math.Abs(Width - want) > 1)
                {
                    Width = want;
                    _barWidth = want - 36;
                    _fill.Width = _barWidth;
                }
            }
            Opacity = 1;
            if (RenderTransform is TranslateTransform t) t.Y = 0;
            Reminders.Relayout();
        }, DispatcherPriority.Loaded);

        // 倒计时进度条
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        tick.Tick += (_, _) =>
        {
            var left = 1 - sw.Elapsed.TotalMilliseconds / _lifeMs;
            _fill.Width = Math.Max(0, _barWidth * left);
        };
        tick.Start();
        Closed += (_, _) => tick.Stop();

        _life = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_lifeMs) };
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
        SystemDecorations = SystemDecorations.None;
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
        // 自习课作业看板正铺着时不要弹横幅，别挡住作业
        if (Reminders.StudyFocus()) return;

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
}







