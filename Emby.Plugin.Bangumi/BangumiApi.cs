using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugin.Bangumi.Configuration;
using Emby.Plugin.Bangumi.Model;
using Emby.Plugin.Bangumi.Utils;
using MediaBrowser.Controller.Entities;
using Person = Emby.Plugin.Bangumi.Model.Person;
using User = Emby.Plugin.Bangumi.Model.User;
using HttpRequestOptions = MediaBrowser.Common.Net.HttpRequestOptions;

namespace Emby.Plugin.Bangumi;

public partial class BangumiApi
{
    private const int PageSize = 50;
    private const int Offset = 20;

    // 条目图片重定向地址短时缓存，避免同一次刷新里多次请求 /v0/subjects/{id}/image。
    private static readonly ConcurrentDictionary<string, (string Url, DateTime ExpiresAt)> SubjectImageUrlCache = new();

    internal static string BaseWebsiteUrl => NormalizeBaseUrl(
        Plugin.Instance?.Configuration?.BaseWebsiteUrl,
        "https://bgm.tv");

    private static string BaseUrl => NormalizeBaseUrl(
        Plugin.Instance?.Configuration?.BaseServerUrl,
        "https://api.bgm.tv");

    private static string NormalizeBaseUrl(string? url, string fallback)
    {
        return string.IsNullOrWhiteSpace(url) ? fallback : url.Trim().TrimEnd('/');
    }

    public Task<IEnumerable<Subject>> SearchSubject(string keyword, CancellationToken token)
    {
        var type = Plugin.Instance!.Configuration.PreferAnimeSearch ? SubjectType.Anime : (SubjectType?)null;
        return SearchSubject(keyword, type, token);
    }

    public async Task<IEnumerable<Subject>> SearchSubject(string keyword, SubjectType? type, CancellationToken token)
    {
        if (string.IsNullOrEmpty(keyword))
            return [];
        try
        {
            if (Plugin.Instance!.Configuration.UseTestingSearchApi)
            {
                var searchParams = new SearchParams { Keyword = keyword };
                if (type != null)
                    searchParams.Filter.Type = [type.Value];
                var searchResult = await Post<SearchResult<Subject>>($"{BaseUrl}/v0/search/subjects", new JsonContent(searchParams), token);
                return searchResult?.Data ?? [];
            }
            else
            {
                // remove special symbols in keyword
                var keywordForSearch = keyword.Replace("-", " ").Replace("!", " ").Replace("@", " ").Trim();

                var url = $"{BaseUrl}/search/subject/{Uri.EscapeDataString(keywordForSearch)}?responseGroup=large";
                if (type != null)
                    url += $"&type={(int)type}";
                var searchResult = await Get<SearchResult<Subject>>(url, token);
                var list = (searchResult?.List ?? []).ToList();

                if (list.Count == 0)
                    return [];

                return list;
            }
        }
        catch (JsonException)
        {
            // 404 Not Found Anime
            return [];
        }
    }

    public async Task<Subject?> GetSubject(int id, CancellationToken token)
    {
        if (id <= 0) return null;
        if (UseArchive && ArchiveStore is { } archiveData)
        {
            var archived = await archiveData.Subject.FindById(id, token);
            if (archived != null)
            {
                if (PluginLog.Enabled) PluginLog.Write("离线库", $"命中条目 #{id}");
                return archived.ToSubject();
            }
            if (ArchiveOnly)
            {
                if (PluginLog.Enabled) PluginLog.Write("离线库", $"未命中条目 #{id}（仅离线，返回空）", false);
                return null;
            }
            if (PluginLog.Enabled) PluginLog.Write("离线库", $"未命中条目 #{id} → 走在线");
        }
        return await Get<Subject>($"{BaseUrl}/v0/subjects/{id}", token);
    }

    public Task<string?> GetSubjectImage(int id, CancellationToken token)
    {
        return GetSubjectImage(id, "large", token);
    }

    public async Task<string?> GetSubjectImage(int id, string type, CancellationToken token)
    {
        var cacheKey = $"{id}:{type}";
        if (SubjectImageUrlCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAt > DateTime.UtcNow)
            return cached.Url;

        var imageUrl = ImageUrlNormalizer.Normalize(
            await FollowRedirection($"{BaseUrl}/v0/subjects/{id}/image?type={type}", token));
        imageUrl = ImageUrlNormalizer.IsNoIconSubjectImage(imageUrl) ? null : imageUrl;
        if (!string.IsNullOrEmpty(imageUrl))
            SubjectImageUrlCache[cacheKey] = (imageUrl!, DateTime.UtcNow.AddMinutes(10));
        return imageUrl;
    }

