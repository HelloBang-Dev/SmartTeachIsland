using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SmartTeachPen.Sdk;

namespace SmartTeachIsland;

/// <summary>STI 的配置：三块组件开关、字号，加上课表（每天节次 + 科目）。</summary>
public sealed class IslandConfig
{
    public bool ShowClock { get; set; } = true;
    public bool ShowWeather { get; set; } = true;
    public bool ShowTimetable { get; set; } = true;
    public double FontScale { get; set; } = 1.0;
    public string City { get; set; } = "";

    /// <summary>时钟走 24 小时制（关掉是 12 小时制带 AM/PM）。</summary>
    public bool Hour24 { get; set; } = true;
    /// <summary>时钟显示到秒。</summary>
    public bool ShowSeconds { get; set; }
    /// <summary>时钟下面那行日期。</summary>
    public bool ShowDate { get; set; } = true;
    /// <summary>顶栏组件的排列顺序，取值 clock / weather / timetable。</summary>
    public List<string> Order { get; set; } = DefaultOrder();

    /// <summary>版式版本：2 = 时间/日期/天气/课程一条横排（按设计稿）。老配置读进来会自动升级顺序。</summary>
    public int LayoutVersion { get; set; }

    public static List<string> DefaultOrder() => new() { "clock", "weather", "timetable" };

    public List<Period> Periods { get; set; } = Period.Default();
    /// <summary>7 天（周一..周日）每天一套科目名，长度跟 Periods 一致。</summary>
    public List<List<string>> Subjects { get; set; } = DefaultSubjects();
    public int FirstDayOfWeek { get; set; } = 1; // 1 = 周一

    /// <summary>当前课表档案名（导入 CSES 时记下文件名）。</summary>
    public string ProfileName { get; set; } = "";
    /// <summary>临时课表生效日期（yyyy-MM-dd），只对这一天覆盖。</summary>
    public string TempDate { get; set; } = "";
    /// <summary>临时课表的科目覆盖，空串表示沿用当天原科目。</summary>
    public List<string> TempSubjects { get; set; } = new();
    /// <summary>换课历史，两两一组记下被互换的星期下标，供撤销用。</summary>
    public List<int> SwapLog { get; set; } = new();

    /// <summary>某一天实际要上的科目：临时课表命中当天就用临时表，否则用档案里的日常课表。</summary>
    public List<string> SubjectsOn(DateTime date)
    {
        var day = ((int)date.DayOfWeek + 6) % 7;
        var daily = day < Subjects.Count ? Subjects[day] : new List<string>();
        if (TempDate == date.ToString("yyyy-MM-dd") && TempSubjects.Count > 0)
        {
            var merged = new List<string>();
            for (var i = 0; i < Periods.Count; i++)
            {
                var t = i < TempSubjects.Count ? TempSubjects[i] : "";
                merged.Add(string.IsNullOrWhiteSpace(t) ? (i < daily.Count ? daily[i] : "") : t);
            }
            return merged;
        }
        return daily;
    }

    public static List<Period> Default() => new()
    {
        new Period("第 1 节", "08:00", "08:45"),
        new Period("第 2 节", "08:55", "09:40"),
        new Period("第 3 节", "10:00", "10:45"),
        new Period("第 4 节", "10:55", "11:40"),
        new Period("第 5 节", "14:00", "14:45"),
        new Period("第 6 节", "14:55", "15:40"),
        new Period("第 7 节", "16:00", "16:45"),
        new Period("第 8 节", "16:55", "17:40")
    };

    public static List<List<string>> DefaultSubjects()
    {
        var days = new List<List<string>>();
        for (var d = 0; d < 7; d++)
            days.Add(Enumerable.Repeat("", 8).ToList());
        return days;
    }

    public IslandConfig Normalize()
    {
        FontScale = Math.Clamp(FontScale, 0.8, 1.8);
        // 老配置里的顺序（课表在前）升级到设计稿的顺序：时间 → 天气 → 课程
        if (LayoutVersion < 2)
        {
            LayoutVersion = 2;
            Order = DefaultOrder();
        }
        if (Periods.Count == 0) Periods = Default();
        while (Subjects.Count < 7) Subjects.Add(Enumerable.Repeat("", Periods.Count).ToList());
        for (var i = 0; i < Subjects.Count; i++)
        {
            while (Subjects[i].Count < Periods.Count) Subjects[i].Add("");
            if (Subjects[i].Count > Periods.Count) Subjects[i] = Subjects[i].Take(Periods.Count).ToList();
        }

        // 顺序表要去重、丢掉不认识的值、再把漏掉的补齐，外部手改 json 也不会把看板排乱
        var known = DefaultOrder();
        var clean = new List<string>();
        foreach (var id in Order ?? new List<string>())
            if (known.Contains(id) && !clean.Contains(id)) clean.Add(id);
        foreach (var id in known)
            if (!clean.Contains(id)) clean.Add(id);
        Order = clean;

        while (TempSubjects.Count < Periods.Count) TempSubjects.Add("");
        if (TempSubjects.Count > Periods.Count) TempSubjects = TempSubjects.Take(Periods.Count).ToList();

        return this;
    }
}

public sealed class Period
{
    public string Name { get; set; } = "";
    public string Start { get; set; } = "08:00";
    public string End { get; set; } = "08:45";

    public Period() { }
    public Period(string name, string start, string end) { Name = name; Start = start; End = end; }

    public static List<Period> Default() => IslandConfig.Default();

    public TimeSpan StartTime => Parse(Start);
    public TimeSpan EndTime => Parse(End);

    private static TimeSpan Parse(string s) =>
        TimeSpan.TryParse(s, out var t) ? t : TimeSpan.Zero;
}

/// <summary>
/// 顶栏看板：时钟 + 天气 + 课表，三块一横排。
/// 天气读 STP 主程序写好的 weather.json，不在插件里各拉一遍网络。
/// </summary>
public sealed class IslandPlugin : IStpPlugin, IStpSettingsPlugin
{
    private IStpHost? _host;
    private IslandConfig _cfg = new();
    private IslandBar? _bar;

    public void OnLoad(IStpHost host)
    {
        _host = host;
        Load();
        Reminders.Load();
        // 提醒朗读接到 STP 的 TTS 服务（系统语音 / Edge 神经语音），引擎与说话人用插件设置里的
        Reminders.Say = text =>
        {
            try
            {
                if (_host is not null)
                {
                    var sapi = Reminders.Cfg.VoiceEngine == "系统 TTS";
                    var voice = sapi ? "" : Reminders.Cfg.VoiceName;
                    _host.Speak(text, sapi ? "sapi" : "edge", voice, 0);
                    return;
                }
            }
            catch { }
            Reminders.NativeSay(text);
        };
        CiBridge.Attach(host);
        ReminderEngine.Attach(_cfg);
        StartWatch();
        Dispatcher.UIThread.Post(Show);
    }

