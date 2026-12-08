using System;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Bangumi;

/// <summary>
/// 启动时把库里已存在的「远程图片地址」中的 Bangumi 图片域名（lain.bgm.tv 等）改写成
/// 配置的「图片反代地址」。
///
/// 背景：Emby 对剧集/季等条目会把远程图片 URL 作为 stub 存进数据库，之后由 Emby 核心直接下载。
/// 仅修改插件配置不会改写这些已存库的旧地址，所以这里在启动时做一次幂等迁移：把旧地址换成反代地址，
/// 让 Emby 客户端请求封面时去访问反代而不是直连 lain.bgm.tv。
/// </summary>
public sealed class ImageUrlMigrationEntryPoint(ILibraryManager libraryManager) : IServerEntryPoint
{
    public void Run()
    {
        try
        {
            var proxyBase = Plugin.Instance?.Configuration?.ImageProxyUrl;
            if (string.IsNullOrWhiteSpace(proxyBase))
                return;

            var items = libraryManager.GetItemList(new InternalItemsQuery
            {
                Recursive = true,
                IncludeItemTypes = ["Series", "Movie", "Season", "Person"]
            });

            foreach (var item in items)
            {
                var changed = false;
                var index = 0;
                foreach (var image in item.GetImages(ImageType.Primary).ToList())
                {
                    var path = image.Path;
                    if (!image.IsLocalFile
                        && !string.IsNullOrEmpty(path)
                        && path.Contains("bgm.tv", StringComparison.OrdinalIgnoreCase))
                    {
                        var rewritten = ImageUrlRewriter.Rewrite(path);
                        if (rewritten is not null && !string.Equals(rewritten, path, StringComparison.Ordinal))
                        {
                            image.Path = rewritten;
                            item.SetImage(image, index);
                            changed = true;
                        }
                    }

                    index++;
                }

                if (changed)
                    item.UpdateToRepository(ItemUpdateType.ImageUpdate);
            }
        }
        catch
        {
            // 迁移失败不影响插件与 Emby 正常使用；用户仍可手动「替换所有图片」生效。
        }
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }
}
