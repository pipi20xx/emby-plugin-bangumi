using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Logging;

namespace Emby.Plugin.Bangumi.Archive;

public sealed record ArchiveUpdateResult(bool Updated, string Message, ArchiveVersion? Version);

/// <summary>
/// 离线库同步：从 bangumi/Archive 下载 dump → 校验 → 解压 → 建索引 → 原子替换。
/// 端点与定时任务共用，内部用信号量串行化，避免并发下载。
/// </summary>
public static class ArchiveSyncService
{
    private const string ArchiveReleaseUrl = "https://raw.githubusercontent.com/bangumi/Archive/master/aux/latest.json";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly object StateLock = new();

    private static double _progress;
    private static bool _running;
    private static string? _lastMessage;
    private static DateTime? _lastFinished;
    private static CancellationTokenSource? _cts;

    public static bool IsRunning
    {
        get { lock (StateLock) return _running; }
    }

    public static double Progress
    {
        get { lock (StateLock) return _progress; }
    }

    public static string? LastMessage
    {
        get { lock (StateLock) return _lastMessage; }
    }

    public static DateTime? LastFinished
    {
        get { lock (StateLock) return _lastFinished; }
    }

    /// <summary>请求取消正在进行的更新（下载/解压/建索引阶段）。</summary>
    public static void Cancel()
    {
        try
        {
            _cts?.Cancel();
        }
        catch
        {
            // 忽略
        }
    }

