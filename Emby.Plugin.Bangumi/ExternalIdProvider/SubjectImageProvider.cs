using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Bangumi.Utils;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.Bangumi.ExternalIdProvider;

public class SubjectImageProvider(BangumiApi api, IServerApplicationHost applicationHost) : IRemoteImageProvider, IHasOrder
{
    public int Order => -5;
    public string Name => Constants.ProviderName;

    public bool Supports(BaseItem item)
    {
        return item is Series or Season or Movie;
    }

    public IEnumerable<ImageType> GetSupportedImages(BaseItem item)
    {
        return [ImageType.Primary];
    }

    public async Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, LibraryOptions libraryOptions, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!int.TryParse(item.GetProviderId(Constants.ProviderName), out var id))
            return [];

        var subject = await api.GetSubject(id, cancellationToken);

        var imageUrl = ImageUrlNormalizer.Normalize(subject?.DefaultImage);
        if (imageUrl is not null && !ImageUrlNormalizer.IsNoIconSubjectImage(imageUrl))
        {
            var proxyUrl = await BuildProxyUrl(imageUrl, cancellationToken);
            return
            [
                new RemoteImageInfo
                {
                    ProviderName = Constants.ProviderName,
                    Type = ImageType.Primary,
                    // Url 由 Emby 核心负责下载并保存：指向本机中转端点，让真正的 lain.bgm.tv 请求走插件代理。
                    Url = proxyUrl,
                    // 预览缩略图仍用原始地址，避免核心/前端把它当成本地资源。
                    ThumbnailUrl = imageUrl
                }
            ];
        }

        return [];
    }

    /// <summary>
    /// 生成指向本插件的本机图片中转地址。Emby 核心保存封面时会 GET 这个地址，
    /// 由 <see cref="ImageProxyController"/> 用带代理的 HttpClient 去拉取真实图片。
    /// </summary>
    private async Task<string> BuildProxyUrl(string imageUrl, CancellationToken cancellationToken)
    {
        var baseUrl = (await applicationHost.GetLocalApiUrl(cancellationToken)).TrimEnd('/');
        return $"{baseUrl}/Bangumi/ImageProxy?url={Uri.EscapeDataString(imageUrl)}";
    }

    public Task<HttpResponseInfo> GetImageResponse(string url, CancellationToken cancellationToken)
    {
        return api.GetImageResponse(ResolveProxyUrl(url), cancellationToken);
    }

    /// <summary>
    /// 如果核心把我们的中转地址又直接传回 <c>GetImageResponse</c>，就取出其中真实的图片地址，
    /// 避免再用「带外部代理」的 HttpClient 去访问本机地址（那样会经由代理打不到 127.0.0.1/内网）。
    /// </summary>
    private static string ResolveProxyUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.AbsolutePath.EndsWith("/Bangumi/ImageProxy", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var index = pair.IndexOf('=');
                if (index > 0 && pair[..index] == "url")
                    return Uri.UnescapeDataString(pair[(index + 1)..]);
            }
        }

        return url;
    }
}