    public void OnUnload()
    {
        StopWatch();
        Reminders.Say = null;
        CiBridge.Detach();
        ReminderEngine.Detach();
        Dispatcher.UIThread.Post(() => _bar?.Close());
        _bar = null;
    }

    // ---- 配置文件热加载：STP 设置页（时钟 / 组件）直接改 island.json，看板当场跟着变 ----

    private FileSystemWatcher? _watcher;
    private int _watchGen;

    private void StartWatch()
    {
        try
        {
            var dir = Path.GetDirectoryName(ConfigPath);
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            if (!File.Exists(ConfigPath)) Save(); // 先落一份默认配置，外部工具才有东西可改

            _watcher = new FileSystemWatcher(dir, "island.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime
            };
            _watcher.Changed += (_, _) => OnConfigFileChanged();
            _watcher.Created += (_, _) => OnConfigFileChanged();
            _watcher.EnableRaisingEvents = true;
        }
        catch { /* 监听失败只影响热加载，不影响看板本身 */ }
    }

    private void StopWatch()
    {
        try
        {
            if (_watcher is not null)
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Dispose();
            }
        }
        catch { }
        _watcher = null;
    }

    private void OnConfigFileChanged()
    {
        var gen = Interlocked.Increment(ref _watchGen);
        // 等一会儿再读：写入方可能还没把句柄放开，连着响好几次只认最后一次
        _ = Task.Delay(160).ContinueWith(___ =>
        {
            if (gen != Volatile.Read(ref _watchGen)) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (gen != _watchGen) return;
                Load();
                _bar?.Apply(_cfg);
            });
        });
    }

    private string ConfigPath => Path.Combine(_host!.DataDirectory, "island.json");

    private void Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
                _cfg = JsonSerializer.Deserialize<IslandConfig>(File.ReadAllText(ConfigPath))?.Normalize() ?? new IslandConfig();
            else
                _cfg = new IslandConfig().Normalize();
        }
        catch
        {
            _cfg = new IslandConfig().Normalize();
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(_host!.DataDirectory);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(_cfg.Normalize(),
                new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        }
        catch { /* 配置写不进去也别把看板搞崩 */ }
    }

    private void Show()
    {
        if (_bar is not null && _bar.IsVisible)
        {
            _bar.Apply(_cfg);
            // 兜底：渲染入口被旧 bar 的 Closed 清掉过就补回来
            Reminders.InlineShow ??= (title, message, glyph, seconds) => _bar?.Flash(title, message, glyph, seconds);
            return;
        }
        var old = _bar;
        _bar = new IslandBar(_cfg);
        var bar = _bar;
        bar.Closed += (_, _) =>
        {
            // 重建时旧 bar 的 Closed 会晚一步才来，别把新 bar 的渲染入口一起清掉
            if (!ReferenceEquals(_bar, bar)) return;
            _bar = null;
            Reminders.InlineShow = null;
        };
        // 提醒不再单开窗口，直接画进顶栏这一条
        Reminders.InlineShow = (title, message, glyph, seconds) => _bar?.Flash(title, message, glyph, seconds);
        bar.Show();
        old?.Close();
    }

    private void Rebuild()
    {
        _bar?.Close();
        _bar = null;
        Show();
    }

    public IEnumerable<StpSettingsPage> GetSettingsPages()
    {
        yield return new StpSettingsPage("island", "SmartTeachIsland", "\uE823", BuildPage);
        yield return new StpSettingsPage("reminder", "提醒设置", "\uE7ED", Reminders.BuildPage);
        yield return new StpSettingsPage("sti.profile", "编辑档案", "\uE8A5", BuildProfilePage);
        yield return new StpSettingsPage("sti.swap", "换课", "\uE8AB", BuildSwapPage);
        yield return new StpSettingsPage("sti.temp", "临时课表", "\uE787", BuildTempPage);
        yield return new StpSettingsPage("sti.ui", "编辑 STI 界面", "\uEA86", BuildUiPage);
    }

    // ---------------- 设置页 ----------------

    private Control BuildPage()
    {
        var panel = new StackPanel { Spacing = 10 };

        panel.Children.Add(new TextBlock { Text = "顶栏看板", FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Brushes.Gray });
        panel.Children.Add(new TextBlock
        {
            Text = "时钟、天气、课表三块组件，勾哪个显示哪个；课表支持每天单独排。",
            FontSize = 12,
            Foreground = Brushes.Gray
        });

        var toggles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        toggles.Children.Add(Check("时钟", _cfg.ShowClock, v => { _cfg.ShowClock = v; Save(); Rebuild(); }));
        toggles.Children.Add(Check("天气", _cfg.ShowWeather, v => { _cfg.ShowWeather = v; Save(); Rebuild(); }));
        toggles.Children.Add(Check("课表", _cfg.ShowTimetable, v => { _cfg.ShowTimetable = v; Save(); Rebuild(); }));
        panel.Children.Add(toggles);

        var slider = new Slider { Minimum = 0.8, Maximum = 1.8, Value = _cfg.FontScale, Width = 240, TickFrequency = 0.05 };
        slider.ValueChanged += (_, e) =>
        {
            _cfg.FontScale = Math.Round(e.NewValue, 2);
            Save();
            _bar?.Apply(_cfg);
        };
        panel.Children.Add(new TextBlock { Text = "字号", FontSize = 12, Foreground = Brushes.Gray });
        panel.Children.Add(slider);

        // ---- 课表 ----
        panel.Children.Add(new TextBlock
        {
            Text = "课表：先定节次时间，再按周一…周日填科目。填了科目的格子才会上看板。",
            FontSize = 12,
            Foreground = Brushes.Gray
        });

        var day = new ComboBox { Width = 120, ItemsSource = new[] { "周一", "周二", "周三", "周四", "周五", "周六", "周日" }, SelectedIndex = 0 };
        panel.Children.Add(day);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*") };
        for (var i = 0; i < _cfg.Periods.Count; i++)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        var subjectBoxes = new List<TextBox>();
        var currentDay = 0;

        for (var i = 0; i < _cfg.Periods.Count; i++)
        {
            var index = i;
            var p = _cfg.Periods[i];
            grid.Children.Add(Cell(new TextBlock
            {
                Text = p.Name,
                FontSize = 12,
                Foreground = Brushes.Gray,
                VerticalAlignment = VerticalAlignment.Center
            }, 0, i));

            var start = new TextBox { Text = p.Start, Width = 66, FontSize = 12 };
            start.TextChanged += (_, _) => { p.Start = start.Text ?? "08:00"; Save(); _bar?.Apply(_cfg); };
            grid.Children.Add(Cell(start, 1, i));

            var end = new TextBox { Text = p.End, Width = 66, FontSize = 12 };
            end.TextChanged += (_, _) => { p.End = end.Text ?? "08:45"; Save(); _bar?.Apply(_cfg); };
            grid.Children.Add(Cell(end, 2, i));

            var subject = new TextBox { Text = _cfg.Subjects[0][index], Width = 180, FontSize = 12 };
            subject.TextChanged += (_, _) =>
            {
                _cfg.Subjects[currentDay][index] = subject.Text ?? "";
                Save();
                _bar?.Apply(_cfg);
            };
            subjectBoxes.Add(subject);
            grid.Children.Add(Cell(subject, 3, i));
        }

        day.SelectionChanged += (_, _) =>
        {
            currentDay = Math.Clamp(day.SelectedIndex, 0, 6);
            for (var i = 0; i < subjectBoxes.Count; i++)
                subjectBoxes[i].Text = _cfg.Subjects[currentDay][i];
        };

        panel.Children.Add(grid);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Button("恢复默认节次", () =>
        {
            _cfg.Periods = Period.Default();
            _cfg.Subjects = IslandConfig.DefaultSubjects();
            Save();
            Rebuild();
        }));
        var importBtn = Button("导入 CSES 课表", () => { });
        importBtn.Click += async (_, _) => await ImportCses(importBtn);
        buttons.Children.Add(importBtn);
        buttons.Children.Add(Button("立即刷新看板", Rebuild));
        panel.Children.Add(buttons);

        return new Border { Padding = new Thickness(4), Child = new ScrollViewer { Content = panel } };
    }

    /// <summary>
    /// 编辑 STI 界面：顶栏预览 + 组件清单（顺序/开关）+ 组件库 + 整体字号。
    /// 这一页就是 STI 的专属菜单，STP 设置里的「组件」页只放一个跳进来的链接。
    /// </summary>
    private Control BuildUiPage()
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = "编辑 STI 界面", FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Brushes.Gray });
        panel.Children.Add(new TextBlock
        {
            Text = "组件清单、顺序、字号都在这里改，顶栏立即生效。",
            FontSize = 12,
            Foreground = Brushes.Gray
        });

        panel.Children.Add(Caption("顶栏预览"));
        panel.Children.Add(PreviewStrip());

        panel.Children.Add(Caption("组件清单"));
        foreach (var id in (_cfg.Order ?? IslandConfig.DefaultOrder()).ToArray())
            panel.Children.Add(OrderRow(id));

        panel.Children.Add(Caption("组件库"));
        var lib = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var id in IslandConfig.DefaultOrder()) lib.Children.Add(LibCard(id));
        panel.Children.Add(lib);

        panel.Children.Add(Caption("整体字号"));
        var slider = new Slider { Minimum = 0.8, Maximum = 1.8, Value = _cfg.FontScale, Width = 260, TickFrequency = 0.05 };
        slider.ValueChanged += (_, e) =>
        {
            _cfg.FontScale = Math.Round(e.NewValue, 2);
            Save();
            _bar?.Apply(_cfg);
        };
        panel.Children.Add(slider);

        return new Border { Padding = new Thickness(4), Child = new ScrollViewer { Content = panel } };
    }

    private static TextBlock Caption(string text) =>
        new() { Text = text, FontSize = 12, Foreground = Brushes.Gray, Margin = new Thickness(0, 6, 0, 0) };

    private static (string Name, string Glyph, string Desc) Meta(string id) => id switch
    {
        "clock" => ("时钟", "\uE916", "现在的时间与日期"),
        "weather" => ("天气", "\uE706", "温度与天气文案"),
        _ => ("课表", "\uE8A7", "当前与下一节课")
    };

    /// <summary>跟真看板同一套排版的示例条：深色玻璃底 + 竖线 + 各组件示例值。</summary>
    private Control PreviewStrip()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 * _cfg.FontScale, VerticalAlignment = VerticalAlignment.Center };
        var shown = (_cfg.Order ?? IslandConfig.DefaultOrder())
            .Where(id => id switch
            {
                "clock" => _cfg.ShowClock,
                "weather" => _cfg.ShowWeather,
                _ => _cfg.ShowTimetable
            }).ToArray();

        for (var i = 0; i < shown.Length; i++)
        {
            if (i > 0)
                row.Children.Add(new Border
                {
                    Width = 1,
                    Height = 22,
                    Background = new SolidColorBrush(Color.Parse("#33FFFFFF")),
                    VerticalAlignment = VerticalAlignment.Center
                });

            var block = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            switch (shown[i])
            {
                case "clock":
                    block.Children.Add(new TextBlock { Text = "08:45", FontSize = 24 * _cfg.FontScale, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White });
                    block.Children.Add(new TextBlock { Text = "12月31日 周四", FontSize = 10 * _cfg.FontScale, Foreground = Brushes.White, Opacity = 0.75 });
                    break;
                case "weather":
                    block.Children.Add(new TextBlock { Text = "26° 多云", FontSize = 14 * _cfg.FontScale, Foreground = new SolidColorBrush(Color.Parse("#FFE9B44C")) });
                    block.Children.Add(new TextBlock { Text = "18~27°", FontSize = 10 * _cfg.FontScale, Foreground = Brushes.White, Opacity = 0.72 });
                    break;
                default:
                    block.Children.Add(new TextBlock { Text = "第 3 节 · 数学", FontSize = 13 * _cfg.FontScale, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White });
                    block.Children.Add(new TextBlock { Text = "09:55 开始", FontSize = 10 * _cfg.FontScale, Foreground = Brushes.White, Opacity = 0.72 });
                    break;
            }
            row.Children.Add(block);
        }

        if (shown.Length == 0)
            row.Children.Add(new TextBlock { Text = "三块都关掉了，顶栏会是空的。", FontSize = 12, Foreground = Brushes.White, Opacity = 0.6 });

        return new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.Parse("#EE121216")),
            Padding = new Thickness(14, 9),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = row
        };
    }

    /// <summary>组件清单里的一行：图标 + 名称/说明 + 上移 / 下移 / 开关。</summary>
    private Control OrderRow(string id)
    {
        var (name, glyph, desc) = Meta(id);
        var order = (_cfg.Order ?? IslandConfig.DefaultOrder()).ToList();
        var i = order.IndexOf(id);
        var on = id switch
        {
            "clock" => _cfg.ShowClock,
            "weather" => _cfg.ShowWeather,
            _ => _cfg.ShowTimetable
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 10, 0),
            Background = new SolidColorBrush(Color.Parse("#222EC4A6")),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = glyph,
                FontSize = 14,
                FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets"),
                Foreground = new SolidColorBrush(Color.Parse("#FF2EC4A6")),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = name, FontSize = 13 });
        text.Children.Add(new TextBlock { Text = desc, FontSize = 11, Foreground = Brushes.Gray });
        grid.Children.Add(text);
        Grid.SetColumn(text, 1);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(ArrowBtn("\uE70E", "上移", i > 0, () => MoveOrder(id, -1)));
        right.Children.Add(ArrowBtn("\uE70D", "下移", i >= 0 && i < order.Count - 1, () => MoveOrder(id, +1)));
        var sw = new ToggleSwitch { IsChecked = on, OnContent = "", OffContent = "", VerticalAlignment = VerticalAlignment.Center };
        sw.IsCheckedChanged += (_, _) =>
        {
            var v = sw.IsChecked == true;
            if (id == "clock") _cfg.ShowClock = v;
            else if (id == "weather") _cfg.ShowWeather = v;
            else _cfg.ShowTimetable = v;
            Save();
            Rebuild();
        };
        right.Children.Add(sw);
        grid.Children.Add(right);
        Grid.SetColumn(right, 2);

        return new Border
        {
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.Parse("#22808080")),
            Padding = new Thickness(12, 8),
            Child = grid
        };
    }

    private Control ArrowBtn(string glyph, string tip, bool enabled, Action click)
    {
        var b = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.Parse(enabled ? "#222EC4A6" : "#14808080")),
            Opacity = enabled ? 1 : 0.4,
            Cursor = new Cursor(enabled ? StandardCursorType.Hand : StandardCursorType.Arrow),
            Child = new TextBlock
            {
                Text = glyph,
                FontSize = 11,
                FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets"),
                Foreground = new SolidColorBrush(Color.Parse(enabled ? "#FF2EC4A6" : "#FF808080")),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        ToolTip.SetTip(b, tip);
        if (enabled) b.PointerPressed += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    private void MoveOrder(string id, int delta)
    {
        var order = (_cfg.Order ?? IslandConfig.DefaultOrder()).ToList();
        var i = order.IndexOf(id);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= order.Count) return;
        (order[i], order[j]) = (order[j], order[i]);
        _cfg.Order = order;
        Save();
        Rebuild();
    }

    /// <summary>组件库里的一张卡片：已添加就是「移除」，没加就「添加」。</summary>
    private Control LibCard(string id)
    {
        var (name, glyph, desc) = Meta(id);
        var added = (_cfg.Order ?? IslandConfig.DefaultOrder()).Contains(id);

        var inner = new StackPanel { Spacing = 4 };
        inner.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeight.SemiBold });
        inner.Children.Add(new TextBlock { Text = desc, FontSize = 11, Foreground = Brushes.Gray });

        var act = new Button { Content = added ? "移出清单" : "加进清单", FontSize = 11, Padding = new Thickness(10, 3) };
        act.Click += (_, _) =>
        {
            var order = (_cfg.Order ?? IslandConfig.DefaultOrder()).ToList();
            if (order.Contains(id)) order.Remove(id); else order.Add(id);
            _cfg.Order = order;
            Save();
            Rebuild();
            act.Content = order.Contains(id) ? "移出清单" : "加进清单";
        };
        inner.Children.Add(act);

        return new Border
        {
            Width = 200,
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.Parse("#22808080")),
            Padding = new Thickness(12, 10),
            Child = inner
        };
    }

    /// 字段按宽容策略认：科目名从 Subjects（对象带 Name 或纯字符串）、节次从 ClassPlans/每天/Classes
    /// 里取 Subject / SubjectId / SubjectName + StartTime / EndTime，按起始时间自动排出节次顺序。
    /// </summary>
    private async Task ImportCses(Control anchor)
    {
        var top = TopLevel.GetTopLevel(anchor);
        if (top is null) return;

        IReadOnlyList<IStorageFile> picked;
        try
        {
            picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 CSES 课表",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("CSES 课表") { Patterns = new[] { "*.cses", "*.json" } },
                    FilePickerFileTypes.All
                }
            });
        }
        catch { return; }
        if (picked.Count == 0) return;

        System.Text.Json.Nodes.JsonNode? root;
        try
        {
            await using var s = await picked[0].OpenReadAsync();
            root = await System.Text.Json.Nodes.JsonNode.ParseAsync(s);
        }
        catch { return; }
        if (root is not System.Text.Json.Nodes.JsonObject obj) return;

        // 科目名表（用来把 SubjectId 换成名字）
        var names = new List<string>();
        if (obj["Subjects"] is System.Text.Json.Nodes.JsonArray subs)
            foreach (var n in subs)
            {
                if (n is System.Text.Json.Nodes.JsonObject so) names.Add(Str(so["Name"]));
                else names.Add(Str(n));
            }

        var plans = obj["ClassPlans"] as System.Text.Json.Nodes.JsonObject
                    ?? obj["Timetable"] as System.Text.Json.Nodes.JsonObject;
        if (plans is null) return;

        var dayKeys = new[] { "monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday" };
        var dayTimes = new List<List<(string Start, string End, string Subject)>>();
        for (var d = 0; d < 7; d++) dayTimes.Add(new List<(string, string, string)>());

        for (var d = 0; d < 7; d++)
        {
            System.Text.Json.Nodes.JsonNode? dayNode = null;
            foreach (var kv in plans)
                if (kv.Key.Equals(dayKeys[d], StringComparison.OrdinalIgnoreCase) || kv.Key == d.ToString())
                    dayNode = kv.Value;
            if (dayNode is not System.Text.Json.Nodes.JsonObject dobj) continue;
            if (dobj["Classes"] is not System.Text.Json.Nodes.JsonArray classes) continue;

            foreach (var c in classes)
            {
                if (c is not System.Text.Json.Nodes.JsonObject co) continue;
                var name = Str(co["Subject"]);
                if (string.IsNullOrWhiteSpace(name) && co["SubjectId"] is { } sid &&
                    sid is System.Text.Json.Nodes.JsonValue sv && sv.TryGetValue<int>(out var si) &&
                    si >= 0 && si < names.Count)
                    name = names[si];
                if (string.IsNullOrWhiteSpace(name)) name = Str(co["SubjectName"]);
                if (string.IsNullOrWhiteSpace(name)) name = Str(co["Course"]);

                var start = Clock(Str(co["StartTime"]));
                var end = Clock(Str(co["EndTime"]));
                if (start.Length == 0) continue;
                dayTimes[d].Add((start, end, name));
            }
        }

        var starts = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var list in dayTimes)
            foreach (var t in list)
                starts.Add(t.Start);
        if (starts.Count == 0) return;

        var periods = starts.Select((s, i) => new Period($"第 {i + 1} 节", s, s)).ToList();
        var ends = new Dictionary<string, string>();
        foreach (var list in dayTimes)
            foreach (var t in list)
                if (t.End.Length > 0 && !ends.ContainsKey(t.Start)) ends[t.Start] = t.End;
        for (var i = 0; i < periods.Count; i++)
        {
            if (ends.TryGetValue(periods[i].Start, out var e)) periods[i].End = e;
            else periods[i].End = i + 1 < periods.Count ? periods[i + 1].Start : periods[i].Start;
        }

        var grid = new List<List<string>>();
        for (var d = 0; d < 7; d++)
        {
            var row = Enumerable.Repeat("", periods.Count).ToList();
            foreach (var t in dayTimes[d])
            {
                var idx = periods.FindIndex(p => p.Start == t.Start);
                if (idx >= 0 && string.IsNullOrWhiteSpace(row[idx])) row[idx] = t.Subject;
            }
            grid.Add(row);
        }

        _cfg.Periods = periods;
        _cfg.Subjects = grid;
        _cfg.ShowTimetable = true;
        Save();
        Rebuild();
    }

    private static string Str(System.Text.Json.Nodes.JsonNode? n) =>
        n is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s?.Trim() ?? "" : "";

    /// <summary>把 08:00:00 / 8:00 / 08:00 一律折算成 HH:mm。</summary>
    private static string Clock(string raw)
    {
        var t = raw.Trim();
        if (t.Length == 0) return "";
        if (TimeSpan.TryParse(t, out var ts)) return $"{ts.Hours:D2}:{ts.Minutes:D2}";
        var parts = t.Split(':');
        if (parts.Length >= 2 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1].Trim(), out var m))
            return $"{h:D2}:{m:D2}";
        return "";
    }

    // ---------------- 档案 / 换课 / 临时课表 ----------------

    /// <summary>编辑档案：课表档案名、导入 CSES、恢复默认，都在这儿。</summary>
    private Control BuildProfilePage()
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = "课表档案", FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Brushes.Gray });
        panel.Children.Add(new TextBlock { Text = "整个学期就一份档案：档案名 + 每天科目 + 节次时间。", FontSize = 12, Foreground = Brushes.Gray });

        var name = new TextBox { Text = _cfg.ProfileName, Width = 260, Watermark = "例：八年级 3 班 2027 春" };
        name.TextChanged += (_, _) => { _cfg.ProfileName = name.Text ?? ""; Save(); };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        grid.Children.Add(new TextBlock { Text = "档案名", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        name.Margin = new Thickness(0, 4, 0, 4);
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        panel.Children.Add(grid);

        var info = new TextBlock
        {
            Text = $"当前档案：{(_cfg.ProfileName.Length == 0 ? "未命名" : _cfg.ProfileName)} · {_cfg.Periods.Count} 节 · {(_cfg.Subjects.Sum(s => s.Count(x => !string.IsNullOrWhiteSpace(x))))} 个科目格",
            FontSize = 12,
            Foreground = Brushes.Gray
        };
        panel.Children.Add(info);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var importBtn = Button("导入 CSES 档案", () => { });
        importBtn.Click += async (_, _) => { await ImportCses(importBtn); Rebuild(); };
        buttons.Children.Add(importBtn);
        buttons.Children.Add(Button("恢复默认档案", () =>
        {
            _cfg.ProfileName = "";
            _cfg.Periods = Period.Default();
            _cfg.Subjects = IslandConfig.DefaultSubjects();
            _cfg.TempDate = "";
            _cfg.TempSubjects = new();
            Save();
            Rebuild();
        }));
        buttons.Children.Add(Button("立即刷新看板", Rebuild));
        panel.Children.Add(buttons);

        return new Border { Padding = new Thickness(4), Child = new ScrollViewer { Content = panel } };
    }

    /// <summary>换课：把某一天的课整体换到另一天（或整周互换），立刻上顶栏。</summary>
    private Control BuildSwapPage()
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = "换课", FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Brushes.Gray });
        panel.Children.Add(new TextBlock { Text = "两天的课互调，改完立刻生效，可在下面撤销。", FontSize = 12, Foreground = Brushes.Gray });

        var days = new[] { "周一", "周二", "周三", "周四", "周五", "周六", "周日" };
        var a = new ComboBox { ItemsSource = days, SelectedIndex = 0, Width = 110 };
        var b = new ComboBox { ItemsSource = days, SelectedIndex = 1, Width = 110 };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(a);
        row.Children.Add(new TextBlock { Text = "⇄", FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(b);
        panel.Children.Add(row);

        var status = new TextBlock { Text = "尚未换课", FontSize = 12, Foreground = Brushes.Gray };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Button("互换这两天", () =>
        {
            var i = Math.Max(0, a.SelectedIndex);
            var j = Math.Max(0, b.SelectedIndex);
            if (i == j) { status.Text = "选了两天同一天，换不了"; return; }
            (_cfg.Subjects[i], _cfg.Subjects[j]) = (_cfg.Subjects[j], _cfg.Subjects[i]);
            _cfg.SwapLog.Add(i); _cfg.SwapLog.Add(j);
            Save();
            Rebuild();
            status.Text = $"已把{days[i]}和{days[j]}的课表互换";
        }));
        buttons.Children.Add(Button("换今天 ↔ 明天", () =>
        {
            var i = ((int)DateTime.Now.DayOfWeek + 6) % 7;
            var j = (i + 1) % 7;
            (_cfg.Subjects[i], _cfg.Subjects[j]) = (_cfg.Subjects[j], _cfg.Subjects[i]);
            _cfg.SwapLog.Add(i); _cfg.SwapLog.Add(j);
            Save();
            Rebuild();
            status.Text = $"已把{days[i]}和{days[j]}的课表互换";
        }));
        buttons.Children.Add(Button("撤销上一次换课", () =>
        {
            if (_cfg.SwapLog.Count < 2) { status.Text = "没有可撤销的换课"; return; }
            var j = _cfg.SwapLog[^1];
            var i = _cfg.SwapLog[^2];
            _cfg.SwapLog.RemoveRange(_cfg.SwapLog.Count - 2, 2);
            (_cfg.Subjects[i], _cfg.Subjects[j]) = (_cfg.Subjects[j], _cfg.Subjects[i]);
            Save();
            Rebuild();
            status.Text = $"已撤销{days[i]}和{days[j]}的互换";
        }));
        panel.Children.Add(buttons);
        panel.Children.Add(status);

        // 今天的课直接列出来，换完能当场对照
        var today = DateTime.Now;
        var preview = new TextBlock
        {
            Text = "今天：" + string.Join(" / ", _cfg.SubjectsOn(today).Select((s, i) => $"{(i < _cfg.Periods.Count ? _cfg.Periods[i].Name : $"第 {i + 1} 节")} {((string.IsNullOrWhiteSpace(s)) ? "—" : s)}")),
            FontSize = 12,
            Foreground = Brushes.Gray,
            TextWrapping = TextWrapping.Wrap
        };
        panel.Children.Add(preview);

        return new Border { Padding = new Thickness(4), Child = new ScrollViewer { Content = panel } };
    }

    /// <summary>临时课表：只覆盖某一天，其他天不动。</summary>
    private Control BuildTempPage()
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = "临时课表", FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Brushes.Gray });
        panel.Children.Add(new TextBlock { Text = "只改指定这一天的课，留空的格子沿用原课表。", FontSize = 12, Foreground = Brushes.Gray });

        var date = new TextBox { Text = _cfg.TempDate.Length == 0 ? DateTime.Now.ToString("yyyy-MM-dd") : _cfg.TempDate, Width = 140 };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(new TextBlock { Text = "生效日期", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(date);
        row.Children.Add(Button("设为今天", () => date.Text = DateTime.Now.ToString("yyyy-MM-dd")));
        panel.Children.Add(row);

        var baseDay = DateTime.TryParse(date.Text, out var d0) ? d0 : DateTime.Now;
        var current = _cfg.SubjectsOn(baseDay);
        var boxes = new List<TextBox>();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        for (var i = 0; i < _cfg.Periods.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock
            {
                Text = $"{_cfg.Periods[i].Name} {_cfg.Periods[i].Start}",
                FontSize = 12,
                Foreground = Brushes.Gray,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 2, 10, 2)
            };
            Cell(label, 0, i);
            grid.Children.Add(label);

            var box = new TextBox
            {
                Text = i < current.Count ? current[i] : "",
                Watermark = "沿用原课表",
                Width = 200,
                FontSize = 12
            };
            boxes.Add(box);
            Cell(box, 1, i);
            grid.Children.Add(box);
        }
        panel.Children.Add(grid);

        var status = new TextBlock { Text = _cfg.TempDate.Length == 0 ? "当前没有临时课表" : $"临时课表生效于 {_cfg.TempDate}", FontSize = 12, Foreground = Brushes.Gray };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Button("应用临时课表", () =>
        {
            var text = (date.Text ?? "").Trim();
            if (!DateTime.TryParse(text, out var d)) { status.Text = "日期格式认不出，用 2027-01-01 这种写法"; return; }
            _cfg.TempDate = d.ToString("yyyy-MM-dd");
            _cfg.TempSubjects = boxes.Select(b => (b.Text ?? "").Trim()).ToList();
            Save();
            Rebuild();
            status.Text = $"临时课表已生效：{_cfg.TempDate}";
        }));
        buttons.Children.Add(Button("清除临时课表", () =>
        {
            _cfg.TempDate = "";
            _cfg.TempSubjects = new();
            Save();
            Rebuild();
            status.Text = "已清除临时课表";
        }));
        panel.Children.Add(buttons);
        panel.Children.Add(status);

        return new Border { Padding = new Thickness(4), Child = new ScrollViewer { Content = panel } };
    }

    private static Control Cell(Control c, int col, int row)
    {
        Grid.SetColumn(c, col);
        Grid.SetRow(c, row);
        c.Margin = new Thickness(0, 2, 8, 2);
        return c;
    }

    private static CheckBox Check(string text, bool value, Action<bool> onChange)
    {
        var cb = new CheckBox { Content = text, IsChecked = value };
        cb.IsCheckedChanged += (_, _) => onChange(cb.IsChecked == true);
        return cb;
    }

    private static Button Button(string text, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 5), FontSize = 12 };
        b.Click += (_, _) => click();
        return b;
    }
}

