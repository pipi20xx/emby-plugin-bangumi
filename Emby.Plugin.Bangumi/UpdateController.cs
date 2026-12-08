using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Services;

namespace Jellyfin.Plugin.Bangumi;

[Route("/Bangumi/Update/Check", "GET")]
public class UpdateCheckRequest : IReturnVoid
{
    /// <summary>是否联网检查远程版本（false 时只返回当前版本）。</summary>
    public bool remote { get; set; } = true;
}

[Route("/Bangumi/Update/Apply", "POST")]
public class UpdateApplyRequest : IReturnVoid
{
}

/// <summary>
/// 插件在线更新。
///
/// 版本来源（依次/多源取最高版本，避免单个 CDN 缓存旧的 version.json）：
/// 1. jsDelivr、raw.githack、raw.githubusercontent 上的仓库根目录 version.json；
/// 2. 回退到 GitHub API 的 releases 目录（可用配置里的 GitHub Token 提高限额）。
/// 下载 DLL 也按 jsDelivr -> githack -> raw 顺序尝试，取第一个有效的 DLL。
/// 结果手动写 JSON，避免空响应体。
/// </summary>
[Unauthenticated]
public class UpdateController(ILogger log) : IService, IRequiresRequest
{
    private const string Repo = "pipi20xx/emby-plugin-bangumi";
    private const string Branch = "main";
    private const string DllName = "Emby.Plugin.Bangumi.dll";

    public IRequest Request { get; set; } = null!;

    public async Task Get(UpdateCheckRequest request)
    {
        var current = GetCurrentVersion();
        string? latestVersion = null;
        string? downloadUrl = null;
        var hasUpdate = false;
        string? error = null;

        if (request.remote)
        {
            try
            {
                var (latest, dllPath) = await GetLatestVersion();
                if (latest is null || string.IsNullOrEmpty(dllPath))
                {
                    error = "无法获取远程版本（网络或代理不可用）";
                }
                else
                {
                    latestVersion = latest.ToString();
                    downloadUrl = RawBases()[0] + dllPath;
                    hasUpdate = latest > current;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                log.Error($"Bangumi 检查更新失败: {ex.Message}");
            }
        }

        await WriteJson(new
        {
            CurrentVersion = current.ToString(),
            LatestVersion = latestVersion,
            HasUpdate = hasUpdate,
            DownloadUrl = downloadUrl,
            Error = error
        });
    }

    public async Task Post(UpdateApplyRequest request)
    {
        bool success = false;
        string message;
        string? version = null;
        try
        {
            var current = GetCurrentVersion();
            var (latest, dllPath) = await GetLatestVersion();
            if (latest is null || string.IsNullOrEmpty(dllPath))
            {
                message = "无法获取远程版本（网络或代理不可用）";
            }
            else if (latest <= current)
            {
                message = $"已是最新版本 {current}";
            }
            else
            {
                var bytes = await TryDownloadDll(dllPath);
                if (bytes is null)
                {
                    message = "下载失败：无法从任何源获取到有效 DLL（可能被网络代理拦截）";
                }
                else
                {
                    var target = ResolvePluginDllPath();
                    if (string.IsNullOrEmpty(target))
                    {
                        message = "无法定位当前插件 DLL 路径";
                    }
                    else
                    {
                        var dir = Path.GetDirectoryName(target)!;
                        var temp = Path.Combine(dir, DllName + ".new");
                        await File.WriteAllBytesAsync(temp, bytes);
                        try
                        {
                            File.Copy(target, target + ".bak", true);
                        }
                        catch
                        {
                            // 备份失败不阻断
                        }

                        File.Move(temp, target, true);
                        log.Info($"Bangumi 插件已更新到 {latest}，等待重启 Emby 生效。");
                        success = true;
                        version = latest.ToString();
                        message = "已下载并替换插件，请重启 Emby 生效";
                    }
                }
            }
        }
        catch (Exception ex)
        {
            message = ex.Message;
            log.Error($"Bangumi 应用更新失败: {ex.Message}");
        }

        await WriteJson(new { Success = success, Message = message, Version = version });
    }

    private async Task WriteJson(object body)
    {
        var response = Request.Response;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body);
        response.StatusCode = (int)HttpStatusCode.OK;
        response.ContentType = "application/json; charset=utf-8";
        await response.OutputWriter.WriteAsync(bytes);
        await response.CompleteAsync();
    }

    private static Version GetCurrentVersion()
    {
        return Plugin.Instance?.Version ?? new Version(0, 0, 0, 0);
    }

