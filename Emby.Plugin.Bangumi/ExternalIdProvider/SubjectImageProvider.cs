using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugin.Bangumi.Configuration;
using Emby.Plugin.Bangumi.Utils;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Emby.Plugin.Bangumi.ExternalIdProvider;

/// <summary>
/// 图片提供器（动态实现）。
///
/// 关键区别：<see cref="IDynamicImageProvider"/> 由 Emby 调用 <see cref="GetImage"/>，我们返回图片
/// <see cref="Stream"/>，Emby 直接把流存成本地图片，不再由 Emby 核心用自己的 HttpClientManager 去
/// 下载远程 URL。因此图片下载完全走插件自己的 <see cref="BangumiApi.GetHttpClient"/>（带 ProxyServerUrl），
/// 剧集/季这类「非文件型」条目也能走内置 HTTP 代理。
///
/// 代价：这些条目需要重新抓图（对已有图片的条目执行「替换所有图片」），且不再出现在 Emby 的
/// 「远程选图」列表里（因为不再是 IRemoteImageProvider）。
/// </summary>
public class SubjectImageProvider(BangumiApi api) : IDynamicImageProvider, IHasOrder
{
    public int Order => -5;
    public string Name => Constants.ProviderName;

    public bool Supports(BaseItem item)
    {
        return item is Series or Season or Movie;
    }

    public ImageType[] GetSupportedImages(BaseItem item)
    {
        return [ImageType.Primary];
    }

    public async Task<DynamicImageResponse> GetImage(BaseMetadataResult itemResult, ImageType type, CancellationToken cancellationToken)
    {
        if (type != ImageType.Primary)
            return new DynamicImageResponse();

        var item = itemResult.BaseItem;
        if (item is null || !int.TryParse(item.GetProviderId(Constants.ProviderName), out var id))
            return new DynamicImageResponse();

        var subject = await api.GetSubject(id, cancellationToken);
        var imageUrl = ImageUrlRewriter.Rewrite(subject?.DefaultImage);
        if (string.IsNullOrWhiteSpace(imageUrl) || ImageUrlNormalizer.IsNoIconSubjectImage(imageUrl))
        {
            // 离线库不含图片：无论哪种模式（包括“仅离线”）都尝试在线取图；无网络时自然失败、不显示。
            try
            {
                imageUrl = ImageUrlRewriter.Rewrite(await api.GetSubjectImage(id, "large", cancellationToken));
            }
            catch
            {
                imageUrl = null;
            }
        }

        if (string.IsNullOrWhiteSpace(imageUrl) || ImageUrlNormalizer.IsNoIconSubjectImage(imageUrl))
            return new DynamicImageResponse();

        if (ImageCache.TryGet(imageUrl!, out var cachedBytes, out var cachedMime))
        {
            if (PluginLog.Enabled) PluginLog.Write("图片", $"封面（缓存命中）{imageUrl}");
            var cachedResponse = new DynamicImageResponse { Stream = new MemoryStream(cachedBytes) };
            cachedResponse.SetFormatFromMimeType(cachedMime);
            return cachedResponse;
        }

        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var httpClient = api.GetHttpClient();
            using var response = await httpClient.GetAsync(imageUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new DynamicImageResponse();

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            var mime = ImageMimeHelper.Resolve(response.Content.Headers.ContentType?.MediaType, imageUrl);
            ImageCache.Set(imageUrl!, bytes, mime);

            var result = new DynamicImageResponse { Stream = new MemoryStream(bytes) };
            result.SetFormatFromMimeType(mime);
            PluginLog.Write("图片", $"封面 {imageUrl}（{PluginLog.ProxyText()}）", true, sw.ElapsedMilliseconds);
            return result;
        }
        catch (Exception ex)
        {
            PluginLog.Write("图片", $"封面下载失败：{ex.Message}（{PluginLog.ProxyText()}）", false);
            return new DynamicImageResponse();
        }
    }
}