internal sealed class WeatherSnapshot
{
    public string city { get; set; } = "";
    public double temp { get; set; }
    public string text { get; set; } = "";
    public string glyph { get; set; } = "";
    public double tmax { get; set; }
    public double tmin { get; set; }
    public DateTime updated { get; set; }
}

/// <summary>看板本体：一条横排的小条，底色半透明，永远置顶，不出现在任务栏。</summary>
internal sealed class IslandBar : Window
{
    private readonly TextBlock _clock = new();
    private readonly TextBlock _date = new();
    private readonly TextBlock _weatherGlyph = new();
    private readonly TextBlock _weatherText = new();
    private readonly TextBlock _lesson = new();
    private readonly TextBlock _lessonSub = new();
    private readonly Border _lessonDot = new();
    private readonly StackPanel _clockBlock = new();
    private readonly StackPanel _weatherBlock = new();
    private readonly StackPanel _lessonBlock = new();
    private readonly StackPanel _row = new();
    private readonly Border _shell = new();
    private readonly DispatcherTimer _timer;
    private IslandConfig _cfg;

    public IslandBar(IslandConfig cfg)
    {
        _cfg = cfg;
        SystemDecorations = SystemDecorations.None;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;

        Content = Build();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();
        Opened += (_, _) =>
        {
            Apply(_cfg);
            Tick();
            Dispatcher.UIThread.Post(Place, DispatcherPriority.Loaded);
            _timer.Start();
            _hover.Tick += (_, _) => HoverTick();
            _hover.Start();
        };
        Closed += (_, _) => { _timer.Stop(); _hover.Stop(); };
    }

