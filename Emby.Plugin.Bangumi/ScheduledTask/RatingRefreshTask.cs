using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugin.Bangumi.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using System.Linq;


namespace Emby.Plugin.Bangumi.ScheduledTask;

public class RatingRefreshTask(Logger<RatingRefreshTask> log, ILibraryManager library, BangumiApi api)
    : IScheduledTask
{
    public string Key => "RatingRefreshTask";
    public string Name => "更新番剧评分";
    public string Description => "更新所有已关联 Bangumi 项目的评分";
    public string Category => "Bangumi";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return [];
    }

    public Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
    {
        return ExecuteAsync(progress, cancellationToken);
    }

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var idList = library.GetItemIds(new InternalItemsQuery
        {
            IncludeItemTypes = new[]
            {
                "Movie",
                "Season",
                "Series"
            }
        })!.ToArray();

        int updateMinInterval = Plugin.Instance?.Configuration?.RatingUpdateMinInterval ?? 14;

        var count = 0d;
        var waitTime = TimeSpan.FromSeconds(1);
        foreach (var id in idList)
        {
            // report refresh progress
            progress.Report(100D * count++ / idList.Length);

            // check whether current task was canceled
            cancellationToken.ThrowIfCancellationRequested();

            // obtain library item
            var item = library.GetItemById(id);
            if (item == null) continue;

            // skip item if it was refreshed recently
            var dateLastRefreshed = item.DateLastRefreshed.DateTime;

            if (DateTime.Now.Subtract(dateLastRefreshed).TotalDays < updateMinInterval)
            {
                log.Info($"Skipping item {item.Name} (#{item.Id}) because it was refreshed recently at {dateLastRefreshed}");
                continue;
            }

            // skip item if it doesn't have bangumi id
            if (!item.ProviderIds.TryGetValue(Constants.ProviderName, out var bangumiId)) continue;

            // limit request speed
            await Task.Delay(waitTime, cancellationToken);

            try
            {
                log.Info("refreshing raiting for {Name} (#{ID})", item.Name, bangumiId!);

                // get latest rating from bangumi
                var subject = await api.GetSubject(int.Parse(bangumiId!), cancellationToken);
                var score = subject?.Rating?.Score;
                if (score == null) continue;

                // skip saving item if it's rating is already up to date
                if (item.CommunityRating != null && Math.Abs((float)(item.CommunityRating! - score)) < 0.1) continue;

                // save item
                item.CommunityRating = score;
                library.UpdateItem(item, item.GetParent(), ItemUpdateType.MetadataDownload);
            }
            catch (Exception e)
            {
                log.Error("failed to refresh rating score: {Exception}", e);
            }
        }
    }
}
