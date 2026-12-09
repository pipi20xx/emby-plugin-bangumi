using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Bangumi.Configuration;
using Jellyfin.Plugin.Bangumi.Model;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Providers;
using Episode = MediaBrowser.Controller.Entities.TV.Episode;

namespace Jellyfin.Plugin.Bangumi.ExternalIdProvider;

public class EpisodeProvider(BangumiApi api, ILogger log) : IRemoteMetadataProvider<Episode, EpisodeInfo>, IHasOrder, IHasSupportedExternalIdentifiers
{
    private static PluginConfiguration Configuration => Plugin.Instance!.Configuration;

    public int Order => -5;

    public string Name => Constants.ProviderName;
    
    public string[] GetSupportedExternalIdentifiers() => [Constants.ProviderName];

    public async Task<MetadataResult<Episode>> GetMetadata(EpisodeInfo info, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var episode = await GetEpisode(info, cancellationToken);

        log.Info("metadata for {0}: {1}", info.Name, episode);

        var result = new MetadataResult<Episode> { ResultLanguage = Constants.Language };

        if (episode == null)
            return result;

        result.Item = new Episode();
        result.HasMetadata = true;
        result.Item.ProviderIds.Add(Constants.ProviderName, $"{episode.Id}");

        if (DateTime.TryParse(episode.AirDate, out var airDate))
            result.Item.PremiereDate = airDate;
        if (episode.AirDate.Length == 4)
            result.Item.ProductionYear = int.Parse(episode.AirDate);

        result.Item.Name = episode.Name;
        result.Item.OriginalTitle = episode.OriginalName;
        // 回卷匹配时保留本地集号：本地 EP01 命中 BGM 序号 49 时，Emby 中仍显示第 1 集
        result.Item.IndexNumber = info.IndexNumber is { } localIndex && Math.Abs(episode.Order - localIndex) >= 0.1
            ? localIndex
            : (int)episode.Order;
        result.Item.Overview = string.IsNullOrEmpty(episode.Description) ? null : episode.Description;
        result.Item.ParentIndexNumber = info.ParentIndexNumber ?? 1;

        if (episode.Type == EpisodeType.Normal && result.Item.ParentIndexNumber > 0)
        {
            // BGM 没有剧集标题时兜底为「第 N 集」
            if (string.IsNullOrEmpty(result.Item.Name) || string.IsNullOrEmpty(result.Item.OriginalTitle))
            {
                var displayIndex = result.Item.IndexNumber ?? (int)episode.Order;
                if (string.IsNullOrEmpty(result.Item.Name))
                    result.Item.Name = $"第 {displayIndex} 集";
                if (string.IsNullOrEmpty(result.Item.OriginalTitle))
                    result.Item.OriginalTitle = result.Item.Name;
            }

            return result;
        }

        // mark episode as special
        result.Item.ParentIndexNumber = 0;

        // use title and overview from special episode subject if episode data is empty
        var series = await api.GetSubject(episode.ParentId, cancellationToken);
        if (series == null)
            return result;

        // use title from special episode subject if episode data is empty
        if (string.IsNullOrEmpty(result.Item.Name))
            result.Item.Name = series.Name;
        if (string.IsNullOrEmpty(result.Item.OriginalTitle))
            result.Item.OriginalTitle = series.OriginalName;

        return result;
    }

