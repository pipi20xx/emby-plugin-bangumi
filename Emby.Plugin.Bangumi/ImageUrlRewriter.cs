using System;
using Jellyfin.Plugin.Bangumi.Utils;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.Bangumi;

/// <summary>
/// 图片地址改写：把 Bangumi 图片域名（lain.bgm.tv 等）替换成用户配置的「图片反代地址」。
///
/// 用于封面（由插件自己下载）以及人物/演员图片（Emby 会把 PersonInfo.ImageUrl 作为人物条目的图片
/// 远程地址，再由核心下载）——统一在生成 URL 时换成能访问的反代地址。
/// </summary>
internal static class ImageUrlRewriter
{
    public static string? Rewrite(string? url)
    {
        var normalized = ImageUrlNormalizer.Normalize(url);
        if (string.IsNullOrWhiteSpace(normalized))
            return normalized;

        var proxyBase = Plugin.Instance?.Configuration?.ImageProxyUrl;
        if (string.IsNullOrWhiteSpace(proxyBase))
            return normalized;

        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
            return normalized;

        if (!IsBangumiImageHost(uri.Host))
            return normalized;

        if (!Uri.TryCreate(proxyBase.Trim(), UriKind.Absolute, out var baseUri)
            || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
            return normalized;

        var builder = new UriBuilder(uri)
        {
            Scheme = baseUri.Scheme,
            Host = baseUri.Host,
            Port = baseUri.IsDefaultPort ? -1 : baseUri.Port
        };

        var prefix = baseUri.AbsolutePath.TrimEnd('/');
        if (prefix.Length > 0)
            builder.Path = prefix + uri.AbsolutePath;

        return builder.Uri.AbsoluteUri;
    }

    /// <summary>
    /// 改写人物（演员/制作人/角色）信息里的图片地址，供剧情元数据的 People 使用。
    /// </summary>
    public static PersonInfo RewritePerson(PersonInfo info)
    {
        info.ImageUrl = Rewrite(info.ImageUrl);
        return info;
    }

    private static bool IsBangumiImageHost(string host)
    {
        return string.Equals(host, "lain.bgm.tv", StringComparison.OrdinalIgnoreCase)
               || string.Equals(host, "bgm.tv", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".bgm.tv", StringComparison.OrdinalIgnoreCase);
    }
}
