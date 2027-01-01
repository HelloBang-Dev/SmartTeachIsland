using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SmartTeachIsland;

/// <summary>提醒设置（落盘 reminder.json，和 island.json 分开）。</summary>
public sealed class ReminderSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>一条提醒在屏幕上停留几秒（提醒页可改）。</summary>
    public double Duration { get; set; } = 5;

    // 语音
    public bool Voice { get; set; } = true;
    public bool VoiceDefault { get; set; } = true;
    public string VoiceEngine { get; set; } = "EdgeTTS";
    public string VoiceName { get; set; } = "";
    public double VoiceVolume { get; set; } = 70;
    public string VoiceTest { get; set; } = "风带来了故事的种子，时间使之发芽。";

    // 强调特效
    public bool Effect { get; set; } = true;
    public bool EffectDefault { get; set; } = true;
    public double EffectQuality { get; set; } = 80;

    // 音效
    public bool Sound { get; set; }
    public double SoundVolume { get; set; } = 90;
    public string SoundPath { get; set; } = "";

    // 置顶
    public bool Topmost { get; set; } = true;
    public bool TopmostDefault { get; set; } = true;

    // 提供方
    public List<string> Order { get; set; } = new() { "lesson", "school-end", "weather", "action" };
    public bool OnLesson { get; set; } = true;
    public bool OnSchoolEnd { get; set; } = true;
    public bool OnWeather { get; set; } = true;
    public bool OnAction { get; set; } = true;

    public int PreStartSeconds { get; set; } = 60;
    public int OutPreStartSeconds { get; set; } = 600;
    public string PreTextIn { get; set; } = "准备上课，请回到座位并保持安静，做好上课准备。";
    public string PreMaskIn { get; set; } = "即将上课";
    public string PreTextOut { get; set; } = "下节课为户外课程，请合理规划时间，做好上课准备。";
    public string PreMaskOut { get; set; } = "即将上课";

    public bool IsOn(string id) => id switch
    {
        "lesson" => OnLesson,
        "school-end" => OnSchoolEnd,
        "weather" => OnWeather,
        "action" => OnAction,
        _ => true
    };

    public void SetOn(string id, bool v)
    {
        switch (id)
        {
            case "lesson": OnLesson = v; break;
            case "school-end": OnSchoolEnd = v; break;
            case "weather": OnWeather = v; break;
            case "action": OnAction = v; break;
        }
    }
}

public sealed record Provider(string Id, string Glyph, string Title, string Desc);

/// <summary>提醒内核：窗口、特效、提供方列表与配置读写。</summary>
public static class Reminders
{
    public static readonly Provider[] Providers =
    {
        new("lesson", "\uE7BE", "上下课提醒", "在准备上课、上课和下课时发出提醒，并预告下一节课程。"),
        new("school-end", "\uE7E8", "放学提醒", "在当天的课程结束后发出提醒。"),
        new("weather", "\uE9CA", "天气预警", "当有降雨或者极端天气时发出提醒。"),
        new("action", "\uE945", "行动提醒", "显示由行动发出的提醒。")
    };

    public static ReminderSettings Cfg { get; private set; } = new();

    /// <summary>顶栏在线时的内嵌渲染入口：把提醒直接画进 STI 主界面那一条（title, message, glyph, 秒数）。</summary>
    public static Action<string, string, string, double>? InlineShow;

    /// <summary>一条提醒停留几秒，统一从这里取。</summary>
    public static double Duration => Math.Clamp(Cfg.Duration <= 0 ? 5 : Cfg.Duration, 1, 30);