    public async Task<IEnumerable<Episode>?> GetSubjectEpisodeList(int id, EpisodeType? type, double episodeNumber, CancellationToken token)
    {
        if (id <= 0) return null;

        if (UseArchive && ArchiveStore is { } archiveData)
        {
            var archivedEpisodes = (await archiveData.SubjectEpisodeRelation.GetEpisodes(id, token))
                .Where(x => type == null || x.Type == type)
                .Select(x => x.ToEpisode())
                .ToList();
            if (archivedEpisodes.Count > 0)
            {
                if (PluginLog.Enabled) PluginLog.Write("离线库", $"命中剧集列表 #{id}（{archivedEpisodes.Count} 集）");
                return archivedEpisodes;
            }
            if (ArchiveOnly)
            {
                if (PluginLog.Enabled) PluginLog.Write("离线库", $"未命中剧集列表 #{id}（仅离线）", false);
                return [];
            }
            if (PluginLog.Enabled) PluginLog.Write("离线库", $"未命中剧集列表 #{id} → 走在线");
        }

        var result = await GetSubjectEpisodeListWithOffset(id, type, 0, token);
        if (result == null)
            return null;
        if (result.Total <= PageSize)
            return result.Data;
        if (episodeNumber <= result.Data.Max(episode => episode.Order) && episodeNumber >= result.Data.Min(episode => episode.Order))
            return result.Data;

        // guess offset number
        var offset = Math.Min((int)episodeNumber, result.Total) - Offset;

        var initialResult = result;
        var history = new HashSet<int>();

        RequestEpisodeList:
        if (offset < 0)
            return result.Data;
        if (offset > result.Total)
            return result.Data;
        if (history.Contains(offset))
            return result.Data;
        history.Add(offset);

        try
        {
            result = await GetSubjectEpisodeListWithOffset(id, type, offset, token);
            if (result == null)
                return initialResult.Data;
        }
        catch (HttpRequestException e)
        {
            // bad request: offset is out of range
            if (e.StatusCode == HttpStatusCode.BadRequest)
                return initialResult.Data;
            throw;
        }

        if (result.Data.Any(x => (int)x.Order == (int)episodeNumber))
            return result.Data;

        var filteredEpisodeList = result.Data.Where(x => x.Type == (type ?? EpisodeType.Normal));
        if (!filteredEpisodeList.Any())
            filteredEpisodeList = result.Data;

        if (filteredEpisodeList.Min(x => x.Order) > episodeNumber)
            offset -= PageSize;
        else
            offset += PageSize;

        goto RequestEpisodeList;
    }

    public async Task<DataList<Episode>?> GetSubjectEpisodeListWithOffset(int id, EpisodeType? type, double offset, CancellationToken token)
    {
        if (id <= 0) return null;
        var url = $"{BaseUrl}/v0/episodes?subject_id={id}&limit={PageSize}";
        if (type != null)
            url += $"&type={(int)type}";
        if (offset > 0)
            url += $"&offset={offset}";
        var result = await Get<DataList<Episode>>(url, token);
        if (result is { Total: > 0 })
            return result;

        // Fallback to legacy API for older music subjects or empty v0 results
        var legacyUrl = $"{BaseUrl}/subject/{id}?responseGroup=large";
        var legacyResult = await Get<LegacySubject>(legacyUrl, token);
        if (legacyResult?.Eps == null || legacyResult.Eps.Count == 0)
            return result;

        var eps = legacyResult.Eps
            .Where(ep => ep.Type == type || type == null)
            .Select(ep => new Episode
            {
                Id = ep.Id,
                ParentId = id,
                Type = ep.Type,
                OriginalNameRaw = ep.Name,
                ChineseNameRaw = ep.NameCn,
                Order = ep.Sort,
                Disc = ep.Disc,
                AirDate = ep.AirDate,
                DescriptionRaw = ep.Desc
            })
            .ToList();

        return new DataList<Episode>
        {
            Total = eps.Count,
            Limit = PageSize,
            Offset = (int)offset,
            Data = eps.Skip((int)offset).Take(PageSize).ToList()
        };
    }

