using System;
using Jellyfin.Plugin.Bangumi.Utils;

namespace Jellyfin.Plugin.Bangumi;

/// <summary>
/// 图片地址改写：把 Bangumi 图片域名（lain.bgm.tv 等）替换成用户配置的「图片反代地址」。
///
/// 背景：图片（封面）是 Emby 核心在 <c>ProviderManager.SaveImageFromRemoteUrl</c> 里用自己的
/// <c>HttpClientManager</c> 直接下载的，插件的内置 HTTP 代理覆盖不到这条链路。若服务器直连
/// lain.bgm.tv 不稳定，可配置一个能访问 Bangumi 图片的反向代理地址（保持 <c>/pic/...</c> 路径），
/// 这里会把图片 URL 的 scheme/host（以及可选的前缀路径）替换成该反代地址。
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

    private static bool IsBangumiImageHost(string host)
    {
        return string.Equals(host, "lain.bgm.tv", StringComparison.OrdinalIgnoreCase)
               || string.Equals(host, "bgm.tv", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".bgm.tv", StringComparison.OrdinalIgnoreCase);
    }
}