    private Control Build()
    {
        var s = _cfg.FontScale;

        // 版式：时间（大号）→ 周五 01/01 → 天气 → 蓝色课程圆牌 → 课程文字，一条横排、不插分隔线
        _clock.FontSize = 27 * s;
        _clock.FontWeight = FontWeight.SemiBold;
        _clock.FontFamily = new FontFamily("Microsoft YaHei UI,Segoe UI");
        _clock.Foreground = Brushes.White;
        _clock.VerticalAlignment = VerticalAlignment.Center;

        _date.FontSize = 14.5 * s;
        _date.FontFamily = new FontFamily("Microsoft YaHei UI,Segoe UI");
        _date.Foreground = new SolidColorBrush(Color.Parse("#F2FFFFFF"));
        _date.VerticalAlignment = VerticalAlignment.Center;

        _clockBlock.Orientation = Orientation.Horizontal;
        _clockBlock.Spacing = 12 * s;
        _clockBlock.VerticalAlignment = VerticalAlignment.Center;
        _clockBlock.Children.Add(_clock);
        _clockBlock.Children.Add(_date);

        _weatherGlyph.FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets");
        _weatherGlyph.FontSize = 20 * s;
        _weatherGlyph.Foreground = Brushes.White;
        _weatherGlyph.VerticalAlignment = VerticalAlignment.Center;

        _weatherText.FontSize = 14.5 * s;
        _weatherText.FontFamily = new FontFamily("Microsoft YaHei UI,Segoe UI");
        _weatherText.Foreground = Brushes.White;
        _weatherText.VerticalAlignment = VerticalAlignment.Center;

        _weatherBlock.Orientation = Orientation.Horizontal;
        _weatherBlock.Spacing = 6 * s;
        _weatherBlock.VerticalAlignment = VerticalAlignment.Center;
        _weatherBlock.Children.Add(_weatherGlyph);
        _weatherBlock.Children.Add(_weatherText);

        _lesson.FontSize = 14.5 * s;
        _lesson.FontFamily = new FontFamily("Microsoft YaHei UI,Segoe UI");
        _lesson.Foreground = Brushes.White;
        _lesson.VerticalAlignment = VerticalAlignment.Center;

        // 单行版式不再显示副标题
        _lessonSub.IsVisible = false;

        _lessonDot.Width = 30 * s;
        _lessonDot.Height = 30 * s;
        _lessonDot.CornerRadius = new CornerRadius(15 * s);
        _lessonDot.Background = new SolidColorBrush(Color.Parse("#FF29A8E0"));
        _lessonDot.VerticalAlignment = VerticalAlignment.Center;
        _lessonDot.Child = new TextBlock
        {
            Text = "课",
            FontFamily = new FontFamily("Microsoft YaHei UI,Segoe UI"),
            FontSize = 13 * s,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        _lessonBlock.Orientation = Orientation.Horizontal;
        _lessonBlock.Spacing = 10 * s;
        _lessonBlock.VerticalAlignment = VerticalAlignment.Center;
        _lessonBlock.Children.Add(_lessonDot);
        _lessonBlock.Children.Add(_lesson);
        _lessonBlock.Children.Add(_lessonSub);

        _row.Orientation = Orientation.Horizontal;
        _row.Spacing = 16 * s;
        _row.VerticalAlignment = VerticalAlignment.Center;

        _shell.CornerRadius = new CornerRadius(10);
        _shell.Background = new SolidColorBrush(Color.Parse("#CC1B1E22"));
        _shell.Padding = new Thickness(22 * s, 9 * s);
        _shell.Child = _row;

        // CI 同款：指针移入整条淡出，而且是真穿透——鼠标能直接点到顶栏下面的内容
        _shell.Transitions = new Avalonia.Animation.Transitions
        {
            new Avalonia.Animation.DoubleTransition
            {
                Property = Visual.OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(160)
            }
        };
        _shell.PointerEntered += (_, _) => SetGhost(true);
        _shell.PointerExited += (_, _) => SetGhost(false);
        PointerEntered += (_, _) => SetGhost(true);
        PointerExited += (_, _) => SetGhost(false);
        LayoutRow();
        return _shell;
    }

    private static Border Divider() => new()
    {
        Width = 1,
        Height = 22,
        Background = new SolidColorBrush(Color.Parse("#33FFFFFF")),
        VerticalAlignment = VerticalAlignment.Center
    };

    // ---------- CI 同款「指针移入淡化 + 点击穿透」 ----------

    private readonly DispatcherTimer _hover = new() { Interval = TimeSpan.FromMilliseconds(110) };
    private bool _ghosted;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out WinPoint p);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr h, int index);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct WinPoint { public int X; public int Y; }

    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x20;
    private const long WsExLayered = 0x80000;

    /// <summary>轮询鼠标：在顶栏矩形内就淡化 + 穿透，移出就恢复。</summary>
    private void HoverTick()
    {
        if (!IsVisible) return;
        if (!GetCursorPos(out var p)) return;
        var s = RenderScaling <= 0 ? 1 : RenderScaling;
        var left = Position.X;
        var top = Position.Y;
        var right = left + Bounds.Width * s;
        var bottom = top + Bounds.Height * s;
        var inside = p.X >= left && p.X <= right && p.Y >= top && p.Y <= bottom;
        SetGhost(inside);
    }

    private void SetGhost(bool on)
    {
        if (on && _flashing) return;   // 提醒正在显示时保持全亮，不淡化
        if (_ghosted == on) return;
        _ghosted = on;
        if (on)
        {
            _shell.Opacity = 0.25;
            SetClickThrough(true);
        }
        else
        {
            SetClickThrough(false);
            _shell.Opacity = 1;
        }
    }

    private void SetClickThrough(bool on)
    {
        try
        {
            var h = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (h == IntPtr.Zero) return;
            var style = GetWindowLongPtr(h, GwlExStyle).ToInt64();
            var want = on ? (style | WsExTransparent | WsExLayered) : (style & ~WsExTransparent);
            SetWindowLongPtr(h, GwlExStyle, new IntPtr(want));
        }
        catch { }
    }

    /// <summary>配置变了就重新排一遍（开关/顺序/字号/课表内容都走这里）。</summary>
    public void Apply(IslandConfig cfg)
    {
        _cfg = cfg;
        _clockBlock.IsVisible = cfg.ShowClock;
        _weatherBlock.IsVisible = cfg.ShowWeather;
        _lessonBlock.IsVisible = cfg.ShowTimetable;
        _date.IsVisible = cfg.ShowDate;

        var s = cfg.FontScale;
        _clock.FontSize = 27 * s;
        _date.FontSize = 14.5 * s;
        _weatherGlyph.FontSize = 20 * s;
        _weatherText.FontSize = 14.5 * s;
        _lesson.FontSize = 14.5 * s;
        _lessonSub.FontSize = 11 * s;
        _row.Spacing = 16 * s;
        _shell.Padding = new Thickness(22 * s, 9 * s);
        _lessonDot.Width = 30 * s;
        _lessonDot.Height = 30 * s;
        _lessonDot.CornerRadius = new CornerRadius(15 * s);
        _lessonBlock.Spacing = 10 * s;
        _weatherBlock.Spacing = 6 * s;
        _clockBlock.Spacing = 12 * s;

        LayoutRow();
        Tick();
        Dispatcher.UIThread.Post(Place, DispatcherPriority.Loaded);
    }

    /// <summary>按 cfg.Order 重排三块组件（单行版式，不插分隔线）。</summary>
    private void LayoutRow()
    {
        var blocks = new Dictionary<string, Control>
        {
            ["clock"] = _clockBlock,
            ["weather"] = _weatherBlock,
            ["timetable"] = _lessonBlock
        };

        _row.Children.Clear();
        foreach (var id in _cfg.Order ?? IslandConfig.DefaultOrder())
        {
            if (!blocks.TryGetValue(id, out var block) || !block.IsVisible) continue;
            _row.Children.Add(block);
        }
    }

    private void Tick()
    {
        ApplyStudyFocus();
        var now = DateTime.Now;
        var time = _cfg.Hour24
            ? now.ToString(_cfg.ShowSeconds ? "HH mm ss" : "HH mm")
            : now.ToString(_cfg.ShowSeconds ? "h mm ss tt" : "h mm tt");
        _clock.Text = time;
        _date.Text = $"{Weekday(now)} {now:MM/dd}";

        UpdateWeather();
        UpdateLesson(now);
    }

    /// <summary>自习课作业看板铺着的时候整条顶栏收起，看板收了再回来。</summary>
    private bool _hiddenByFocus;
    private void ApplyStudyFocus()
    {
        var on = Reminders.StudyFocus();
        if (on == _hiddenByFocus) return;
        _hiddenByFocus = on;
        try
        {
            if (on) Hide();
            else Show();
        }
        catch { }
    }

    private void UpdateWeather()
    {
        if (!_cfg.ShowWeather) return;
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SmartTeachPen", "data", "weather.json");
            if (!File.Exists(path)) { _weatherText.Text = "天气同步中"; _weatherGlyph.Text = "\uE708"; return; }
            var w = JsonSerializer.Deserialize<WeatherSnapshot>(File.ReadAllText(path));
            if (w is null) return;
            _weatherGlyph.Text = GlyphOf(w.text);
            _weatherText.Text = $"{w.temp:0} ℃";
        }
        catch { _weatherText.Text = "天气读取失败"; }
    }

    /// <summary>天气字形自己映射，别直接用天气源给的码位（不同字体会变成别的图案）。</summary>
    private static string GlyphOf(string? text)
    {
        var t = text ?? "";
        if (t.Contains("晴")) return "\uE706";
        if (t.Contains("雨") || t.Contains("雷") || t.Contains("雹")) return "\uE9C4";
        if (t.Contains("雪") || t.Contains("冰")) return "\uE9C6";
        if (t.Contains("雾") || t.Contains("霾") || t.Contains("沙") || t.Contains("尘")) return "\uE9CA";
        return "\uE753";
    }

    private void UpdateLesson(DateTime now)
    {
        if (!_cfg.ShowTimetable) return;
        var subjects = _cfg.SubjectsOn(now);
        var periods = _cfg.Periods;

        var hasAny = subjects.Any(s => !string.IsNullOrWhiteSpace(s));
        for (var i = 0; i < periods.Count; i++)
        {
            var p = periods[i];
            if (now.TimeOfDay >= p.StartTime && now.TimeOfDay <= p.EndTime)
            {
                var name = i < subjects.Count && !string.IsNullOrWhiteSpace(subjects[i]) ? subjects[i] : "自习";
                _lesson.Text = $"{p.Name} · {name}";
                _lessonSub.Text = "";
                return;
            }
        }

        for (var i = 0; i < periods.Count; i++)
        {
            if (now.TimeOfDay < periods[i].StartTime)
            {
                var name = i < subjects.Count && !string.IsNullOrWhiteSpace(subjects[i]) ? subjects[i] : "自习";
                _lesson.Text = $"下一节 {name} {periods[i].Start}";
                _lessonSub.Text = "";
                return;
            }
        }

        _lesson.Text = hasAny ? "今天的课已结束。" : "今天没有课程。";
        _lessonSub.Text = "";
    }

    private static string Weekday(DateTime d) => d.DayOfWeek switch
    {
        DayOfWeek.Monday => "周一",
        DayOfWeek.Tuesday => "周二",
        DayOfWeek.Wednesday => "周三",
        DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五",
        DayOfWeek.Saturday => "周六",
        _ => "周日"
    };

    /// <summary>顶栏在屏幕上占的矩形（物理像素），提醒横幅贴着它往下排。</summary>
    public static PixelRect LastRect { get; private set; }

    // ---------- 提醒直接渲染进顶栏 ----------

    private Control? _flashSaved;
    private DispatcherTimer? _flashTimer;
    private bool _flashing;

    /// <summary>把一条提醒画进顶栏本身：图标 + 标题 + 说明 + 走完就消失的进度线，不另开窗口。seconds 是停留几秒。</summary>
    public void Flash(string title, string message, string glyph, double seconds = 5)
    {
        var s = _cfg.FontScale <= 0 ? 1 : _cfg.FontScale;
        Restore();
        _flashSaved ??= _shell.Child;
        _flashing = true;

        var line = new Border
        {
            Height = 2.5 * s,
            Width = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Color.Parse("#FF2EC4A6"))
        };

        var icon = new Border
        {
            Width = 30 * s,
            Height = 30 * s,
            CornerRadius = new CornerRadius(15 * s),
            Background = new SolidColorBrush(Color.Parse("#24FFFFFF")),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets"),
                FontSize = 15 * s,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var texts = new StackPanel
        {
            Spacing = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = title,
                    FontSize = 14.5 * s,
                    LineHeight = 18 * s,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = Brushes.White,
                    FontFamily = new FontFamily("Microsoft YaHei UI,Segoe UI")
                },
                new TextBlock
                {
                    Text = message,
                    FontSize = 12 * s,
                    LineHeight = 16 * s,
                    Foreground = new SolidColorBrush(Color.Parse("#C9FFFFFF")),
                    FontFamily = new FontFamily("Microsoft YaHei UI,Segoe UI"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 430 * s
                }
            }
        };

        var head = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 11 * s,
            MinWidth = 420 * s,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, texts }
        };

        _shell.Padding = new Thickness(18 * s, 9 * s, 18 * s, 11 * s);
        _shell.Child = new StackPanel { Spacing = 5 * s, Children = { head, line } };
        Dispatcher.UIThread.Post(Place, DispatcherPriority.Loaded);

        // CI 同款渲染：整条淡入 + 图标轻微呼吸，进度线按设定秒数走满
        icon.RenderTransform = new ScaleTransform(1, 1);
        _shell.Opacity = 0.35;
        Dispatcher.UIThread.Post(() => _shell.Opacity = 1, DispatcherPriority.Loaded);

        var total = Math.Max(1000, seconds * 1000);
        const int step = 40;
        double elapsed = 0;
        _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(step) };
        _flashTimer.Tick += (_, _) =>
        {
            elapsed += step;
            var inner = Math.Max(1, _shell.Bounds.Width - _shell.Padding.Left - _shell.Padding.Right);
            line.Width = Math.Max(0, inner * (1 - elapsed / total));
            if (icon.RenderTransform is ScaleTransform st)
            {
                var k = 1 + 0.07 * Math.Sin(elapsed / 210.0);
                st.ScaleX = k;
                st.ScaleY = k;
            }
            if (elapsed < total) return;
            Restore();
            Dispatcher.UIThread.Post(Place, DispatcherPriority.Loaded);
        };
        _flashTimer.Start();
    }

    private void Restore()
    {
        _flashTimer?.Stop();
        _flashTimer = null;
        _flashing = false;
        _shell.Opacity = 1;
        if (_flashSaved is null) return;
        var s = _cfg.FontScale <= 0 ? 1 : _cfg.FontScale;
        _shell.Padding = new Thickness(22 * s, 9 * s);
        _shell.Child = _flashSaved;
        _flashSaved = null;
    }

    private void Place()
    {
        var screen = Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen is null) return;
        var wa = screen.WorkingArea;
        var scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
        var w = (int)(Bounds.Width * scale);
        var h = (int)(Bounds.Height * scale);
        var x = wa.X + (wa.Width - w) / 2;
        var y = wa.Y + (int)(12 * scale);
        Position = new PixelPoint(x, y);
        LastRect = new PixelRect(x, y, w, h);
    }
}