    private class LegacySubject
    {
        [JsonPropertyName("eps")]
        public List<LegacyEpisode>? Eps { get; set; }

        [JsonPropertyName("crt")]
        public List<LegacyPerson>? Characters { get; set; }

        [JsonPropertyName("staff")]
        public List<LegacyPerson>? Staff { get; set; }
    }

    private class LegacyPerson
    {
        public int Id { get; set; }

        [JsonPropertyName("name_cn")]
        public string? NameCn { get; set; }
    }

    private class LegacyEpisode
    {
        public int Id { get; set; }
        public EpisodeType Type { get; set; }
        public string Name { get; set; } = "";
        [JsonPropertyName("name_cn")]
        public string? NameCn { get; set; }
        public double Sort { get; set; }
        public int Disc { get; set; }
        [JsonPropertyName("airdate")]
        public string AirDate { get; set; } = "";
        public string? Desc { get; set; }
    }

    public async Task<IEnumerable<RelatedSubject>?> GetRelatedSubjects(int id, CancellationToken token)
    {
        if (id <= 0) return null;
        if (UseArchive && ArchiveStore is { } archiveData)
        {
            var archived = await archiveData.SubjectRelations.Get(id, token);
            if (archived.Any()) return archived;
            if (ArchiveOnly) return [];
        }
        return await Get<IEnumerable<RelatedSubject>>($"{BaseUrl}/v0/subjects/{id}/subjects", token);
    }

    public static bool IsOVAOrMovie(Subject subject)
    {
        return subject.Platform == SubjectPlatform.Movie
               || subject.Platform == SubjectPlatform.OVA
               || subject.GenreTags.Contains("OVA")
               || subject.GenreTags.Contains("剧场版");
    }

    public async Task<Subject?> SearchNextSubject(int id, CancellationToken token)
    {
        if (id <= 0) return null;

        //What would happen in Emby if I use `_plugin`?
        var maxRequestCount = Plugin.Instance?.Configuration?.SeasonGuessMaxSearchCount ?? 2;
        var relatedSubjects = await GetRelatedSubjects(id, token);
        var currentLevel = relatedSubjects?.Where(item => item.Relation == SubjectRelation.Sequel).ToArray() ?? [];

        for (var i = 0; i < maxRequestCount && currentLevel.Length > 0; i++)
        {
            var subjects = await Task.WhenAll(currentLevel.Select(rs => GetSubject(rs.Id, token)));
            var validSubjects = subjects.OfType<Subject>().ToArray();

            var candidate = validSubjects.FirstOrDefault(s => !IsOVAOrMovie(s));
            if (candidate != null)
            {
                Console.WriteLine($"BangumiApi: Season guess of id #{id} end at level {i + 1}");
                return candidate;
            }

            var nextLevel = new List<RelatedSubject>();
            foreach (var subject in validSubjects)
            {
                var nextRelatedSubjects = await GetRelatedSubjects(subject.Id, token);
                if (nextRelatedSubjects != null)
                    nextLevel.AddRange(nextRelatedSubjects.Where(rs => rs.Relation == SubjectRelation.Sequel));
            }

            currentLevel = [.. nextLevel];
        }

        Console.WriteLine($"BangumiApi: Season guess of id #{id} failed after {maxRequestCount} levels");
        return null;
    }

    public async Task<Subject?> SearchPreviousSubject(int id, int maxRequestCount, CancellationToken token)
    {
        var subjects = await SearchPreviousSubjects(id, maxRequestCount, token);
        return subjects.LastOrDefault()?.FirstOrDefault();
    }

    public async Task<List<Subject[]>> SearchPreviousSubjects(int id, int maxRequestCount, CancellationToken token)
    {
        if (id <= 0 || maxRequestCount <= 0) return [];

        var currentSubject = await GetSubject(id, token);
        if (currentSubject == null) return [];

        var result = new List<Subject[]> { new[] { currentSubject } };

        for (int i = 0; i < maxRequestCount; i++)
        {
            var lastLoopSubjects = result[^1];
            List<Subject> currentLoopResult = [];
            foreach (var subject in lastLoopSubjects)
            {
                await AddPrequelSubjectsFromSubject(subject, currentLoopResult, token);
            }

            if (currentLoopResult.Count == 0) break;

            result.Add([.. currentLoopResult]);
        }

        return result;
    }

