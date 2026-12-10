using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugin.Bangumi.Archive;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Tasks;

namespace Emby.Plugin.Bangumi.ScheduledTask;

/// <summary>
/// 定时更新 Bangumi 离线数据库（默认 14 天一次）。实际逻辑在 <see cref="ArchiveSyncService"/>，
/// 与配置页“立即更新”共用。
/// </summary>
public class ArchiveDownloadTask(BangumiApi api, ILogger log) : IScheduledTask
{
    public string Key => "ArchiveDataDownloadTask";

    public string Name => "离线数据库更新";

    public string Description => "从 GitHub 下载并更新 Bangumi 本地离线数据库";

    public string Category => "Bangumi";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return
        [
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfo.TriggerInterval,
                IntervalTicks = TimeSpan.FromDays(14).Ticks,
                MaxRuntimeTicks = TimeSpan.FromHours(1).Ticks
            }
        ];
    }

    public Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
    {
        return ExecuteAsync(progress, cancellationToken);
    }

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (!(Plugin.Instance?.Configuration?.AutoUpdateArchive ?? false))
        {
            log.Info("自动更新离线库未开启，跳过");
            return;
        }

        var archive = Plugin.Archive;
        if (archive == null)
        {
            log.Info("离线库未初始化，跳过更新");
            return;
        }

        var result = await ArchiveSyncService.RunAsync(api, archive, log, progress, cancellationToken);
        log.Info(result.Message);

        if (result.Updated && (Plugin.Instance?.Configuration?.RefreshRatingWhenArchiveUpdate ?? false))
            log.Info("离线库已更新；如需刷新评分，请手动运行“更新番剧评分”任务");
    }
}
