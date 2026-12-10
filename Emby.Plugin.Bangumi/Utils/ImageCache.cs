using System;
using System.Collections.Concurrent;

namespace Emby.Plugin.Bangumi.Utils;

/// <summary>
/// 图片字节的短时缓存（10 分钟）。用于避免同一次刷新里同一张封面/头像被 Emby 反复索取时重复下载。
/// 仅缓存已成功下载的图片，容量有上限。
/// </summary>
public static class ImageCache
{
    private sealed record Entry(byte[] Data, string Mime, DateTime ExpiresAt);

    private static readonly ConcurrentDictionary<string, Entry> Cache = new();
    private const int TtlSeconds = 600;
    private const int MaxEntries = 128;

    public static bool TryGet(string url, out byte[] data, out string mime)
    {
        data = Array.Empty<byte>();
        mime = "image/jpeg";
        var key = Key(url);
        if (!Cache.TryGetValue(key, out var entry))
            return false;
        if (entry.ExpiresAt <= DateTime.UtcNow)
        {
            Cache.TryRemove(key, out _);
            return false;
        }
        data = entry.Data;
        mime = entry.Mime;
        return true;
    }

    public static void Set(string url, byte[] data, string mime)
    {
        if (data.Length == 0) return;
        if (Cache.Count >= MaxEntries) Cache.Clear();
        Cache[Key(url)] = new Entry(data, mime, DateTime.UtcNow.AddSeconds(TtlSeconds));
    }

    public static void Clear() => Cache.Clear();

    private static string Key(string? url) => (url ?? "").ToLowerInvariant();
}
