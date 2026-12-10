using System;
using System.Collections.Generic;
using System.Linq;

namespace Emby.Plugin.Bangumi;

public sealed record PluginLogEntry(DateTime Time, string Category, string Message, bool Success, long ElapsedMs);

/// <summary>
/// 插件操作日志（内存环形缓冲，最多 1000 条，默认关闭）。
/// 开启后会记录：外部 API 访问、图片下载、代理使用情况、授权、离线库更新、插件更新等操作。
/// 仅保存在内存中，重启 Emby 后清空；默认关闭时写入是空操作，几乎没有开销。
/// </summary>
public static class PluginLog
{
    private const int MaxEntries = 1000;
    private static readonly object Sync = new();
    private static readonly LinkedList<PluginLogEntry> Entries = new();
    private static string _lastKey = "";
    private static DateTime _lastAt = DateTime.MinValue;

    public static bool Enabled => Plugin.Instance?.Configuration?.EnableActionLog ?? false;

    public static void Write(string category, string message, bool success = true, long elapsedMs = 0)
    {
        if (!Enabled) return;
        if (message.Length > 500) message = message[..500];
        var entry = new PluginLogEntry(DateTime.Now, category, message, success, elapsedMs);
        var dedupeKey = category + "|" + message;
        lock (Sync)
        {
            // 2 秒内完全相同的记录只保留一条，避免同一次刷新把同一操作刷屏。
            if (dedupeKey == _lastKey && (DateTime.Now - _lastAt).TotalSeconds < 2)
                return;
            _lastKey = dedupeKey;
            _lastAt = DateTime.Now;

            Entries.AddLast(entry);
            while (Entries.Count > MaxEntries)
                Entries.RemoveFirst();
        }
    }

    public static List<PluginLogEntry> Snapshot()
    {
        lock (Sync)
        {
            return Enumerable.Reverse(Entries).ToList();
        }
    }

    public static void Clear()
    {
        lock (Sync)
        {
            Entries.Clear();
        }
    }

    /// <summary>当前代理状态文本（隐藏用户名密码，只显示 scheme://host:port 或“直连”）。</summary>
    public static string ProxyText()
    {
        var raw = Plugin.Instance?.Configuration?.ProxyServerUrl?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(raw))
            return "直连";
        if (!raw.Contains("://"))
            raw = "http://" + raw;
        if (Uri.TryCreate(raw, UriKind.Absolute, out var uri))
        {
            var host = uri.Host + (uri.IsDefaultPort ? "" : ":" + uri.Port);
            return "代理 " + uri.Scheme + "://" + host;
        }
        return "代理（配置无效）";
    }
}
