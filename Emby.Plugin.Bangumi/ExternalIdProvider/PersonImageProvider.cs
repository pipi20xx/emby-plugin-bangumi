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
        if (item is null || !int.TryParse(item.GetProviderId(Constants.ProviderName), out var id))
            return new DynamicImageResponse();

        // 仅离线模式不请求网络（此时头像也无法获取）。
        if (Plugin.Instance?.Configuration?.ArchiveUsageMode == ArchiveUsageMode.ArchiveOnly)
            return new DynamicImageResponse();

        string? imageUrl;
        try
        {
            imageUrl = ImageUrlRewriter.Rewrite(await api.GetPersonImage(id, "large", cancellationToken));
        }
        catch
        {
            imageUrl = null;
        }

        if (string.IsNullOrWhiteSpace(imageUrl))
            return new DynamicImageResponse();

        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var httpClient = api.GetHttpClient();
            using var response = await httpClient.GetAsync(imageUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new DynamicImageResponse();

            var stream = new MemoryStream();
            await response.Content.CopyToAsync(stream, cancellationToken);
            stream.Position = 0;

            var result = new DynamicImageResponse { Stream = stream };
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrWhiteSpace(mediaType))
                result.SetFormatFromMimeType(mediaType);
            PluginLog.Write("图片", $"人物头像 {imageUrl}", true, sw.ElapsedMilliseconds);
            return result;
        }
        catch (Exception ex)
        {
            PluginLog.Write("图片", $"人物头像下载失败：{ex.Message}", false);
            return new DynamicImageResponse();
        }
    }
}
