using System.Text.Json;
using Avalonia.Threading;
using SmartTeachPen.Sdk;

namespace SmartTeachIsland;

/// <summary>
/// CI通 提醒桥的读取端：CI 插件推出来的提醒由 CiTong 写进 ci-remind.json，
/// 这里一秒看一次，有新的就用 STI 同款提醒弹窗渲染（无系统标题栏、指针移入淡化）。
/// </summary>
public static class CiBridge
{
    private static Timer? _timer;
    private static long _stamp;
    private static IStpHost? _host;

    public static void Attach(IStpHost host)
    {
        _host = host;
        _timer ??= new Timer(_ => Poll(), null, 1000, 1000);
    }

    public static void Detach()
    {
        _timer?.Dispose();
        _timer = null;
        _stamp = 0;
    }

    private static string Dir => Path.Combine(_host?.StpDataDirectory ?? AppContext.BaseDirectory, "ciplugins");

    private static void Poll()
    {
        try
        {
            var file = Path.Combine(Dir, "ci-remind.json");
            if (!File.Exists(file)) return;

            var stamp = File.GetLastWriteTimeUtc(file).Ticks;
            if (stamp == Interlocked.Read(ref _stamp)) return;
            Interlocked.Exchange(ref _stamp, stamp);

            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            var title = Text(root, "title");
            var message = Text(root, "message");
            var glyph = Text(root, "glyph");
            var provider = Text(root, "provider");
            if (title.Length == 0 && message.Length == 0) return;

            Dispatcher.UIThread.Post(() =>
                Reminders.Show(title.Length == 0 ? (provider.Length == 0 ? "提醒" : provider) : title,
                    message, glyph.Length == 0 ? "\uE7ED" : glyph));
        }
        catch { /* 桥断了不能把看板带下去 */ }
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
