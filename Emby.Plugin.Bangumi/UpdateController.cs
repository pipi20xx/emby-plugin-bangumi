using System;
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
/// 插件在线更新：读 GitHub 仓库 pipi20xx/emby-plugin-bangumi 的 releases/&lt;版本&gt;/ 目录取最新版本，
/// 下载对应 DLL 覆盖当前插件文件（重启 Emby 生效）。网络请求走插件自己的 HttpClient（受 ProxyServerUrl 影响）。
///
/// 注意：这里手动把结果 JSON 写进 <see cref="IRequest.Response"/>，不依赖 ServiceStack 对自定义返回类型的序列化，
/// 避免出现“空响应体 / Unexpected end of JSON input”的问题。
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
        string? latestName = null;
        var hasUpdate = false;
        string? downloadUrl = null;
        string? error = null;

        if (request.remote)
        {
            try
            {
                var (latest, name) = await GetLatestVersion();
                if (latest is null || string.IsNullOrEmpty(name))
                {
                    error = "无法获取远程版本（网络或代理不可用）";
                }
                else
                {
                    latestName = name;
                    hasUpdate = latest > current;
                    downloadUrl = BuildDownloadUrl(name);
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
            LatestVersion = latestName,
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
            var (latest, latestName) = await GetLatestVersion();
            if (latest is null || string.IsNullOrEmpty(latestName))
            {
                message = "无法获取远程版本（网络或代理不可用）";
            }
            else if (latest <= current)
            {
                message = $"已是最新版本 {current}";
            }
            else
            {
                var downloadUrl = BuildDownloadUrl(latestName);
                byte[] bytes;
                using (var client = CreateUpdateHttpClient(TimeSpan.FromMinutes(5)))
                {
                    client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
                    bytes = await client.GetByteArrayAsync(downloadUrl);
                }

                if (bytes.Length < 1024 || bytes[0] != 0x4D || bytes[1] != 0x5A)
                {
                    message = "下载内容不是有效的 DLL（可能被网络代理拦截）";
                }
                else
                {
                    var target = Plugin.Instance?.GetType().Assembly.Location;
                    if (string.IsNullOrEmpty(target) || !File.Exists(target))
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
                        log.Info($"Bangumi 插件已更新到 {latestName}，等待重启 Emby 生效。");
                        success = true;
                        version = latestName;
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

    private static string BuildDownloadUrl(string versionName)
    {
        return $"https://raw.githubusercontent.com/{Repo}/{Branch}/releases/{versionName}/{DllName}";
    }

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
            if (string.IsNullOrEmpty(name) || !Version.TryParse(name, out var ver))
                continue;
            if (best is null || ver > best)
            {
                best = ver;
                bestName = name;
            }
        }

        return (best, bestName);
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
