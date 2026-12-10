using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Services;

namespace Emby.Plugin.Bangumi.Archive;

[Route("/Bangumi/Archive/Status", "GET")]
public class ArchiveStatusRequest : IReturnVoid
{
}

[Route("/Bangumi/Archive/Update", "POST")]
public class ArchiveUpdateRequest : IReturnVoid
{
}

[Route("/Bangumi/Archive/Delete", "POST")]
public class ArchiveDeleteRequest : IReturnVoid
{
}

[Route("/Bangumi/Archive/Cancel", "POST")]
public class ArchiveCancelRequest : IReturnVoid
{
}

/// <summary>
/// 离线库管理端点（Emby IService 实现，替代上游 Jellyfin 的 ASP.NET MVC 控制器）。
/// </summary>
[Authenticated]
public class ArchiveController(BangumiApi api, ILogger log) : IService, IRequiresRequest
{
    public IRequest Request { get; set; } = null!;

    public async Task Get(ArchiveStatusRequest request)
    {
        var archive = Plugin.Archive;
        long size = 0;
        DateTime? time = null;
        var exists = false;
        string? path = null;
        object? version = null;
        var running = ArchiveSyncService.IsRunning;
        var progress = ArchiveSyncService.Progress;
        var message = ArchiveSyncService.LastMessage;

        if (archive != null)
        {
            path = archive.BasePath;
            var dir = new DirectoryInfo(archive.BasePath);
            if (dir.Exists)
            {
                foreach (var info in dir.GetFileSystemInfos("*", SearchOption.AllDirectories))
                {
                    if (time == null || info.LastWriteTime > time)
                        time = info.LastWriteTime;
                    if (info is FileInfo fileInfo)
                        size += fileInfo.Length;
                }
            }

            // 只有版本文件、数据文件与关系索引都存在，才算“已就绪”。
            exists = archive.IsReady();

            var current = await archive.ReadVersion(CancellationToken.None);
            if (current != null)
                version = new
                {
                    current.Id,
                    current.UpdateTime,
                    current.Size,
                    current.SubjectCount,
                    current.EpisodeCount,
                    current.PersonCount,
                    current.CharacterCount
                };
        }

        await WriteJson(new
        {
            Exists = exists,
            Running = running,
            Progress = progress,
            Path = path,
            Size = size,
            Time = time,
            Version = version,
            Message = message,
            Proxy = Plugin.Instance?.Configuration?.ProxyServerUrl
        });
    }

    public async Task Post(ArchiveUpdateRequest request)
    {
        var archive = Plugin.Archive;
        if (archive == null)
        {
            await WriteJson(new { Started = false, Message = "离线库未初始化" });
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await ArchiveSyncService.RunAsync(api, archive, log, null, CancellationToken.None);
            }
            catch (Exception e)
            {
                log.Error($"离线库后台更新失败: {e.Message}");
            }
        });

        await WriteJson(new { Started = true, Message = "已开始后台更新，请稍后刷新状态" });
    }

    public async Task Post(ArchiveDeleteRequest request)
    {
        var archive = Plugin.Archive;
        if (archive != null)
        {
            archive.ResetRelations();
            if (Directory.Exists(archive.BasePath))
                Directory.Delete(archive.BasePath, true);
            Directory.CreateDirectory(archive.BasePath);
        }

        await WriteJson(new { Success = true, Message = "离线数据已清除" });
    }

    public async Task Post(ArchiveCancelRequest request)
    {
        ArchiveSyncService.Cancel();
        await WriteJson(new { Cancelled = true, Message = "已请求取消更新" });
    }

    private async Task WriteJson(object body)
    {
        var response = Request.Response;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body);
        response.StatusCode = (int)System.Net.HttpStatusCode.OK;
        response.ContentType = "application/json; charset=utf-8";
        await response.OutputWriter.WriteAsync(bytes);
        await response.CompleteAsync();
    }
}
