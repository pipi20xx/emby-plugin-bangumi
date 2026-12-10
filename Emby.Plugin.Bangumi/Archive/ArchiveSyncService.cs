using System;
using System.IO;
using System.IO.Compression;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Logging;

namespace Emby.Plugin.Bangumi.Archive;

public sealed record ArchiveUpdateResult(bool Updated, string Message, ArchiveVersion? Version);

/// <summary>
/// 离线库同步：从 bangumi/Archive 下载 dump → 解压 → 建索引 → 原子替换。
/// 端点与定时任务共用，内部用信号量串行化，避免并发下载。
/// </summary>
public static class ArchiveSyncService
{
    private const string ArchiveReleaseUrl = "https://raw.githubusercontent.com/bangumi/Archive/master/aux/latest.json";

    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<ArchiveUpdateResult> RunAsync(BangumiApi api, ArchiveData archive, ILogger log,
        IProgress<double>? progress, CancellationToken token)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(archive.BasePath);
            Directory.CreateDirectory(archive.TempPath);

            var meta = await GetLatestArchiveMeta(api, token);
            var version = new ArchiveVersion(meta.Id, meta.UpdateTime, meta.Size);
            if (await archive.IsCurrent(version, token))
            {
                await archive.CleanupObsoleteIndexes(version, token);
                log.Info($"bangumi archive {version.Id} 已是最新");
                progress?.Report(100);
                return new ArchiveUpdateResult(false, $"离线库已是最新（{version.Id}）", version);
            }

            progress?.Report(5);
            log.Info($"开始下载离线库：{meta.DownloadUrl}");
            var downloadProgress = new Progress<double>(value => progress?.Report(5D + 55D * value));
            using var memoryStream = await api.FetchStream(meta.DownloadUrl, downloadProgress, token);
            log.Info($"离线库下载完成，大小 {memoryStream.Length} 字节");

            using var zipStream = new ZipArchive(memoryStream, ZipArchiveMode.Read);

            string[] requiredRelations =
                ["subject-characters.jsonlines", "person-characters.jsonlines", "subject-relations.jsonlines", "subject-persons.jsonlines"];
            foreach (var fileName in requiredRelations)
                if (zipStream.GetEntry(fileName) == null)
                    throw new FileNotFoundException($"离线库中缺少 {fileName}");

            // 导入失败绝不能留下“成功版本”标记。
            archive.InvalidateVersion();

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
                    await readStream.CopyToAsync(writeStream, token);
                    await writeStream.FlushAsync(token);
                }

                log.Info($"为 {fileName} 生成索引");
                await newStore.GenerateIndex(token);

                await oldStore.Move(archive.TempPath, Path.GetRandomFileName());
                await newStore.Move(archive.BasePath, fileName);

                completed++;
                progress?.Report(65D + 30D * completed / archive.Stores.Count);
            }

            await archive.SubjectCharacterRelation.GenerateIndex(zipStream, token);
            await archive.SubjectRelations.GenerateIndex(zipStream, token);
            await archive.SubjectEpisodeRelation.GenerateIndex(token);
            await archive.SubjectPersonRelation.GenerateIndex(zipStream, token);

            log.Info("清理临时文件");
            if (Directory.Exists(archive.TempPath))
                Directory.Delete(archive.TempPath, true);

            await archive.SaveVersion(version, token);
            await archive.CleanupObsoleteIndexes(version, token);
            progress?.Report(100);
            return new ArchiveUpdateResult(true, $"离线库已更新到 {version.Id}", version);
        }
        catch (Exception ex)
        {
            log.Error($"离线库更新失败: {ex.Message}");
            return new ArchiveUpdateResult(false, ex.Message, null);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<ArchiveReleaseMeta> GetLatestArchiveMeta(BangumiApi api, CancellationToken token)
    {
        var meta = await api.Get<ArchiveReleaseMeta>(ArchiveReleaseUrl, null, token, useCache: false);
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
    }
}