    /// <summary>
    /// 定位当前插件 DLL 的实际文件路径。Emby 常把插件 DLL 读入内存加载，Assembly.Location 可能为空，
    /// 因此优先用插件目录 IApplicationPaths.PluginsPath 拼接文件名。
    /// </summary>
    private static string? ResolvePluginDllPath()
    {
        var pluginsPath = Plugin.PluginsPath;
        if (!string.IsNullOrEmpty(pluginsPath))
        {
            var candidate = Path.Combine(pluginsPath, DllName);
            if (File.Exists(candidate))
                return candidate;
        }

        try
        {
            var location = Plugin.Instance?.GetType().Assembly.Location;
            if (!string.IsNullOrEmpty(location) && File.Exists(location))
                return location;
        }
        catch
        {
            // 忽略
        }

        return null;
    }

    /// <summary>可用的 raw 文件源（按优先级）。</summary>
    private static List<string> RawBases()
    {
        return
        [
            $"https://cdn.jsdelivr.net/gh/{Repo}@{Branch}/",
            $"https://raw.githack.com/{Repo}/{Branch}/",
            $"https://raw.githubusercontent.com/{Repo}/{Branch}/"
        ];
    }

    /// <summary>
    /// 读取各源的 version.json，取版本号最高的一个，返回 (版本, DLL 相对路径)。
    /// </summary>
    private static async Task<(Version? Version, string? DllPath)> GetLatestVersion()
    {
        Version? best = null;
        string? bestDll = null;

        foreach (var baseUrl in RawBases())
        {
            try
            {
                using var client = CreateUpdateHttpClient(TimeSpan.FromSeconds(20));
                var json = await client.GetStringAsync(baseUrl + "version.json");
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                var verStr = root.TryGetProperty("version", out var vEl) ? vEl.GetString() : null;
                var dllPath = root.TryGetProperty("dll", out var dEl) ? dEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(verStr) || !Version.TryParse(verStr, out var ver))
                    continue;
                dllPath = string.IsNullOrWhiteSpace(dllPath) ? $"releases/{verStr}/{DllName}" : dllPath;
                if (best is null || ver > best)
                {
                    best = ver;
                    bestDll = dllPath;
                }
            }
            catch
            {
                // 该源不可用/缓存异常，继续下一个
            }
        }

        if (best is not null)
            return (best, bestDll);

        // 回退：GitHub API 列出 releases 目录
        try
        {
            using var client = CreateUpdateHttpClient(TimeSpan.FromSeconds(30));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            var token = Plugin.Instance?.Configuration?.GithubToken;
            if (!string.IsNullOrWhiteSpace(token))
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());

            var apiJson = await client.GetStringAsync($"https://api.github.com/repos/{Repo}/contents/releases?ref={Branch}");
            using var apiDoc = JsonDocument.Parse(apiJson);
            if (apiDoc.RootElement.ValueKind != JsonValueKind.Array)
                return (null, null);

            Version? apiBest = null;
            string? apiBestName = null;
            foreach (var item in apiDoc.RootElement.EnumerateArray())
            {
                if (item.TryGetProperty("type", out var typeEl) && typeEl.GetString() != "dir")
                    continue;
                if (!item.TryGetProperty("name", out var nameEl))
                    continue;
                var name = nameEl.GetString();
                if (string.IsNullOrEmpty(name) || !Version.TryParse(name, out var ver))
                    continue;
                if (apiBest is null || ver > apiBest)
                {
                    apiBest = ver;
                    apiBestName = name;
                }
            }

            return apiBest is null || string.IsNullOrEmpty(apiBestName)
                ? (null, null)
                : (apiBest, $"releases/{apiBestName}/{DllName}");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"获取远程版本失败：{ex.Message}", ex);
        }
    }

    /// <summary>
    /// 按 jsDelivr -> githack -> raw 顺序下载 DLL，返回第一个 MZ 头有效的字节。
    /// </summary>
    private static async Task<byte[]?> TryDownloadDll(string dllPath)
    {
        foreach (var baseUrl in RawBases())
        {
            try
            {
                using var client = CreateUpdateHttpClient(TimeSpan.FromMinutes(5));
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
                var token = Plugin.Instance?.Configuration?.GithubToken;
                if (!string.IsNullOrWhiteSpace(token))
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());

                var bytes = await client.GetByteArrayAsync(baseUrl + dllPath);
                if (bytes.Length >= 1024 && bytes[0] == 0x4D && bytes[1] == 0x5A)
                    return bytes;
            }
            catch
            {
                // 该源不可用，继续下一个
            }
        }

        return null;
    }

    /// <summary>
    /// 更新专用 HttpClient：优先用插件配置的 HTTP 代理；未配置时回落到系统/环境代理。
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
}