    private async Task AddPrequelSubjectsFromSubject(Subject subject, List<Subject> currentLoopResult, CancellationToken token)
    {
        var relatedSubjects = await GetRelatedSubjects(subject.Id, token);
        if (relatedSubjects == null) return;

        var prequels = relatedSubjects.Where(item => item.Relation == SubjectRelation.Prequel).ToArray();
        if (prequels.Length == 0) return;

        var idsToFetch = prequels
            .Select(item => item.Id)
            .Where(id => !currentLoopResult.Any(s => s.Id == id))
            .Distinct()
            .ToArray();

        if (idsToFetch.Length == 0) return;

        var subjects = await Task.WhenAll(idsToFetch.Select(id => GetSubject(id, token)));
        var validSubjects = subjects.OfType<Subject>().ToArray();

        if (validSubjects.Any(s => !IsOVAOrMovie(s)))
        {
            validSubjects = [.. validSubjects.Where(s => !IsOVAOrMovie(s))];
        }

        currentLoopResult.AddRange(validSubjects);
    }

    /// <summary>
    /// 获取此条目的所有关联动画条目
    /// </summary>
    public async Task<List<int>> GetAllAnimeSeriesSubjectIds(int seriesId, CancellationToken token)
    {
        HashSet<int> allSubjectIds = new HashSet<int>();
        var queue = new Queue<int>();
        queue.Enqueue(seriesId);

        int requestCount = 0;
        int maxRequestCount = 1024; // 最多请求数


        while (queue.Count > 0 && requestCount < maxRequestCount)
        {
            var currentSeriesId = queue.Dequeue();
            // 将 id 添加进集合
            if (allSubjectIds.Add(currentSeriesId))
            {
                // 获取关联条目
                var results = await GetRelatedSubjects(currentSeriesId, token);
                if (results is null)
                    continue;

                // 遍历条目，判断关系，仅处理动画
                // 不同世界观、不同演绎……等视作单独系列，故未作判断
                foreach (var result in results.Where(r => r.Type == SubjectType.Anime))
                {
                    switch (result.Relation)
                    {
                        // 衍生、主线故事
                        case SubjectRelation.Sequel:
                        case SubjectRelation.Prequel:
                            queue.Enqueue(result.Id);
                            break;

                        // 无更多关联条目，直接添加进列表
                        case SubjectRelation.Extra:
                        case SubjectRelation.Summary:
                            allSubjectIds.Add(result.Id);
                            break;
                        default:
                            break;
                    }
                }
                requestCount++;
            }

        }
        return allSubjectIds.ToList();
    }

    /// <summary>
    /// 获取此条目的所有前传动画条目
    /// 注：包括本条目
    /// </summary>
    public async Task<List<int>> GetPrequelChainSubjectIds(int subjectId, CancellationToken token)
    {
        var chain = new List<int>();
        HashSet<int> allSubjectIds = new HashSet<int>();
        var queue = new Queue<int>();
        queue.Enqueue(subjectId);

        int requestCount = 0;
        int maxRequestCount = 1024; // 最多请求数


        while (queue.Count > 0 && requestCount < maxRequestCount)
        {
            var currentSeriesId = queue.Dequeue();
            // 将 id 添加进集合
            if (allSubjectIds.Add(currentSeriesId))
            {
                chain.Add(currentSeriesId);
                // 获取关联条目
                var results = await GetRelatedSubjects(currentSeriesId, token);
                if (results is null)
                    continue;

                // 遍历条目，判断关系，仅处理动画
                // 不同世界观、不同演绎……等视作单独系列，故未作判断
                foreach (var result in results.Where(r => r.Type == SubjectType.Anime))
                {
                    switch (result.Relation)
                    {
                        // 主线故事
                        case SubjectRelation.Prequel:
                            queue.Enqueue(result.Id);
                            break;

                        default:
                            break;
                    }
                }
                requestCount++;
            }

        }
        chain.Reverse();
        return chain;
    }

