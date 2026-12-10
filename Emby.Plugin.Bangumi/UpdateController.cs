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

namespace Emby.Plugin.Bangumi;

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
[Authenticated]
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
                var (latest, dllPath, sha) = await GetLatestVersion();
                if (latest is null || string.IsNullOrEmpty(dllPath))
                {
                    error = "无法获取远程版本（网络或代理不可用）";
                }
                else
                {
                    latestVersion = latest.ToString();
                    downloadUrl = RawBasesFor(sha)[0] + dllPath;
                    hasUpdate = latest > current;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                log.Error($"Bangumi 检查更新失败: {ex.Message}");
            }
        }

        if (request.remote)
            PluginLog.Write("插件更新",
                error == null ? $"检测更新：当前 {current}，最新 {latestVersion ?? "-"}" : $"检测更新失败：{error}",
                error == null);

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
            var (latest, dllPath, sha) = await GetLatestVersion();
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
                var bytes = await TryDownloadDll(dllPath, sha);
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
                        if (!VerifyDllVersion(temp, latest))
                        {
                            try
                            {
                                File.Delete(temp);
                            }
                            catch
                            {
                                // 忽略
                            }

                            message = $"下载的 DLL 版本与目标 {latest} 不一致，已取消替换（可能下载到了错误文件）";
                        }
                        else
                        {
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
        }
        catch (Exception ex)
        {
            message = ex.Message;
            log.Error($"Bangumi 应用更新失败: {ex.Message}");
        }

        PluginLog.Write("插件更新", message, success);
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
    /// 校验下载到的 DLL 的 FileVersion 是否等于目标版本，避免下到半包/错版本把插件替换坏。
    /// 无法读取版本信息时按通过处理（不阻断）。
    /// </summary>
    private static bool VerifyDllVersion(string path, Version? expected)
    {
        if (expected is null)
            return true;
        try
        {
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            if (Version.TryParse(info.FileVersion, out var actual))
                return actual == expected;
        }
        catch
        {
            // 忽略
        }

        return true;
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

    /// <summary>可用的 raw 文件源（分支版，用于读取 version.json）。</summary>
    private static List<string> RawBases()
    {
        return
        [
            $"https://raw.githubusercontent.com/{Repo}/{Branch}/",
            $"https://cdn.jsdelivr.net/gh/{Repo}@{Branch}/",
            $"https://raw.githack.com/{Repo}/{Branch}/"
        ];
    }

    /// <summary>
    /// 下载用 raw 源：优先用固定 commit sha —— 内容不可变，不会被 CDN 缓存命中旧文件。
    /// </summary>
    private static List<string> RawBasesFor(string? sha)
    {
        var reference = string.IsNullOrWhiteSpace(sha) ? Branch : sha!;
        return
        [
            $"https://raw.githubusercontent.com/{Repo}/{reference}/",
            $"https://cdn.jsdelivr.net/gh/{Repo}@{reference}/",
            $"https://raw.githack.com/{Repo}/{reference}/"
        ];
    }

    /// <summary>给 GitHub API 请求加 UA/Accept/Token，并禁用缓存。</summary>
    private static void ApplyGithubHeaders(HttpClient client)
    {
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true };
        var token = Plugin.Instance?.Configuration?.GithubToken;
        if (!string.IsNullOrWhiteSpace(token))
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
    }

    /// <summary>
    /// 取最新版本与 DLL 路径。
    /// 顺序：GitHub API（权威、不走 CDN 缓存）→ CDN version.json（带时间戳防缓存，仅作补充）。
    /// 旧实现只读 CDN version.json，且「有效的旧版本」会盖住 API 里的新版本，导致发布后长时间刷不到。
    /// </summary>
    private static async Task<(Version? Version, string? DllPath, string? Sha)> GetLatestVersion()
    {
        Version? best = null;
        string? bestDll = null;
        string? sha = null;

        // 1) 取 main 最新 commit sha（API 无 CDN 缓存；下载时用不可变地址）
        try
        {
            using var client = CreateUpdateHttpClient(TimeSpan.FromSeconds(20));
            ApplyGithubHeaders(client);
            var refJson = await client.GetStringAsync($"https://api.github.com/repos/{Repo}/git/ref/heads/{Branch}");
            using var refDoc = JsonDocument.Parse(refJson);
            if (refDoc.RootElement.TryGetProperty("object", out var objEl) &&
                objEl.TryGetProperty("sha", out var shaEl))
                sha = shaEl.GetString();
        }
        catch
        {
            // 忽略：拿不到 sha 时下载回退到分支地址
        }

        // 2) GitHub API 列出 releases 目录（权威、无 CDN 缓存）
        try
        {
            using var client = CreateUpdateHttpClient(TimeSpan.FromSeconds(30));
            ApplyGithubHeaders(client);
            var apiJson = await client.GetStringAsync($"https://api.github.com/repos/{Repo}/contents/releases?ref={Branch}");
            using var apiDoc = JsonDocument.Parse(apiJson);
            if (apiDoc.RootElement.ValueKind == JsonValueKind.Array)
            {
                string? bestName = null;
                foreach (var item in apiDoc.RootElement.EnumerateArray())
                {
                    if (item.TryGetProperty("type", out var typeEl) && typeEl.GetString() != "dir")
                        continue;
                    var name = item.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                    if (string.IsNullOrEmpty(name) || !Version.TryParse(name, out var ver))
                        continue;
                    if (best is null || ver > best)
                    {
                        best = ver;
                        bestName = name;
                    }
                }

                if (!string.IsNullOrEmpty(bestName))
                    bestDll = $"releases/{bestName}/{DllName}";
            }
        }
        catch
        {
            // 忽略：API 不可用时继续用 CDN
        }

        // 3) CDN version.json 作为补充（带时间戳，尽量避开缓存；只有更高版本才采用）
        foreach (var baseUrl in RawBases())
        {
            try
            {
                using var client = CreateUpdateHttpClient(TimeSpan.FromSeconds(15));
                client.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
                var json = await client.GetStringAsync(baseUrl + "version.json?t=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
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
                // 该源不可用，继续下一个
            }
        }

        return (best, bestDll, sha);
    }

    /// <summary>
    /// 按 raw -> jsDelivr -> githack 顺序下载 DLL（使用 commit sha 保证内容正确），返回第一个 MZ 头有效的字节。
    /// </summary>
    private static async Task<byte[]?> TryDownloadDll(string dllPath, string? sha)
    {
        foreach (var baseUrl in RawBasesFor(sha))
        {
            try
            {
                using var client = CreateUpdateHttpClient(TimeSpan.FromMinutes(5));
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
                client.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true };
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
        var proxyUrl = Plugin.Instance?.Configuration?.ProxyServerUrl?.Trim().Trim('"');
        if (!string.IsNullOrWhiteSpace(proxyUrl) && !proxyUrl.Contains("://"))
            proxyUrl = "http://" + proxyUrl;
        if (!string.IsNullOrWhiteSpace(proxyUrl) && Uri.TryCreate(proxyUrl, UriKind.Absolute, out var proxyUri))
        {
            handler.UseProxy = true;
            handler.Proxy = new WebProxy(proxyUri) { BypassProxyOnLocal = false };
        }

        var client = new HttpClient(handler, true) { Timeout = timeout };
        var version = Plugin.Instance?.Version?.ToString() ?? "0.0.0.0";
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Emby.Plugin.Bangumi", version));
        return client;
    }
}
