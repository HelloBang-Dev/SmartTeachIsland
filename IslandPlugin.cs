using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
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

    public static List<string> DefaultOrder() => new() { "clock", "weather", "timetable" };

    public List<Period> Periods { get; set; } = Period.Default();
    /// <summary>7 天（周一..周日）每天一套科目名，长度跟 Periods 一致。</summary>
    public List<List<string>> Subjects { get; set; } = DefaultSubjects();
    public int FirstDayOfWeek { get; set; } = 1; // 1 = 周一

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
        ReminderEngine.Attach(_cfg);
        StartWatch();
        Dispatcher.UIThread.Post(Show);
    }

    public void OnUnload()
    {
        StopWatch();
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
            return;
        }
        _bar?.Close();
        _bar = new IslandBar(_cfg);
        _bar.Closed += (_, _) => _bar = null;
        _bar.Show();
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
    /// 导入 CSES（ClassIsland 课表交换标准）文件。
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
        WindowDecorations = Avalonia.Controls.WindowDecorations.None;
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
        };
        Closed += (_, _) => _timer.Stop();
    }

    private Control Build()
    {
        _clock.FontSize = 26 * _cfg.FontScale;
        _clock.FontWeight = FontWeight.SemiBold;
        _clock.FontFamily = new FontFamily("Microsoft YaHei UI,Segoe UI");
        _clock.Foreground = Brushes.White;

        _date.FontSize = 11 * _cfg.FontScale;
        _date.Opacity = 0.75;
        _date.Foreground = Brushes.White;
        _date.HorizontalAlignment = HorizontalAlignment.Center;

        _clockBlock.Children.Add(_clock);
        _clockBlock.Children.Add(_date);

        _weatherGlyph.FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets");
        _weatherGlyph.FontSize = 22 * _cfg.FontScale;
        _weatherGlyph.Foreground = new SolidColorBrush(Color.Parse("#FFE9B44C"));
        _weatherGlyph.VerticalAlignment = VerticalAlignment.Center;

        _weatherText.FontSize = 13 * _cfg.FontScale;
        _weatherText.Foreground = Brushes.White;

        _weatherBlock.Orientation = Orientation.Horizontal;
        _weatherBlock.Spacing = 6 * _cfg.FontScale;
        _weatherBlock.Children.Add(_weatherGlyph);
        _weatherBlock.Children.Add(_weatherText);

        _lesson.FontSize = 13 * _cfg.FontScale;
        _lesson.FontWeight = FontWeight.SemiBold;
        _lesson.Foreground = Brushes.White;

        _lessonSub.FontSize = 11 * _cfg.FontScale;
        _lessonSub.Opacity = 0.72;
        _lessonSub.Foreground = Brushes.White;

        _lessonBlock.Children.Add(_lesson);
        _lessonBlock.Children.Add(_lessonSub);

        _row.Orientation = Orientation.Horizontal;
        _row.Spacing = 14 * _cfg.FontScale;
        _row.VerticalAlignment = VerticalAlignment.Center;

        _shell.CornerRadius = new CornerRadius(14);
        _shell.Background = new SolidColorBrush(Color.Parse("#B0121216"));
        _shell.Padding = new Thickness(18 * _cfg.FontScale, 7 * _cfg.FontScale);
        _shell.Child = _row;

        // CI 同款：指针移入整条淡出，移开恢复
        _shell.Transitions = new Avalonia.Animation.Transitions
        {
            new Avalonia.Animation.DoubleTransition
            {
                Property = Visual.OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(160)
            }
        };
        _shell.PointerEntered += (_, _) => _shell.Opacity = 0.28;
        _shell.PointerExited += (_, _) => _shell.Opacity = 1;
        PointerEntered += (_, _) => _shell.Opacity = 0.28;
        PointerExited += (_, _) => _shell.Opacity = 1;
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

    /// <summary>配置变了就重新排一遍（开关/顺序/字号/课表内容都走这里）。</summary>
    public void Apply(IslandConfig cfg)
    {
        _cfg = cfg;
        _clockBlock.IsVisible = cfg.ShowClock;
        _weatherBlock.IsVisible = cfg.ShowWeather;
        _lessonBlock.IsVisible = cfg.ShowTimetable;
        _date.IsVisible = cfg.ShowDate;

        var s = cfg.FontScale;
        _clock.FontSize = 26 * s;
        _date.FontSize = 11 * s;
        _weatherGlyph.FontSize = 22 * s;
        _weatherText.FontSize = 13 * s;
        _lesson.FontSize = 13 * s;
        _lessonSub.FontSize = 11 * s;
        _row.Spacing = 14 * s;
        _shell.Padding = new Thickness(18 * s, 7 * s);

        LayoutRow();
        Tick();
        Dispatcher.UIThread.Post(Place, DispatcherPriority.Loaded);
    }

    /// <summary>按 cfg.Order 重排三块组件，顺带按顺序插分隔线。</summary>
    private void LayoutRow()
    {
        var blocks = new Dictionary<string, Control>
        {
            ["clock"] = _clockBlock,
            ["weather"] = _weatherBlock,
            ["timetable"] = _lessonBlock
        };

        _row.Children.Clear();
        var first = true;
        foreach (var id in _cfg.Order ?? IslandConfig.DefaultOrder())
        {
            if (!blocks.TryGetValue(id, out var block) || !block.IsVisible) continue;
            if (!first) _row.Children.Add(Divider());
            _row.Children.Add(block);
            first = false;
        }
    }

    private void Tick()
    {
        var now = DateTime.Now;
        var time = _cfg.Hour24
            ? now.ToString(_cfg.ShowSeconds ? "HH:mm:ss" : "HH:mm")
            : now.ToString(_cfg.ShowSeconds ? "h:mm:ss tt" : "h:mm tt");
        _clock.Text = time;
        _date.Text = now.ToString("M月d日 ") + Weekday(now);

        UpdateWeather();
        UpdateLesson(now);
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
            _weatherGlyph.Text = string.IsNullOrEmpty(w.glyph) ? "\uE708" : w.glyph;
            _weatherText.Text = $"{w.temp:0}° {w.text}  {w.tmin:0}~{w.tmax:0}°";
        }
        catch { _weatherText.Text = "天气读取失败"; }
    }

    private void UpdateLesson(DateTime now)
    {
        if (!_cfg.ShowTimetable) return;
        var dayIndex = ((int)now.DayOfWeek + 6) % 7; // 周一=0
        var subjects = dayIndex < _cfg.Subjects.Count ? _cfg.Subjects[dayIndex] : new List<string>();
        var periods = _cfg.Periods;

        for (var i = 0; i < periods.Count; i++)
        {
            var p = periods[i];
            if (now.TimeOfDay >= p.StartTime && now.TimeOfDay <= p.EndTime)
            {
                var name = i < subjects.Count && !string.IsNullOrWhiteSpace(subjects[i]) ? subjects[i] : "自习";
                _lesson.Text = $"{p.Name} · {name}";
                _lessonSub.Text = $"{p.Start}–{p.End}";
                return;
            }
        }

        for (var i = 0; i < periods.Count; i++)
        {
            if (now.TimeOfDay < periods[i].StartTime)
            {
                var name = i < subjects.Count && !string.IsNullOrWhiteSpace(subjects[i]) ? subjects[i] : "自习";
                _lesson.Text = $"下一节 {periods[i].Name} · {name}";
                _lessonSub.Text = $"{periods[i].Start} 开始";
                return;
            }
        }

        _lesson.Text = "今天课已上完";
        _lessonSub.Text = "记得关投影";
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

    private void Place()
    {
        var screen = Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen is null) return;
        var wa = screen.WorkingArea;
        var scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
        var w = (int)(Bounds.Width * scale);
        Position = new PixelPoint(wa.X + (wa.Width - w) / 2, wa.Y + (int)(12 * scale));
    }
}


