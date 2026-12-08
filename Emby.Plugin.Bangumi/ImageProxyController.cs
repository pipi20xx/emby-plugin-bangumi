using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Services;

namespace Jellyfin.Plugin.Bangumi;

[Route("/Bangumi/ImageProxy", "GET")]
public class ImageProxyRequest : IReturnVoid
{
    public string url { get; set; } = string.Empty;
}

/// <summary>
/// Bangumi 图片中转下载。
///
/// Emby 服务端在保存封面时，是由核心的 ProviderManager 用自己的 HTTP 客户端去 GET
/// <c>RemoteImageInfo.Url</c>，并不会回调插件的 <c>GetImageResponse</c>，因此这条链路不会经过
/// 插件的 <c>ProxyServerUrl</c>。这里把图片提供器返回的 Url 改成指向本机的这个端点，Emby 核心
/// 于是去取本机地址，真正的远程图片（lain.bgm.tv 等）由插件用带代理的 HttpClient 拉取，
/// 从而保证封面下载也走内置 HTTP 代理。
/// </summary>
[Unauthenticated]
public class ImageProxyController(BangumiApi api, ILogger log) : IService, IRequiresRequest
{
    public IRequest Request { get; set; } = null!;

    public async Task Get(ImageProxyRequest request)
    {
        var response = Request.Response;

        if (!TryGetAllowedUri(request.url, out var uri))
        {
            response.StatusCode = (int)HttpStatusCode.BadRequest;
            await response.CompleteAsync();
            return;
        }

        try
        {
            using var httpClient = api.GetHttpClient();
            using var upstream = await httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
            response.StatusCode = (int)upstream.StatusCode;
            var contentType = upstream.Content.Headers.ContentType?.ToString();
            if (!string.IsNullOrEmpty(contentType))
                response.ContentType = contentType;
            var bytes = await upstream.Content.ReadAsByteArrayAsync();
            await response.OutputWriter.WriteAsync(bytes);
        }
        catch (Exception ex)
        {
            log.Error($"Bangumi image proxy failed for {request.url}: {ex.Message}");
            response.StatusCode = (int)HttpStatusCode.BadGateway;
        }

        await response.CompleteAsync();
    }

    /// <summary>
    /// 只放行 Bangumi 相关域名，避免把本端点变成任意 URL 的开放代理（SSRF）。
    /// </summary>
    private static bool TryGetAllowedUri(string? url, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
            return false;

        var host = parsed.Host;
        if (!(string.Equals(host, "bgm.tv", StringComparison.OrdinalIgnoreCase)
              || host.EndsWith(".bgm.tv", StringComparison.OrdinalIgnoreCase)))
            return false;

        uri = parsed;
        return true;
    }
}
