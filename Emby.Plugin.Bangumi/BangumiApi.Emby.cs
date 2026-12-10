using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugin.Bangumi.Archive;
using Emby.Plugin.Bangumi.Configuration;
using Emby.Plugin.Bangumi.OAuth;
using MediaBrowser.Common.Net;
using HttpRequestOptions = MediaBrowser.Common.Net.HttpRequestOptions;

namespace Emby.Plugin.Bangumi;

public partial class BangumiApi(OAuthStore store)
{
    private static PluginConfiguration Configuration => Plugin.Instance!.Configuration;

    // ---- 离线数据库使用模式 ----
    private static ArchiveUsageMode ArchiveMode => Plugin.Instance?.Configuration?.ArchiveUsageMode ?? ArchiveUsageMode.Off;
    private static bool UseArchive => ArchiveMode != ArchiveUsageMode.Off;
    private static bool ArchiveOnly => ArchiveMode == ArchiveUsageMode.ArchiveOnly;
    private static ArchiveData? ArchiveStore => Plugin.Archive;

    // Bangumi API 响应缓存：进程内、按 URL+token 存原始 JSON，减少同一轮刮削中的重复请求。
    private static readonly ConcurrentDictionary<string, CacheEntry> ResponseCache = new();
    private const int MaxResponseCacheEntries = 4096;

    private readonly record struct CacheEntry(string Json, DateTime ExpiresAt);

    /// <summary>清空 API 响应缓存（需要强制拉取最新数据时调用）。</summary>
    internal static void ClearResponseCache() => ResponseCache.Clear();

    /// <summary>
    /// 返回插件自带的 HTTP 客户端，配置了 <c>ProxyServerUrl</c> 时所有请求（API、OAuth、图片）都会走该代理。
    /// </summary>
    public HttpClient GetHttpClient()
    {
        return CreateHttpClient();
    }

    /// <summary>
    /// 下载大文件（如离线库 zip），带进度回调；超时时间放宽到 10 分钟，并复用插件代理配置。
    /// </summary>
    public async Task<MemoryStream> FetchStream(string url, IProgress<double>? progress, CancellationToken token)
    {
        using var client = CreateHttpClient();
        client.Timeout = TimeSpan.FromMinutes(10);
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? -1L;
        var memory = new MemoryStream();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[81920];
        long read = 0;
        int count;
        while ((count = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token)) > 0)
        {
            await memory.WriteAsync(buffer.AsMemory(0, count), token);
            read += count;
            if (total > 0)
                progress?.Report((double)read / total);
        }