    public async Task<IEnumerable<PersonInfo>> GetSubjectCharacters(int id, CancellationToken token)
    {
        if (id <= 0) return [];

        IEnumerable<RelatedCharacter>? characters = null;
        if (UseArchive && ArchiveStore is { } archiveData)
        {
            characters = await archiveData.SubjectCharacterRelation.Get(id, token);
            if (characters == null && ArchiveOnly) return [];
        }
        characters ??= await Get<IEnumerable<RelatedCharacter>>($"{BaseUrl}/v0/subjects/{id}/characters", token);

        var selected = characters?
            .Where(c => c.Relation is "主角" or "配角")
            .ToList() ?? [];

        if (selected.Count > 0)
        {
            Dictionary<int, string> legacyNames = ArchiveOnly
                ? []
                : await GetLegacyPeopleChineseNames(id, token);

            foreach (var character in selected)
            {
                if (legacyNames.TryGetValue(character.Id, out var legacyName))
                {
                    character.ChineseNameRaw = legacyName;
                }
                else if (!ArchiveOnly && character.ChineseName == null)
                {
                    try
                    {
                        var detail = await GetCharacter(character.Id, token);
                        if (detail != null)
                        {
                            character.ChineseNameRaw ??= detail.ChineseNameRaw;
                            character.ChineseNameAlt ??= detail.ChineseNameAlt;
                            character.InfoBox ??= detail.InfoBox;
                        }
                    }
                    catch (Exception) when (!token.IsCancellationRequested)
                    {
                        // 单个角色详情失败不影响其它角色。
                    }
                }

                var actor = character.Actors?.FirstOrDefault();
                if (actor == null) continue;
                try
                {
                    var person = await GetPerson(actor.Id, token);
                    var personName = person?.ChineseName;
                    if (!string.IsNullOrWhiteSpace(personName))
                        actor.Name = personName;
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    // 单个人物详情失败时保留原声优名。
                }
            }
        }

        return selected
            .OrderBy(c => c.Relation switch
            {
                "主角" => 0,
                "配角" => 1,
                "客串" => 2,
                _ => 3
            })
            .SelectMany(character => character.ToPersonInfos())
            .Select(NormalizePersonImage) ?? [];
    }

    private async Task<Dictionary<int, string>> GetLegacyPeopleChineseNames(int subjectId, CancellationToken token)
    {
        var result = new Dictionary<int, string>();
        try
        {
            var subject = await Get<LegacySubject>($"{BaseUrl}/subject/{subjectId}?responseGroup=large", token);
            foreach (var entry in (subject?.Characters ?? []).Concat(subject?.Staff ?? []))
            {
                if (entry.Id <= 0 || string.IsNullOrWhiteSpace(entry.NameCn)) continue;
                result[entry.Id] = WebUtility.HtmlDecode(entry.NameCn).Trim();
            }
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // legacy 接口失败时，角色中文名由 v0 角色详情兜底。
        }
        return result;
    }

    public async Task<RelatedCharacter?> GetCharacter(int id, CancellationToken token)
    {
        if (id <= 0) return null;
        return await Get<RelatedCharacter>($"{BaseUrl}/v0/characters/{id}", token);
    }

    public async Task<IEnumerable<RelatedPerson>?> GetSubjectPersons(int id, CancellationToken token)
    {
        if (id <= 0) return null;
        if (UseArchive && ArchiveStore is { } archiveData)
        {
            var archived = await archiveData.SubjectPersonRelation.Get(id, token);
            if (archived.Any()) return archived;
            if (ArchiveOnly) return [];
        }
        return await Get<IEnumerable<RelatedPerson>>($"{BaseUrl}/v0/subjects/{id}/persons", token);
    }

    public async Task<IEnumerable<PersonInfo>> GetSubjectPersonInfos(int id, CancellationToken token)
    {
        if (id <= 0) return [];
        var persons = await GetSubjectPersons(id, token);
        return (persons ?? [])
            .Select(person => person.ToPersonInfo())
            .OfType<PersonInfo>()
            .Select(NormalizePersonImage);
    }

    private static PersonInfo NormalizePersonImage(PersonInfo info)
    {
        // 在线时把人物图片 URL 交给 Emby 核心下载（核心走进程级代理）；
        // 离线优先/仅离线模式下离线库不含头像，ImageUrl 为空，由插件的 PersonImageProvider 在线补图。
        info.ImageUrl = ImageUrlNormalizer.Normalize(info.ImageUrl);
        return info;
    }