    public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(EpisodeInfo searchInfo, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    public Task<HttpResponseInfo> GetImageResponse(string url, CancellationToken cancellationToken)
    {
        return api.GetImageResponse(url, cancellationToken);
    }

    private async Task<Model.Episode?> GetEpisode(EpisodeInfo searchInfo, CancellationToken token)
    {
        var localConfiguration = await LocalConfiguration.ForPath(searchInfo.Path);

        var seasonId = localConfiguration.Id;
        if (seasonId == 0)
            if (!int.TryParse(searchInfo.SeasonProviderIds.GetOrDefault(Constants.ProviderName), out seasonId))
                if (!int.TryParse(searchInfo.SeriesProviderIds.GetOrDefault(Constants.ProviderName), out seasonId))
                    return null;

        double? episodeIndex = searchInfo.IndexNumber;

        if (episodeIndex is null)
            return null;

        var offset = localConfiguration.ResolveOffset(searchInfo.Path);
        if (offset != 0)
            episodeIndex -= offset;

        if (int.TryParse(searchInfo.GetProviderId(Constants.ProviderName), out var episodeId))
        {
            var episode = await api.GetEpisode(episodeId, token);
            if (episode == null)
                goto SkipBangumiId;

            if (Configuration.TrustExistedBangumiId)
                return episode;

            if (episode.ParentId == seasonId && Math.Abs(episode.Order - episodeIndex!.Value) < 0.1)
                return episode;
        }

        SkipBangumiId:
        var episodeListData = await api.GetSubjectEpisodeList(seasonId, null, episodeIndex!.Value, token);
        if (episodeListData == null)
            return null;

        // 1) 先用本地集号精确匹配（原有行为，覆盖本地集号与 BGM 序号一致的情况，如 49-60）
        var exact = episodeListData
            .OrderBy(x => x.Type)
            .FirstOrDefault(x => x.Order.Equals(episodeIndex));
        if (exact != null)
            return exact;

        // 2) 再按「条目内集数」ep 精确匹配：
        //    BGM 续季的 sort 是跨季连续编号（如 49-60），ep 却按本季从 1 重新开始；
        //    本地按本季编号（EP01-12）命名时，用 ep 直接命中，无需依赖取模回卷。
        var byEpisodeIndex = episodeListData
            .OrderBy(x => x.Type)
            .FirstOrDefault(x => x.Type == EpisodeType.Normal && x.Index > 0 && x.Index.Equals(episodeIndex!.Value));
        if (byEpisodeIndex != null)
            return byEpisodeIndex;

        // 3) 仍无法命中时，回退到取模回卷（兼容本地用绝对编号或超范围大编号命名的历史情况）：
        //    BGM 序号是跨季连续编号（如 49-60），本地按本季编号（01-12）命名时映射到连续序号区间。
        return FindByRollingNumber(episodeListData, episodeIndex.Value);
    }

    /// <summary>
    /// 集号回卷匹配（与 AniBT 的跨季连续编号回卷思路一致），双向兼容两种本地命名方式：
    /// <para>场景 A：BGM 序号是跨季连续编号（如 49-60），本地按本季编号（01-12）命名 →
    /// 把本地 1..N 映射到 BGM 的 minOrder..maxOrder（本地 01 → 49、12 → 60）。</para>
    /// <para>场景 B：BGM 序号从 1 开始（1-N），本地用绝对/大编号（49-60）命名 →
    /// 把本地编号取模回卷到 BGM 的 1..N（本地 49 → 1、60 → 12）。</para>
    /// <para>本地集号与 BGM 序号一致时由精确匹配直接处理，不会进入这里。</para>
    /// </summary>
    private static Model.Episode? FindByRollingNumber(IEnumerable<Model.Episode> episodes, double index)
    {
        if (index < 1)
            return null;

        var normal = episodes.Where(x => x.Type == EpisodeType.Normal && x.Order >= 1).ToList();
        if (normal.Count == 0)
            return null;

        var minOrder = normal.Min(x => x.Order);
        var maxOrder = normal.Max(x => x.Order);
        var span = maxOrder - minOrder + 1;
        if (span < 1)
            return null;

        // 场景 A：BGM 序号不是从 1 开始，本地是本季编号（1..N）→ 映射到 BGM 连续序号
        if (minOrder > 1 && index <= span)
        {
            var mapped = minOrder + ((index - 1) % span);
            var hit = normal.FirstOrDefault(x => Math.Abs(x.Order - mapped) < 0.1);
            if (hit != null)
                return hit;
        }

        // 场景 B：BGM 序号从 1 开始，本地是超出范围的大编号 → 取模回卷到 1..N
        if (minOrder <= 1 && index > maxOrder)
        {
            var mapped = ((index - 1) % span) + 1;
            var hit = normal.FirstOrDefault(x => Math.Abs(x.Order - mapped) < 0.1);
            if (hit != null)
                return hit;
        }

        return null;
    }
}
