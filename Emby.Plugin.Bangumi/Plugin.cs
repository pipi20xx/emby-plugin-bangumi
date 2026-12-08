using System;
using System.Collections.Generic;
using System.Net.Http;
using Jellyfin.Plugin.Bangumi.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.Bangumi;

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    internal static Plugin? Instance;

    /// <summary>插件 DLL 所在目录（Emby 的 plugins 目录），供在线更新替换 DLL 用。</summary>
    internal static string? PluginsPath;

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer) : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        try
        {
            PluginsPath = applicationPaths?.PluginsPath;
        }
        catch
        {
            // 忽略
        }

        ApplyDefaultProxy();
    }

    /// <summary>
    /// 在插件启动时把进程级 <see cref="HttpClient.DefaultProxy"/> 设为内置代理（仅对 bgm.tv / *.bgm.tv 生效），
    /// 让 Emby 核心自己的下载（如演员/人物图片 SaveImageFromRemoteUrl）也走代理。
    ///
    /// 放在启动时机而非请求时：.NET 会缓存/提前创建 HTTP 客户端，设置太晚就不生效。
    /// 整体 try/catch，任何异常都不影响插件加载。
    /// </summary>
    internal static void ApplyDefaultProxy()
    {
        try
        {
            var proxyUrl = Instance?.Configuration?.ProxyServerUrl;
            if (string.IsNullOrWhiteSpace(proxyUrl) || !Uri.TryCreate(proxyUrl, UriKind.Absolute, out var proxyUri))
                return;
            HttpClient.DefaultProxy = new SelectiveWebProxy(proxyUri);
        }
        catch
        {
            // 忽略：插件自身的请求仍会走显式代理。
        }
    }

    public override string Name => Constants.PluginName;

    public override Guid Id => Guid.Parse(Constants.PluginGuid);

    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = Constants.ProviderName,
                DisplayName = Constants.PluginName,
                MenuIcon = "app_registration",
                MenuSection = "server",
                EnableInMainMenu = true,
                EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.ConfigPage.html"
            },
            new PluginPageInfo
            {
                Name = "BangumiJS",
                EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.ConfigPage.js"
            }
        ];
    }
}