    public async Task<Episode?> GetEpisode(int id, CancellationToken token)
    {
        if (id <= 0) return null;
        if (UseArchive && ArchiveStore is { } archiveData)
        {
            var archived = await archiveData.Episode.FindById(id, token);
            if (archived != null)
            {
                var days = Plugin.Instance?.Configuration?.DaysBeforeUsingArchiveData ?? 14;
                var recent = ArchiveMode == ArchiveUsageMode.PreferArchive && days > 0
                    && DateTime.TryParse(archived.AirDate, out var airDate)
                    && airDate >= DateTime.Now.AddDays(-days);
                if (!recent)
                {
                    if (PluginLog.Enabled) PluginLog.Write("离线库", $"命中剧集 #{id}");
                    return archived.ToEpisode();
                }
                if (PluginLog.Enabled) PluginLog.Write("离线库", $"剧集 #{id} 属于最近 {days} 天更新 → 走在线");
            }
            else if (PluginLog.Enabled)
            {
                PluginLog.Write("离线库", $"未命中剧集 #{id}{(ArchiveOnly ? "（仅离线）" : " → 走在线")}", !ArchiveOnly);
            }
            if (ArchiveOnly) return null;
        }
        return await Get<Episode>($"{BaseUrl}/v0/episodes/{id}", token);
    }

    public async Task<PersonDetail?> GetPerson(int id, CancellationToken token)
    {
        if (id <= 0) return null;
        if (UseArchive && ArchiveStore is { } archiveData)
        {
            var archived = await archiveData.Person.FindById(id, token);
            if (archived != null)
            {
                if (PluginLog.Enabled) PluginLog.Write("离线库", $"命中人物 #{id}");
                return archived.ToPersonDetail();
            }
            if (ArchiveOnly)
            {
                if (PluginLog.Enabled) PluginLog.Write("离线库", $"未命中人物 #{id}（仅离线）", false);
                return null;
            }
            if (PluginLog.Enabled) PluginLog.Write("离线库", $"未命中人物 #{id} → 走在线");
        }
        return await Get<PersonDetail>($"{BaseUrl}/v0/persons/{id}", token);
    }

    public Task<string?> GetPersonImage(int id, CancellationToken token)
    {
        return GetPersonImage(id, "large", token);
    }

    public async Task<string?> GetPersonImage(int id, string type, CancellationToken token)
    {
        var person = await Get<PersonDetail>($"{BaseUrl}/v0/persons/{id}", token);
        return person?.DefaultImage;
    }

    public async Task<string?> GetCharacterImage(int id, CancellationToken token)
    {
        var character = await GetCharacter(id, token);
        return character?.DefaultImage;
    }

    public async Task<IEnumerable<Person>?> SearchPerson(string keyword, CancellationToken token)
    {
        var searchResult = await Post<DataList<Person>>($"{BaseUrl}/v0/search/persons", new JsonContent(new SearchParams { Keyword = keyword}), token);
        return searchResult?.Data;
    }

    public async Task<User?> GetAccountInfo(string accessToken, CancellationToken token)
    {
        return await Get<User>($"{BaseUrl}/v0/me", accessToken, token);
    }

    public async Task<DataList<EpisodeCollectionInfo>?> GetEpisodeCollectionInfo(string accessToken, int subjectId, int episodeType, CancellationToken token)
    {
        return await Get<DataList<EpisodeCollectionInfo>>($"{BaseUrl}/v0/users/-/collections/{subjectId}/episodes?episode_type={episodeType}", accessToken, token, false);
    }

    public async Task UpdateCollectionStatus(string accessToken, int subjectId, CollectionType type, CancellationToken token, bool isPrivate = false)
    {
        await Post($"{BaseUrl}/v0/users/-/collections/{subjectId}", new JsonContent(new CollectionStatus { Type = type, Private = isPrivate ? true : null }), accessToken, token);
    }

    public async Task<EpisodeCollectionInfo?> GetEpisodeStatus(string accessToken, int episodeId, CancellationToken token)
    {
        return await Get<EpisodeCollectionInfo>($"{BaseUrl}/v0/users/-/collections/-/episodes/{episodeId}", accessToken, token, false);
    }

    public async Task UpdateEpisodeStatus(string accessToken, int episodeId, EpisodeCollectionType status, CancellationToken token)
    {
        var options = new HttpRequestOptions
        {
            Url = $"{BaseUrl}/v0/users/-/collections/-/episodes/{episodeId}",
            RequestHttpContent = new JsonContent(new EpisodeCollectionInfo { Type = status }),
            RequestHeaders = { { "Authorization", "Bearer " + accessToken } },
            ThrowOnErrorResponse = false
        };
        await Send("PUT", options, token);
    }
}
