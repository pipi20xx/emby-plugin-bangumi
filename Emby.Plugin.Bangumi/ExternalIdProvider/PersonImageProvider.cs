using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugin.Bangumi.Configuration;
using Emby.Plugin.Bangumi.Utils;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Emby.Plugin.Bangumi.ExternalIdProvider;

/// <summary>
/// 人物（演员/制作人）头像提供器。
/// 离线数据库不含图片，而「离线优先」模式下演员信息里没有头像 URL；此提供器按人物 Bangumi ID
/// 在线取一次头像，让演员/人物头像在离线优先模式下也能补上（「仅离线」模式不联网，故不提供）。
/// </summary>
public class PersonImageProvider(BangumiApi api) : IDynamicImageProvider, IHasOrder
{
    public int Order => -5;

    public string Name => Constants.ProviderName;

    public bool Supports(BaseItem item)
    {
        return item is Person;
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
        if (item is null)
            return new DynamicImageResponse();

        string? imageUrl;
        try
        {
            if (int.TryParse(item.GetProviderId(Constants.CharacterProviderName), out var characterId))
                imageUrl = ImageUrlRewriter.Rewrite(await api.GetCharacterImage(characterId, cancellationToken));
            else if (int.TryParse(item.GetProviderId(Constants.ProviderName), out var id))
                imageUrl = ImageUrlRewriter.Rewrite(await api.GetPersonImage(id, "large", cancellationToken));
            else
                return new DynamicImageResponse();
        }
        catch
        {
            imageUrl = null;
        }

        if (string.IsNullOrWhiteSpace(imageUrl))
            return new DynamicImageResponse();

        if (ImageCache.TryGet(imageUrl!, out var cachedBytes, out var cachedMime))
        {
            if (PluginLog.Enabled) PluginLog.Write("图片", $"人物头像（缓存命中）{imageUrl}");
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
            PluginLog.Write("图片", $"人物头像 {imageUrl}（{PluginLog.ProxyText()}）", true, sw.ElapsedMilliseconds);
            return result;
        }
        catch (Exception ex)
        {
            PluginLog.Write("图片", $"人物头像下载失败：{ex.Message}（{PluginLog.ProxyText()}）", false);
            return new DynamicImageResponse();
        }
    }
}