        memory.Position = 0;
        return memory;
    }

    /// <summary>
    /// 下载大文件到磁盘（流式，避免整包占用内存），带进度回调；走插件代理。
    /// </summary>
    public async Task FetchToFile(string url, string filePath, IProgress<double>? progress, CancellationToken token)
    {
        using var client = CreateHttpClient();
        client.Timeout = TimeSpan.FromMinutes(30);
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? -1L;
        await using var source = await response.Content.ReadAsStreamAsync(token);
        await using var target = File.Create(filePath);
        var buffer = new byte[81920];
        long read = 0;
        int count;
        while ((count = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), token)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, count), token);
            read += count;
            if (total > 0)
                progress?.Report((double)read / total);
        }

        await target.FlushAsync(token);
    }

    /// <summary>
    /// 多线程分段下载大文件（离线库 dump）。服务器支持 Range 且文件较大时按 threads 并发分段下载，
    /// 再合并为完整文件；不支持分段 / 文件较小时自动回退单线程。所有请求都走插件代理。
    /// </summary>
    public async Task FetchToFileParallel(string url, string filePath, int threads, IProgress<double>? progress, CancellationToken token)
    {
        threads = Math.Max(1, Math.Min(threads, 16));
        if (threads <= 1)
        {
            await FetchToFile(url, filePath, progress, token);
            return;
        }

        long total;
        bool supportsRange;
        using (var probeClient = CreateHttpClient())
        {
            probeClient.Timeout = TimeSpan.FromSeconds(60);
            using var probeRequest = new HttpRequestMessage(HttpMethod.Get, url);
            probeRequest.Headers.Range = new RangeHeaderValue(0, 0);
            using var probeResponse = await probeClient.SendAsync(probeRequest, HttpCompletionOption.ResponseHeadersRead, token);
            var contentRange = probeResponse.Content.Headers.ContentRange;
            supportsRange = contentRange?.Length is long;
            total = contentRange?.Length ?? probeResponse.Content.Headers.ContentLength ?? -1L;
        }

        // 太小或服务器不支持分段，直接单线程，避免无意义的并发开销。
        const long minParallelSize = 8L * 1024 * 1024;
        if (!supportsRange || total <= 0 || total < minParallelSize)
        {
            await FetchToFile(url, filePath, progress, token);
            return;
        }

        var chunk = (total + threads - 1) / threads;
        var parts = new List<(long Start, long End, string Path)>();
        for (var i = 0; i < threads; i++)
        {
            var start = i * chunk;
            if (start >= total)
                break;
            var end = Math.Min(total - 1, start + chunk - 1);
            parts.Add((start, end, filePath + ".part" + i));
        }

        long downloaded = 0;
        var add = new Action<long>(count =>
        {
            var value = Interlocked.Add(ref downloaded, count);
            if (total > 0)
                progress?.Report((double)value / total);
        });

        var tempFiles = new List<string>();
        try
        {
            using var client = CreateHttpClient(maxConnectionsPerServer: threads);
            client.Timeout = TimeSpan.FromMinutes(30);

            var tasks = new List<Task>(parts.Count);
            foreach (var part in parts)
            {
                tempFiles.Add(part.Path);
                tasks.Add(DownloadRangeAsync(client, url, part.Start, part.End, part.Path, add, token));
            }
            await Task.WhenAll(tasks);

            await using (var output = File.Create(filePath))
            {
                foreach (var part in parts)
                {
                    await using var input = File.OpenRead(part.Path);
                    await input.CopyToAsync(output, token);
                }
                await output.FlushAsync(token);
            }
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // 分段下载失败（个别分段被拒/网络抖动）时回退单线程，保证能下完。
            await FetchToFile(url, filePath, progress, token);
        }
        finally
        {
            foreach (var path in tempFiles)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                catch
                {
                    // 忽略
                }
            }
        }
    }

    private static async Task DownloadRangeAsync(HttpClient client, string url, long start, long end, string path, Action<long> add, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(start, end);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.PartialContent)
            throw new HttpRequestException($"服务器未返回分段内容（HTTP {(int)response.StatusCode}）");

        await using var source = await response.Content.ReadAsStreamAsync(token);
        await using var target = File.Create(path);
        var buffer = new byte[81920];
        int count;
        while ((count = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), token)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, count), token);
            add(count);
        }
        await target.FlushAsync(token);
    }

    /// <summary>
    /// 用较长的超时读取一个小文件（如离线库的版本清单 latest.json），并走插件代理。
    /// 避免用默认 5 秒超时读 GitHub 文件时被代理/网络拖慢导致更新在第一步就失败。
    /// </summary>
    public async Task<string> FetchString(string url, TimeSpan timeout, CancellationToken token)
    {
        using var client = CreateHttpClient();
        client.Timeout = timeout;
        using var response = await client.GetAsync(url, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(token);
    }

    /// <summary>
    /// 创建带代理的 HTTP 客户端。配置了 <c>ProxyServerUrl</c> 时使用指定代理，
    /// 否则不使用代理（也不使用系统代理或环境变量）。
    /// </summary>
    public static HttpClient CreateHttpClient(bool allowAutoRedirect = true, int maxConnectionsPerServer = 0)
    {
        // 保持进程级默认代理与配置同步（仅对 bgm.tv 生效），让核心的图片下载也能走代理。
        Plugin.ApplyDefaultProxy();

        var proxyUrl = Configuration.ProxyServerUrl?.Trim().Trim('"');
        // 兼容用户只填 127.0.0.1:7890 的情况：补上 http:// 再解析。
        if (!string.IsNullOrWhiteSpace(proxyUrl) && !proxyUrl.Contains("://"))
            proxyUrl = "http://" + proxyUrl;
        var hasProxy = Uri.TryCreate(proxyUrl, UriKind.Absolute, out var proxyUri);
#pragma warning disable CA2000, CA5399, CA5400
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = allowAutoRedirect,
            UseProxy = hasProxy,
            Proxy = hasProxy ? new WebProxy(proxyUri) { BypassProxyOnLocal = false } : null
        };
        if (maxConnectionsPerServer > 0)
            handler.MaxConnectionsPerServer = maxConnectionsPerServer;
        if (Configuration.IgnoreSslErrors)
            handler.ServerCertificateCustomValidationCallback = static (_, _, _, _) => true;
#pragma warning restore CA2000, CA5399, CA5400

        var httpClient = new HttpClient(handler, true);
        httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Emby.Plugin.Bangumi", Plugin.Instance!.Version.ToString()));
        httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("(https://github.com/kookxiang/jellyfin-plugin-bangumi)"));
        httpClient.Timeout = TimeSpan.FromMilliseconds(Configuration.RequestTimeout);
        return httpClient;
    }

    /// <summary>
    /// 下载远程图片，供远程图片提供器（IRemoteImageProvider）使用。
    /// </summary>
    public async Task<HttpResponseInfo> GetImageResponse(string url, CancellationToken token)
    {
        using var httpClient = GetHttpClient();
        using var response = await httpClient.GetAsync(url, token);
        return await ToResponseInfo(response, token);
    }

    public async Task<string> Send(string method, HttpRequestOptions options, CancellationToken token)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var httpClient = GetHttpClient();
            using var request = new HttpRequestMessage(new HttpMethod(method), options.Url);
            if (options.RequestHttpContent != null)
                request.Content = options.RequestHttpContent;
            if (options.RequestHeaders != null)
            {
                foreach (var (key, value) in options.RequestHeaders)
                    request.Headers.TryAddWithoutValidation(key, value);
            }

            using var response = await httpClient.SendAsync(request, token);
            var responseInfo = await ToResponseInfo(response, token);
            var status = (int)responseInfo.StatusCode;
            if (responseInfo.StatusCode >= HttpStatusCode.MovedPermanently)
                await HandleHttpException(responseInfo);

            if (PluginLog.Enabled)
                PluginLog.Write("API", $"{method} {options.Url} → {status}（{PluginLog.ProxyText()}）", status < 400, stopwatch.ElapsedMilliseconds);
            using var stream = new StreamReader(responseInfo.Content);
            return await stream.ReadToEndAsync();
        }
        catch (Exception ex)
        {
            if (PluginLog.Enabled)
                PluginLog.Write("API", $"{method} {options.Url} → 失败：{ex.Message}（{PluginLog.ProxyText()}）", false, stopwatch.ElapsedMilliseconds);
            throw;
        }
    }

    public Task<T?> Get<T>(string url, CancellationToken token)
    {
        return Get<T>(url, store.GetAvailable()?.AccessToken, token);
    }

    public async Task<T?> Get<T>(string url, string? accessToken, CancellationToken token, bool useCache = true)
    {
        var enableCache = useCache && Configuration.EnableApiCache;
        var ttlSeconds = enableCache ? Configuration.ApiCacheTtlSeconds : 0;
        var cacheKey = enableCache && ttlSeconds > 0 ? $"{url}|{accessToken ?? string.Empty}" : null;

        string? jsonString = null;
        if (cacheKey != null
            && ResponseCache.TryGetValue(cacheKey, out var cached)
            && cached.ExpiresAt > DateTime.UtcNow)
        {
            jsonString = cached.Json;
        }

        if (jsonString == null)
        {
            var options = new HttpRequestOptions { Url = url };
            if (accessToken != null)
                options.RequestHeaders.Add("Authorization", $"Bearer {accessToken}");
            jsonString = await Send("GET", options, token);
            if (cacheKey != null && !string.IsNullOrEmpty(jsonString))
            {
                // 简单容量上限，避免极端情况下无限增长。
                if (ResponseCache.Count >= MaxResponseCacheEntries)
                    ResponseCache.Clear();
                ResponseCache[cacheKey] = new CacheEntry(jsonString, DateTime.UtcNow.AddSeconds(ttlSeconds));
            }
        }

        return JsonSerializer.Deserialize<T>(jsonString!, Constants.JsonSerializerOptions);
    }

    public async Task<string> Post(string url, HttpContent content, string? accessToken, CancellationToken token)
    {
        var options = new HttpRequestOptions
        {
            Url = url,
            RequestHttpContent = content,
            RequestHeaders = { { "Authorization", "Bearer " + accessToken } }
        };
        return await Send("POST", options, token);
    }

    public Task<T?> Post<T>(string url, HttpContent content)
    {
        return Post<T>(url, content, null);
    }

    public Task<T?> Post<T>(string url, HttpContent content, string? accessToken)
    {
        return Post<T>(url, content, accessToken, CancellationToken.None);
    }

    public Task<T?> Post<T>(string url, HttpContent content, CancellationToken token)
    {
        return Post<T>(url, content, null, token);
    }

    public async Task<T?> Post<T>(string url, HttpContent content, string? accessToken, CancellationToken token)
    {
        var jsonString = await Post(url, content, accessToken, token);
        return JsonSerializer.Deserialize<T>(jsonString, Constants.JsonSerializerOptions);
    }

    public async Task<string?> FollowRedirection(string url, CancellationToken token)
    {
        // 需要拿到 Location 头，因此关闭自动重定向
        using var httpClient = CreateHttpClient(allowAutoRedirect: false);
        using var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        return response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect
            ? response.Headers.Location?.ToString()
            : null;
    }

    /// <summary>
    /// 将 <see cref="HttpResponseMessage"/> 转换为 Emby 的 <see cref="HttpResponseInfo"/>。
    /// 内容先复制到内存，以便调用方在响应对象释放后仍可安全读取。
    /// </summary>
    private static async Task<HttpResponseInfo> ToResponseInfo(HttpResponseMessage response, CancellationToken token)
    {
        var content = new MemoryStream();
        await response.Content.CopyToAsync(content, token);
        content.Position = 0;

        var responseInfo = new HttpResponseInfo
        {
            StatusCode = response.StatusCode,
            ResponseUrl = response.RequestMessage?.RequestUri?.ToString() ?? "",
            ContentType = response.Content.Headers.ContentType?.ToString(),
            Content = content
        };
        if (response.Content.Headers.ContentLength is { } contentLength)
            responseInfo.ContentLength = contentLength;

        var headers = new Dictionary<string, string>();
        foreach (var header in response.Headers)
            headers[header.Key] = string.Join(", ", header.Value);
        foreach (var header in response.Content.Headers)
            headers[header.Key] = string.Join(", ", header.Value);
        responseInfo.Headers = headers;

        return responseInfo;
    }
}

public class JsonContent : StringContent
{
    public JsonContent(object obj) : base(JsonSerializer.Serialize(obj, Constants.JsonSerializerOptions), Encoding.UTF8, "application/json")
    {
        Headers.ContentType!.CharSet = null;
    }
}