    public static async Task<ArchiveUpdateResult> RunAsync(BangumiApi api, ArchiveData archive, ILogger log,
        IProgress<double>? progress, CancellationToken token)
    {
        lock (StateLock)
        {
            _running = true;
            _progress = 0;
            _lastMessage = null;
        }

        void Report(double value)
        {
            lock (StateLock) _progress = value;
            progress?.Report(value);
        }

        await Gate.WaitAsync(token).ConfigureAwait(false);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        _cts = linked;
        var ct = linked.Token;

        string? tempZip = null;
        try
        {
            Directory.CreateDirectory(archive.BasePath);
            Directory.CreateDirectory(archive.TempPath);

            var proxy = Plugin.Instance?.Configuration?.ProxyServerUrl;
            var threads = Plugin.Instance?.Configuration?.ArchiveDownloadThreads ?? 4;
            threads = Math.Max(1, Math.Min(threads, 16));
            log.Info($"离线库更新开始：代理={(string.IsNullOrWhiteSpace(proxy) ? "未配置（直连）" : proxy)}，下载线程={threads}");
            PluginLog.Write("离线库", $"开始更新：代理={(string.IsNullOrWhiteSpace(proxy) ? "直连" : proxy)}，线程={threads}");

            var meta = await GetLatestArchiveMeta(api, ct);
            var version = new ArchiveVersion(meta.Id, meta.UpdateTime, meta.Size);
            if (await archive.IsCurrent(version, ct))
            {
                await archive.CleanupObsoleteIndexes(version, ct);
                log.Info($"bangumi archive {version.Id} 已是最新");
                Report(100);
                var same = new ArchiveUpdateResult(false, $"离线库已是最新（{version.Id}）", version);
                SetFinished(same.Message);
                return same;
            }

            Report(3);
            log.Info($"开始下载离线库：{meta.DownloadUrl}");
            tempZip = Path.Join(archive.TempPath, $"dump-{Path.GetRandomFileName()}.zip");
            var downloadProgress = new Progress<double>(value => Report(3D + 60D * value));
            await api.FetchToFileParallel(meta.DownloadUrl, tempZip, threads, downloadProgress, ct);
            log.Info($"离线库下载完成：{tempZip}");
            PluginLog.Write("离线库", $"下载完成：{new FileInfo(tempZip).Length / 1048576.0:F1} MB（{PluginLog.ProxyText()}）");

            // 完整性校验：官方 latest.json 带 sha256 digest。
            if (!string.IsNullOrWhiteSpace(meta.Digest))
            {
                var expected = meta.Digest!.Trim();
                if (expected.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    expected = expected[7..];
                var actual = await ComputeSha256Async(tempZip, ct);
                if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"离线库 SHA256 校验失败（期望 {expected}，实际 {actual}）");
                log.Info("离线库 SHA256 校验通过");
            }
            else
            {
                log.Info("离线库清单未提供 SHA256，跳过完整性校验");
            }

            using var zipStream = new ZipArchive(File.OpenRead(tempZip), ZipArchiveMode.Read);
            Report(65);

            string[] requiredRelations =
                ["subject-characters.jsonlines", "person-characters.jsonlines", "subject-relations.jsonlines", "subject-persons.jsonlines"];
            foreach (var fileName in requiredRelations)
                if (zipStream.GetEntry(fileName) == null)
                    throw new FileNotFoundException($"离线库中缺少 {fileName}");

            // 导入失败绝不能留下“成功版本”标记。
            archive.InvalidateVersion();

            int characterCount = 0, subjectCount = 0, episodeCount = 0, personCount = 0;
            var completed = 0;
            foreach (var oldStore in archive.Stores)
            {
                var newFileName = Path.GetRandomFileName();
                var newStore = oldStore.Fork(archive.TempPath, newFileName);
                var fileName = oldStore.FileName;

                var entry = zipStream.GetEntry(fileName)
                            ?? throw new FileNotFoundException($"离线库中缺少 {fileName}");

                log.Info($"解压 {fileName} → temp/{newFileName}");
                await using (var writeStream = File.OpenWrite(newStore.FilePath))
                {
                    using var readStream = entry.Open();
                    await readStream.CopyToAsync(writeStream, ct);
                    await writeStream.FlushAsync(ct);
                }

                log.Info($"为 {fileName} 生成索引");
                await newStore.GenerateIndex(ct);

                switch (fileName)
                {
                    case "character.jsonlines": characterCount = newStore.Count; break;
                    case "subject.jsonlines": subjectCount = newStore.Count; break;
                    case "episode.jsonlines": episodeCount = newStore.Count; break;
                    case "person.jsonlines": personCount = newStore.Count; break;
                }

                await oldStore.Move(archive.TempPath, Path.GetRandomFileName());
                await newStore.Move(archive.BasePath, fileName);

                completed++;
                Report(65D + 30D * completed / archive.Stores.Count);
            }

            await archive.SubjectCharacterRelation.GenerateIndex(zipStream, ct);
            await archive.SubjectRelations.GenerateIndex(zipStream, ct);
            await archive.SubjectEpisodeRelation.GenerateIndex(ct);
            await archive.SubjectPersonRelation.GenerateIndex(zipStream, ct);

            // 先关闭 zip（其底层 FileStream 持有 tempZip），否则 Windows 下无法删除临时目录。
            zipStream.Dispose();

            log.Info("清理临时文件");
            if (Directory.Exists(archive.TempPath))
                Directory.Delete(archive.TempPath, true);

            var finalVersion = new ArchiveVersion(meta.Id, meta.UpdateTime, meta.Size, 1,
                subjectCount, episodeCount, personCount, characterCount);
            await archive.SaveVersion(finalVersion, ct);
            await archive.CleanupObsoleteIndexes(finalVersion, ct);
            Report(100);
            var ok = new ArchiveUpdateResult(true,
                $"离线库已更新到 {finalVersion.Id}（条目 {subjectCount} / 剧集 {episodeCount} / 人物 {personCount} / 角色 {characterCount}）",
                finalVersion);
            SetFinished(ok.Message);
            PluginLog.Write("离线库", ok.Message);
            return ok;
        }
        catch (OperationCanceledException)
        {
            log.Info("离线库更新已取消");
            var canceled = new ArchiveUpdateResult(false, "已取消", null);
            SetFinished("已取消");
            PluginLog.Write("离线库", "更新已取消", false);
            return canceled;
        }
        catch (Exception ex)
        {
            log.Error($"离线库更新失败: {ex}");
            var fail = new ArchiveUpdateResult(false, ex.Message, null);
            SetFinished(fail.Message);
            PluginLog.Write("离线库", $"更新失败：{ex.Message}", false);
            return fail;
        }
        finally
        {
            if (tempZip != null)
            {
                try
                {
                    if (File.Exists(tempZip)) File.Delete(tempZip);
                }
                catch
                {
                    // 忽略
                }
            }

            _cts = null;
            lock (StateLock) _running = false;
            Gate.Release();
        }
    }

    private static void SetFinished(string? message)
    {
        lock (StateLock)
        {
            _lastMessage = message;
            _lastFinished = DateTime.UtcNow;
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        var hash = await sha.ComputeHashAsync(stream, token);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<ArchiveReleaseMeta> GetLatestArchiveMeta(BangumiApi api, CancellationToken token)
    {
        // 清单必须走代理，且给足超时（默认 5 秒读 GitHub 常常不够）。
        var json = await api.FetchString(ArchiveReleaseUrl, TimeSpan.FromSeconds(60), token);
        var meta = JsonSerializer.Deserialize<ArchiveReleaseMeta>(json, Constants.JsonSerializerOptions);
        if (meta == null || string.IsNullOrEmpty(meta.DownloadUrl))
            throw new InvalidOperationException("无法获取离线库版本信息（网络或代理不可用）");
        return meta;
    }

    internal sealed class ArchiveReleaseMeta
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("updated_at")]
        public DateTime UpdateTime { get; set; }

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("browser_download_url")]
        public string DownloadUrl { get; set; } = "";

        [JsonPropertyName("digest")]
        public string? Digest { get; set; }
    }
}