    /// <summary>
    /// 自习课全屏作业看板是否正铺着（STW 插件每秒刷新一次标记文件）。
    /// 铺着的时候顶栏和横幅提醒一律让位，别压在作业上。
    /// </summary>
    public static bool StudyFocus()
    {
        try
        {
            var f = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SmartTeachPen", "data", "plugins", "ink.kina.stp.stw", "data", "focus.on");
            if (!File.Exists(f)) return false;
            return (DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalSeconds < 30;
        }
        catch { return false; }
    }

    private static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SmartTeachPen", "data", "plugins", "ink.kina.stp.island");

    private static string PathFile => Path.Combine(Dir, "reminder.json");

    public static void Load()
    {
        try
        {
            var f = PathFile;
            if (File.Exists(f))
                Cfg = JsonSerializer.Deserialize<ReminderSettings>(File.ReadAllText(f)) ?? new ReminderSettings();
            if (Cfg.Order is null || Cfg.Order.Count == 0)
                Cfg.Order = Providers.Select(p => p.Id).ToList();
        }
        catch { Cfg = new ReminderSettings(); }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(PathFile, JsonSerializer.Serialize(Cfg, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    // ---------------- 弹出 ----------------

    private static readonly List<RemindWindow> Open = new();

    /// <summary>TTS 朗读入口：由插件在 OnLoad 里接到主程序的 TTS 服务（系统语音 / Edge 神经语音）。</summary>
    public static Action<string>? Say;

    public static void Show(string title, string message, string glyph = "\uE7ED")
    {
        if (!Cfg.Enabled) return;
        // 自习课作业看板铺着的时候不弹横幅，别挡住作业
        if (StudyFocus()) return;
        Speak(title, message);

        // 顶栏在的时候直接把提醒画进顶栏那一条，不另起窗口、不多一行
        var inline = InlineShow;
        if (inline is not null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    // CI 同款：提醒时来一发全屏强调特效，再让顶栏原地变成横幅
                    if (Cfg.Topmost && Cfg.Effect && Cfg.EffectQuality > 0) EffectOverlay.Play();
                    inline(title, message, glyph, Duration);
                }
                catch (Exception ex)
                {
                    try { File.AppendAllText(Path.Combine(Dir, "remind.log"), $"{DateTime.Now:HH:mm:ss} {ex}\r\n"); } catch { }
                }
            });
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (Cfg.Topmost && Cfg.Effect && Cfg.EffectQuality > 0) EffectOverlay.Play();
                var w = new RemindWindow(title, message, glyph, Cfg.Topmost, Duration);
                Open.Add(w);
                w.Closed += (_, _) => Open.Remove(w);
                w.Show();
                Stack();
            }
            catch (Exception ex)
            {
                try { File.AppendAllText(Path.Combine(Dir, "remind.log"), $"{DateTime.Now:HH:mm:ss} {ex}\r\n"); } catch { }
            }
        });
    }

    /// <summary>按设置里的语音开关，把这条提醒念出来（标题 + 正文）。</summary>
    public static void Speak(string title, string message)
    {
        if (!Cfg.Voice) return;
        var line = string.IsNullOrWhiteSpace(message) ? title : $"{title}。{message}";
        line = line.Replace("\r", " ").Replace("\n", " ").Trim();
        try { Say?.Invoke(line); }
        catch { }
    }

    /// <summary>没有宿主 TTS 时的兜底：用 Windows 自带语音念一句。</summary>
    public static void NativeSay(string text)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "powershell",
                Arguments = $"-NoProfile -WindowStyle Hidden -Command \"Add-Type -AssemblyName System.Speech; $s=New-Object System.Speech.Synthesis.SpeechSynthesizer; $s.Rate=0; $s.Speak('{text.Replace("'", "''")}')\"",
                CreateNoWindow = true,
                UseShellExecute = false
            };
            System.Diagnostics.Process.Start(psi);
        }
        catch { }
    }

    /// <summary>横幅尺寸变了之后重新排一下位置。</summary>
    public static void Relayout() => DispatcherTimer.RunOnce(Stack, TimeSpan.FromMilliseconds(80));

    private static void Stack()
    {
        if (Open.Count == 0) return;
        var screen = Open[0].Screens.Primary;
        var area = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
        var bar = IslandBar.LastRect;
        double y = bar.Height > 0 ? bar.Bottom + 8 : area.Y + 80;
        foreach (var w in Open.ToArray())
        {
            var sc = w.RenderScaling <= 0 ? 1 : w.RenderScaling;
            var wpx = (int)(w.Bounds.Width * sc);
            var hpx = (int)(w.Bounds.Height * sc);
            if (wpx <= 0 || hpx <= 0) continue;
            var x = bar.Width > 0
                ? bar.X + (bar.Width - wpx) / 2
                : area.X + (area.Width - wpx) / 2;
            w.PlaceTo(x, (int)y);
            y += hpx + 6;
        }
    }

    /// <summary>给看板/外部调用：设了提供方开关才弹。</summary>
    public static void ShowProvider(string id, string title, string message)
    {
        if (!Cfg.IsOn(id)) return;
        var glyph = Providers.FirstOrDefault(p => p.Id == id)?.Glyph ?? "\uE7ED";
        Show(title, message, glyph);
    }

    // ---------------- 设置页 ----------------

    public static Control BuildPage()
    {
        var root = new StackPanel { Spacing = 14 };
        var accent = Color.Parse("#2EC4A6");

        root.Children.Add(new TextBlock { Text = "提醒", FontSize = 24, FontWeight = FontWeight.Bold, Foreground = Brushes.White });
        root.Children.Add(new TextBlock
        {
            Text = "启用后将在重要事件发出醒目提醒，拖动提供方调整优先级。",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#9AA0A6")),
            Margin = new Thickness(0, -8, 0, 2)
        });

        // 启用提醒
        var enableCard = Card();
        var eg = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var gi = Icon("\uE7ED", accent);
        eg.Children.Add(gi);
        var et = new StackPanel { Spacing = 3, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        et.Children.Add(new TextBlock { Text = "启用提醒", FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White });
        et.Children.Add(new TextBlock
        {
            Text = "启用提醒后，将会在对重要事件发出醒目提醒。拖动提醒提供方以调整对应类型提醒的优先级。",
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.Parse("#9AA0A6")),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 520
        });
        Grid.SetColumn(et, 1);
        eg.Children.Add(et);
        var en = Switch(Cfg.Enabled, v => { Cfg.Enabled = v; Save(); });
        Grid.SetColumn(en, 2);
        eg.Children.Add(en);
        enableCard.Child = eg;
        root.Children.Add(enableCard);

        // 提醒显示时长（秒）
        var durCard = Card();
        var durStack = new StackPanel { Spacing = 12 };
        var durHead = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        durHead.Children.Add(Icon("\uE823", accent));
        var durText = new StackPanel { Spacing = 3, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        durText.Children.Add(new TextBlock { Text = "提醒显示时长", FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White });
        durText.Children.Add(new TextBlock
        {
            Text = "每条提醒在屏幕上停留几秒，上下课提醒和试一条提醒都按这个时长。",
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.Parse("#9AA0A6")),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 520
        });
        Grid.SetColumn(durText, 1);
        durHead.Children.Add(durText);

        var durValue = new TextBlock
        {
            Text = $"{Math.Clamp(Cfg.Duration <= 0 ? 5 : Cfg.Duration, 1, 30):0.#} 秒",
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(accent),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(durValue, 2);
        durHead.Children.Add(durValue);
        durStack.Children.Add(durHead);

        var durSlider = new Slider
        {
            Minimum = 1,
            Maximum = 30,
            Value = Math.Clamp(Cfg.Duration <= 0 ? 5 : Cfg.Duration, 1, 30),
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            Width = 560,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        durSlider.ValueChanged += (_, _) =>
        {
            Cfg.Duration = Math.Round(durSlider.Value);
            durValue.Text = $"{Cfg.Duration:0.#} 秒";
            Save();
        };
        durStack.Children.Add(durSlider);
        durCard.Child = durStack;
        root.Children.Add(durCard);

        // 两个页签
        var body = new Border { Child = new StackPanel() };
        var providerTab = new TabHost("提醒提供方");
        var advTab = new TabHost("高级设置");
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
        tabs.Children.Add(providerTab.Host);
        tabs.Children.Add(advTab.Host);
        root.Children.Add(tabs);

        providerTab.OnClick = () =>
        {
            body.Child = BuildProviders(accent, body);
            providerTab.SetActive(true);
            advTab.SetActive(false);
        };
        advTab.OnClick = () =>
        {
            body.Child = BuildAdvanced(accent);
            providerTab.SetActive(false);
            advTab.SetActive(true);
        };
        root.Children.Add(body);

        providerTab.OnClick();
        return root;
    }

    private static Control BuildProviders(Color accent, Border body)
    {
        var list = new StackPanel { Spacing = 0 };

        void Render()
        {
            list.Children.Clear();
            foreach (var id in Cfg.Order.ToList())
            {
                var p = Providers.FirstOrDefault(x => x.Id == id);
                if (p is null) continue;
                var rowCard = Card();
                rowCard.Margin = new Thickness(0, 0, 0, 0);
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
                var ic = Icon(p.Glyph, accent);
                g.Children.Add(ic);

                var txt = new StackPanel { Spacing = 2, Margin = new Thickness(14, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                txt.Children.Add(new TextBlock { Text = p.Title, FontSize = 13.5, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White });
                txt.Children.Add(new TextBlock
                {
                    Text = p.Desc,
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.Parse("#9AA0A6")),
                    TextWrapping = TextWrapping.Wrap
                });
                Grid.SetColumn(txt, 1);
                g.Children.Add(txt);

                var up = MiniButton("\uE70E", () =>
                {
                    var i = Cfg.Order.IndexOf(id);
                    if (i > 0) { (Cfg.Order[i - 1], Cfg.Order[i]) = (Cfg.Order[i], Cfg.Order[i - 1]); Save(); Render(); }
                });
                var arrows = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                arrows.Children.Add(up);

                var down = MiniButton("\uE70D", () =>
                {
                    var i = Cfg.Order.IndexOf(id);
                    if (i >= 0 && i < Cfg.Order.Count - 1) { (Cfg.Order[i + 1], Cfg.Order[i]) = (Cfg.Order[i], Cfg.Order[i + 1]); Save(); Render(); }
                });
                arrows.Children.Add(down);
                Grid.SetColumn(arrows, 2);
                g.Children.Add(arrows);

                var on = Switch(Cfg.IsOn(id), v => { Cfg.SetOn(id, v); Save(); });
                on.Margin = new Thickness(10, 0, 0, 0);
                Grid.SetColumn(on, 3);
                g.Children.Add(on);

                rowCard.Child = g;
                list.Children.Add(rowCard);
            }
        }

        Render();
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(list);
        var tip = new TextBlock
        {
            Text = "上下箭头调整顺序，顺序靠前的提供方优先弹出。点开关决定这一类提醒是否出现。",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#8A9099")),
            TextWrapping = TextWrapping.Wrap
        };
        panel.Children.Add(tip);

        var test = new Button { Content = "试一条提醒", FontSize = 12, Padding = new Thickness(14, 6) };
        test.Click += (_, _) => Show("上下课提醒", Cfg.PreTextIn, "\uE7BE");
        panel.Children.Add(test);
        return panel;
    }

    private static Control BuildAdvanced(Color accent)
    {
        var body = new StackPanel { Spacing = 10 };

        // 语音
        body.Children.Add(ExpandCard("\uE8D2", "启用提醒语音", "在发出提醒时用语音播报提醒内容。",
            Cfg.Voice, v => { Cfg.Voice = v; Save(); }, out var voiceBody));
        voiceBody.Children.Add(Check("默认启用", Cfg.VoiceDefault, v => { Cfg.VoiceDefault = v; Save(); }));
        voiceBody.Children.Add(LabelRow("语音引擎"));
        var engine = new ComboBox { ItemsSource = new[] { "EdgeTTS", "系统 TTS" }, SelectedIndex = Cfg.VoiceEngine == "系统 TTS" ? 1 : 0, FontSize = 12, Width = 220 };
        engine.SelectionChanged += (_, _) => { Cfg.VoiceEngine = engine.SelectedIndex == 1 ? "系统 TTS" : "EdgeTTS"; Save(); };
        voiceBody.Children.Add(engine);
        voiceBody.Children.Add(LabelRow("说话人"));
        var who = new ComboBox
        {
            ItemsSource = new[]
            {
                "（跟随主程序设置）",
                "晓晓 · 女声（默认，最自然）",
                "晓伊 · 女声（偏年轻）",
                "云希 · 男声（青年）",
                "云扬 · 男声（播报腔）"
            },
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        who.SelectedIndex = Math.Max(0, who.ItemsSource.Cast<string>().ToList().IndexOf(Cfg.VoiceName));
        who.SelectionChanged += (_, _) =>
        {
            if (who.SelectedItem is string s) { Cfg.VoiceName = who.SelectedIndex <= 0 ? "" : s; Save(); }
        };
        voiceBody.Children.Add(who);
        voiceBody.Children.Add(new TextBlock
        {
            Text = "注意：EdgeTTS 需要联网工作，并且可能存在一定延迟。",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#8A9099")),
            TextWrapping = TextWrapping.Wrap
        });
        voiceBody.Children.Add(LabelRow("测试朗读文本"));
        var tts = new TextBox { Text = Cfg.VoiceTest, FontSize = 12 };
        tts.TextChanged += (_, _) => { Cfg.VoiceTest = tts.Text ?? ""; Save(); };
        voiceBody.Children.Add(tts);

        var trySay = new Button
        {
            Content = "试听",
            FontSize = 12,
            Padding = new Thickness(16, 6),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        trySay.Click += (_, _) =>
        {
            var text = string.IsNullOrWhiteSpace(Cfg.VoiceTest) ? "测试一下声音" : Cfg.VoiceTest;
            try { Say?.Invoke(text); } catch { }
        };
        voiceBody.Children.Add(trySay);

        // 特效
        body.Children.Add(ExpandCard("\uE8F1", "启用提醒强调特效", "启用后，发出提醒时会播放全屏强调特效。",
            Cfg.Effect, v => { Cfg.Effect = v; Save(); }, out var fxBody));
        fxBody.Children.Add(Check("默认启用", Cfg.EffectDefault, v => { Cfg.EffectDefault = v; Save(); }));
        fxBody.Children.Add(LabelRow("提醒特效渲染精度"));
        fxBody.Children.Add(Slider4(Cfg.EffectQuality, v => { Cfg.EffectQuality = v; Save(); }));
        fxBody.Children.Add(new TextBlock
        {
            Text = "提醒特效渲染时的精度，使用较低的精度性能可以获得较好的性能。",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#8A9099")),
            TextWrapping = TextWrapping.Wrap
        });

        // 音效
        body.Children.Add(ExpandCard("\uE8D6", "启用提醒音效", "启用后，发出提醒时会播放音效。",
            Cfg.Sound, v => { Cfg.Sound = v; Save(); }, out var sndBody));
        sndBody.Children.Add(Check("默认启用", false, _ => { }));
        sndBody.Children.Add(LabelRow("音效音量"));
        sndBody.Children.Add(Slider4(Cfg.SoundVolume, v => { Cfg.SoundVolume = v; Save(); }));
        sndBody.Children.Add(LabelRow("自定义音效"));
        var snd = new TextBox { Text = Cfg.SoundPath, Watermark = "（默认音效）", FontSize = 12 };
        snd.TextChanged += (_, _) => { Cfg.SoundPath = snd.Text ?? ""; Save(); };
        sndBody.Children.Add(snd);

        // 置顶
        body.Children.Add(ExpandCard("\uE74A", "置顶提醒", "在发出提醒时强制显示并置顶主界面。",
            Cfg.Topmost, v => { Cfg.Topmost = v; Save(); }, out var topBody));
        topBody.Children.Add(Check("默认启用", Cfg.TopmostDefault, v => { Cfg.TopmostDefault = v; Save(); }));

        return body;
    }

    // ---------------- 小控件 ----------------

    private static Border Card() => new()
    {
        Background = new SolidColorBrush(Color.Parse("#22FFFFFF")),
        BorderBrush = new SolidColorBrush(Color.Parse("#1FFFFFFF")),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(14, 12)
    };

    private static Control Icon(string glyph, Color accent) => new Border
    {
        Width = 34,
        Height = 34,
        CornerRadius = new CornerRadius(9),
        Background = new SolidColorBrush(Color.FromArgb(38, accent.R, accent.G, accent.B)),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets"),
            FontSize = 16,
            Foreground = new SolidColorBrush(accent),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        }
    };

    private static ToggleSwitch Switch(bool value, Action<bool> changed)
    {
        var t = new ToggleSwitch { IsChecked = value, OnContent = "开", OffContent = "关", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        t.IsCheckedChanged += (_, _) => changed(t.IsChecked == true);
        return t;
    }

    private static CheckBox Check(string text, bool value, Action<bool> changed)
    {
        var c = new CheckBox { Content = text, IsChecked = value, FontSize = 12.5 };
        c.IsCheckedChanged += (_, _) => changed(c.IsChecked == true);
        return c;
    }

    private static TextBlock LabelRow(string text) => new()
    {
        Text = text,
        FontSize = 12.5,
        Foreground = Brushes.White,
        Margin = new Thickness(0, 6, 0, 2)
    };

    private static Slider Slider4(double value, Action<double> changed)
    {
        var s = new Slider { Minimum = 0, Maximum = 100, Value = value, Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
        s.ValueChanged += (_, e) => changed(Math.Round(e.NewValue));
        return s;
    }

    private static Button MiniButton(string glyph, Action click)
    {
        var b = new Button
        {
            Content = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets"),
                FontSize = 12
            },
            Width = 30,
            Height = 26,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
        b.Click += (_, _) => click();
        return b;
    }

    private sealed class TabHost
    {
        public readonly StackPanel Host = new() { Orientation = Orientation.Horizontal };
        private readonly TextBlock _text = new() { FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _line = new() { Height = 2, Background = Brushes.Transparent, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 6, 0, 0) };
        public Action? OnClick;

        public TabHost(string title)
        {
            _text.Text = title;
            var stack = new StackPanel();
            stack.Children.Add(_text);
            stack.Children.Add(_line);
            Host.Children.Add(stack);
            Host.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
            Host.PointerPressed += (_, _) => OnClick?.Invoke();
        }

        public void SetActive(bool on)
        {
            _text.Foreground = new SolidColorBrush(Color.Parse(on ? "#FFFFFF" : "#9AA0A6"));
            _text.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
            _line.Background = on ? new SolidColorBrush(Color.Parse("#2EC4A6")) : Brushes.Transparent;
        }
    }

    private static Control ExpandCard(string glyph, string title, string desc, bool value, Action<bool> changed, out StackPanel body)
    {
        var card = Card();
        var outer = new StackPanel { Spacing = 8 };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        head.Children.Add(Icon(glyph, Color.Parse("#2EC4A6")));
        var tt = new StackPanel { Spacing = 2, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        tt.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White });
        tt.Children.Add(new TextBlock
        {
            Text = desc,
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.Parse("#9AA0A6")),
            TextWrapping = TextWrapping.Wrap
        });
        Grid.SetColumn(tt, 1);
        head.Children.Add(tt);
        var sw = Switch(value, changed);
        Grid.SetColumn(sw, 2);
        head.Children.Add(sw);
        outer.Children.Add(head);

        body = new StackPanel { Spacing = 4, Margin = new Thickness(48, 2, 0, 0) };
        outer.Children.Add(body);
        card.Child = outer;
        return card;
    }
}








