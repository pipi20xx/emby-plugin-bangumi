using MediaBrowser.Model.Plugins;

namespace Emby.Plugin.Bangumi.Configuration;

public enum TranslationPreferenceType
{
    Original,
    Chinese
}

public enum ArchiveUsageMode
{
    /// <summary>仅在线（默认，等同未启用离线库）。</summary>
    Off = 0,

    /// <summary>离线优先、在线兜底。</summary>
    PreferArchive = 1,

    /// <summary>仅离线，不请求在线 API（缺失返回空）。</summary>
    ArchiveOnly = 2
}

public class PluginConfiguration : BasePluginConfiguration
{
    public TranslationPreferenceType TranslationPreference { get; set; } = TranslationPreferenceType.Chinese;

    public TranslationPreferenceType PersonTranslationPreference { get; set; } = TranslationPreferenceType.Original;

    public int RequestTimeout { get; set; } = 5000;

    public string BaseServerUrl { get; set; } = "https://api.bgm.tv";

    public bool IgnoreSslErrors { get; set; } = false;

    public string BaseWebsiteUrl { get; set; } = "https://bgm.tv";

    public bool ReportPlaybackStatusToBangumi { get; set; } = true;

    public bool SkipNSFWPlaybackReport { get; set; } = true;

    public bool ReportManualStatusChangeToBangumi { get; set; } = false;

    public bool TrustExistedBangumiId { get; set; } = false;

    public bool UseBangumiSeasonTitle { get; set; } = true;

    public bool PreferAnimeSearch { get; set; } = true;

    public int SeasonGuessMaxSearchCount { get; set; } = 2;

    public bool UseTestingSearchApi { get; set; }

    public int RatingUpdateMinInterval { get; set; } = 14;

    /// <summary>
    /// 是否启用 Bangumi API 响应内存缓存。进程内、按 URL 缓存，用于减少同一轮刮削中的重复请求。
    /// </summary>
    public bool EnableApiCache { get; set; } = true;

    /// <summary>
    /// API 缓存有效期（秒）。小于等于 0 表示不缓存。默认 60 秒。
    /// </summary>
    public int ApiCacheTtlSeconds { get; set; } = 60;

    public string? ProxyServerUrl { get; set; }

    /// <summary>
    /// 图片反代地址。图片由 Emby 核心直接下载，内置 HTTP 代理覆盖不到；填写后会把封面图片域名
    /// （lain.bgm.tv 等）替换成该地址（需保持 /pic/... 等路径可用于反代）。留空则使用原始地址。
    /// </summary>
    public string? ImageProxyUrl { get; set; }

    /// <summary>
    /// 可选的 GitHub Token（仅用于在线更新回退到 GitHub API 时提高速率限额）。
    /// 正常情况下更新优先读取仓库 version.json，不受限流，无需填写。
    /// </summary>
    public string? GithubToken { get; set; }

    /// <summary>
    /// 离线数据库使用模式：Off（仅在线）/ PreferArchive（离线优先、在线兜底）/ ArchiveOnly（仅离线）。
    /// </summary>
    public ArchiveUsageMode ArchiveUsageMode { get; set; } = ArchiveUsageMode.Off;

    /// <summary>
    /// 仅 PreferArchive 生效：最近 N 天的剧集仍走在线，避免新番数据滞后。小于等于 0 表示不按新鲜度跳过。
    /// </summary>
    public int DaysBeforeUsingArchiveData { get; set; } = 14;

    /// <summary>
    /// 离线库更新后是否提示刷新评分（复用现有“更新番剧评分”任务）。
    /// </summary>
    public bool RefreshRatingWhenArchiveUpdate { get; set; } = false;

    /// <summary>
    /// 是否每 14 天自动更新离线数据库。默认关闭；开启后由「离线数据库更新」定时任务执行。
    /// </summary>
    public bool AutoUpdateArchive { get; set; } = false;

    /// <summary>
    /// 离线库下载线程数（分段多线程）。1 表示单线程；默认 4，建议 2-8。
    /// </summary>
    public int ArchiveDownloadThreads { get; set; } = 4;

    /// <summary>
    /// 是否开启操作日志（记录外部 API 访问、代理使用、授权/离线库/更新等操作）。默认关闭。
    /// 日志仅保存在内存中（最多 1000 条），重启 Emby 后清空。
    /// </summary>
    public bool EnableActionLog { get; set; } = false;

    /// <summary>
    /// 演员/人物头像改由插件下载（实验）：不再把 PersonInfo.ImageUrl 交给 Emby 核心，
    /// 而是依赖插件的 PersonImageProvider 在刷新人物时下载。默认关闭，保持 Emby 核心下载。
    /// </summary>
    public bool PersonImageDownloadByPlugin { get; set; } = false;
}
