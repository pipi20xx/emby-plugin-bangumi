using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Events;
using MediaBrowser.Model.Logging;

namespace Emby.Plugin.Bangumi;

/// <summary>
/// 条目刷新完成后，主动给刚写入的角色 Person 挂上角色图片。
/// Emby 只会在人物条目被访问时运行 PersonImageProvider，所以不预热的话角色头像要等到点进人物页才会出现。
/// 这里沿用 Emby 的远程图片 URL 机制：写入 Person 的 Primary 图片地址并更新条目，客户端显示时由核心下载。
/// </summary>
public sealed class PersonImageWarmupEntryPoint(
    IProviderManager providerManager,
    ILibraryManager libraryManager,
    BangumiApi api,
    ILogger log) : IServerEntryPoint
{
    private bool _disposed;

    public void Run()
    {
        providerManager.RefreshCompleted += OnRefreshCompleted;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        providerManager.RefreshCompleted -= OnRefreshCompleted;
    }

    private void OnRefreshCompleted(object? sender, GenericEventArgs<RefreshProgressInfo> e)
    {
        try
        {
            var item = e.Argument?.Item;
            if (item is null || string.IsNullOrEmpty(item.GetProviderId(Constants.ProviderName)))
                return;

            var people = libraryManager.GetItemPeople(item);
            if (people.Count == 0)
                return;

            _ = Task.Run(() => WarmupAsync(item));
        }
        catch
        {
            // 预热失败不影响条目刷新本身。
        }
    }

    private async Task WarmupAsync(BaseItem item)
    {
        try
        {
            // 等 Emby 把本次刷新的 People 写进仓库后再读取。
            await Task.Delay(500);

            var people = libraryManager.GetItemPeople(item);
            foreach (var info in people)
            {
                if (info.Id <= 0) continue;

                var person = libraryManager.GetItemById(info.Id) as Person;
                if (person is null) continue;

                var characterIdText = person.GetProviderId(Constants.CharacterProviderName);
                if (!int.TryParse(characterIdText, out var characterId)) continue;

                if (person.HasImage(ImageType.Primary, 0)) continue;

                var imageUrl = await api.GetCharacterImage(characterId, CancellationToken.None);
                imageUrl = ImageUrlRewriter.Rewrite(imageUrl);
                if (string.IsNullOrWhiteSpace(imageUrl)) continue;

                person.ImageInfos =
                [
                    new ItemImageInfo
                    {
                        Path = imageUrl,
                        Type = ImageType.Primary,
                        DateModified = DateTimeOffset.UtcNow
                    }
                ];
                person.UpdateToRepository(ItemUpdateType.ImageUpdate);
            }
        }
        catch (Exception ex)
        {
            log.Error("Bangumi: failed to warm up character images for {0}: {1}", item.Name, ex.Message);
        }
    }
}
