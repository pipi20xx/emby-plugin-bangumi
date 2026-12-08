using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Services;

namespace Jellyfin.Plugin.Bangumi;

[Route("/Bangumi/Update/Info", "GET")]
public class UpdateInfoRequest : IReturn<UpdateInfoResult>
{
}

public class UpdateInfoResult
{
    public string CurrentVersion { get; set; } = "";
}

[Route("/Bangumi/Update/Check", "GET")]
public class UpdateCheckRequest : IReturn<UpdateCheckResult>
{
}

public class UpdateCheckResult
{
    public string CurrentVersion { get; set; } = "";
    public string? LatestVersion { get; set; }
    public bool HasUpdate { get; set; }
    public string? DownloadUrl { get; set; }
    public string? Error { get; set; }
}

[Route("/Bangumi/Update/Apply", "POST")]
public class UpdateApplyRequest : IReturn<UpdateApplyResult>
{
}

public class UpdateApplyResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public string? Version { get; set; }
}

/// <summary>
/// 插件在线更新：从 GitHub 仓库 pipi20xx/emby-plugin-bangumi 的 releases/&lt;版本&gt;/ 目录读取最新版本，
/// 并下载对应的 Emby.Plugin.Bangumi.dll 替换当前插件文件（替换后需重启 Emby 生效）。
/// 所有网络请求都走插件自己的 HttpClient（受 ProxyServerUrl 影响）。
/// </summary>
[Unauthenticated]
public class UpdateController(ILogger log, ISessionContext sessionContext) : IService, IRequiresRequest
{
    private const string Repo = "pipi20xx/emby-plugin-bangumi";
    private const string Branch = "main";
    private const string DllName = "Emby.Plugin.Bangumi.dll";

    public IRequest Request { get; set; } = null!;

    public UpdateInfoResult Get(UpdateInfoRequest request)
    {
        return new UpdateInfoResult { CurrentVersion = GetCurrentVersion().ToString() };
    }

    public async Task<UpdateCheckResult> Get(UpdateCheckRequest request)
    {
        var current = GetCurrentVersion();
        var result = new UpdateCheckResult { CurrentVersion = current.ToString() };
        try
        {
            var (latest, latestName) = await GetLatestVersion();
            if (latest is null || string.IsNullOrEmpty(latestName))
            {
                result.Error = "无法获取远程版本（网络或代理不可用）";
                return result;
            }

            result.LatestVersion = latestName;
            result.HasUpdate = latest > current;
            result.DownloadUrl = BuildDownloadUrl(latestName);
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
            log.Error($"Bangumi 检查更新失败: {ex.Message}");
        }

        return result;
    }

    public async Task<UpdateApplyResult> Post(UpdateApplyRequest request)
    {
        // 要求有有效的 Emby 会话（配置页会带凭据），避免匿名触发替换插件。
        _ = sessionContext.GetUser(Request) ?? throw new ResourceNotFoundException();

        try
        {
            var current = GetCurrentVersion();
            var (latest, latestName) = await GetLatestVersion();
            if (latest is null || string.IsNullOrEmpty(latestName))
                return new UpdateApplyResult { Success = false, Message = "无法获取远程版本（网络或代理不可用）" };

            if (latest <= current)
                return new UpdateApplyResult { Success = false, Message = $"已是最新版本 {current}" };

            var downloadUrl = BuildDownloadUrl(latestName);
            byte[] bytes;
            using (var client = CreateUpdateHttpClient(TimeSpan.FromMinutes(5)))
            {
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
                bytes = await client.GetByteArrayAsync(downloadUrl);
            }

            if (bytes.Length < 1024 || bytes[0] != 0x4D || bytes[1] != 0x5A)
                return new UpdateApplyResult { Success = false, Message = "下载内容不是有效的 DLL（可能被网络代理拦截）" };

            var target = Plugin.Instance?.GetType().Assembly.Location;
            if (string.IsNullOrEmpty(target) || !File.Exists(target))
                return new UpdateApplyResult { Success = false, Message = "无法定位当前插件 DLL 路径" };

            var dir = Path.GetDirectoryName(target)!;
            var temp = Path.Combine(dir, DllName + ".new");
            await File.WriteAllBytesAsync(temp, bytes);

            try
            {
                File.Copy(target, target + ".bak", true);
            }
            catch
            {
                // 备份失败不阻断更新
            }

            // 用 rename 覆盖（Linux 上可在占用时替换，重启后加载新文件）
            File.Move(temp, target, true);

            log.Info($"Bangumi 插件已更新到 {latestName}，等待重启 Emby 生效。");
            return new UpdateApplyResult
            {
                Success = true,
                Version = latestName,
                Message = "已下载并替换插件，请重启 Emby 生效"
            };
        }
        catch (Exception ex)
        {
            log.Error($"Bangumi 应用更新失败: {ex.Message}");
            return new UpdateApplyResult { Success = false, Message = ex.Message };
        }
    }

    private static Version GetCurrentVersion()
    {
        return Plugin.Instance?.Version ?? new Version(0, 0, 0, 0);
    }

    private static string BuildDownloadUrl(string versionName)
    {
        return $"https://raw.githubusercontent.com/{Repo}/{Branch}/releases/{versionName}/{DllName}";
    }

    /// <summary>
    /// 更新专用 HttpClient：优先用插件配置的 HTTP 代理；未配置代理时回落到系统/环境代理（默认 UseProxy）。
    /// </summary>
    private static HttpClient CreateUpdateHttpClient(TimeSpan timeout)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = true };
        var proxyUrl = Plugin.Instance?.Configuration?.ProxyServerUrl;
        if (!string.IsNullOrWhiteSpace(proxyUrl) && Uri.TryCreate(proxyUrl, UriKind.Absolute, out var proxyUri))
        {
            handler.UseProxy = true;
            handler.Proxy = new WebProxy(proxyUri);
        }

        var client = new HttpClient(handler, true) { Timeout = timeout };
        var version = Plugin.Instance?.Version?.ToString() ?? "0.0.0.0";
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Emby.Plugin.Bangumi", version));
        return client;
    }

    /// <summary>
    /// 读取 GitHub 仓库 releases 目录，返回最新的版本号（按版本比较）及其目录名。
    /// </summary>
    private static async Task<(Version? Version, string? Name)> GetLatestVersion()
    {
        using var client = CreateUpdateHttpClient(TimeSpan.FromSeconds(40));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        var apiUrl = $"https://api.github.com/repos/{Repo}/contents/releases?ref={Branch}";
        var json = await client.GetStringAsync(apiUrl);

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return (null, null);

        Version? best = null;
        string? bestName = null;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.TryGetProperty("type", out var typeEl) && typeEl.GetString() != "dir")
                continue;
            if (!item.TryGetProperty("name", out var nameEl))
                continue;
            var name = nameEl.GetString();
            if (string.IsNullOrEmpty(name))
                continue;
            if (!Version.TryParse(name, out var ver))
                continue;
            if (best is null || ver > best)
            {
                best = ver;
                bestName = name;
            }
        }

        return (best, bestName);
    }
}
