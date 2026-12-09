using MediaBrowser.Model.Plugins;

namespace Emby.Plugin.Bangumi.Configuration;

public enum TranslationPreferenceType
{
    Original,
    Chinese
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
}
