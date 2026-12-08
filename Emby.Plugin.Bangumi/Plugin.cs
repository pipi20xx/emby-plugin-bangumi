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

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer) : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>
    /// 让 Emby 核心自己的 HttpClientManager 也走内置代理。
    ///
    /// 关键点：Emby 对剧集/季这类非文件条目只把远程图片 URL 存成「stub」，真正下载发生在
    /// <c>ProviderManager.SaveImageFromRemoteUrl</c>，用的是 Emby 的 <c>HttpClientManager</c>，
    /// 不会经过插件的 <c>ProxyServerUrl</c>。这里把进程级 <see cref="HttpClient.DefaultProxy"/>
    /// 设为同一代理（仅对 bgm.tv / *.bgm.tv 生效），从而让 Emby 核心下载 lain.bgm.tv 等图片时也经过代理。
    ///
    /// 注意：该方法只在真正发请求时（CreateHttpClient）被调用，且整体 try/catch，避免任何异常影响插件加载。
    /// </summary>
    internal static void ConfigureGlobalHttpProxy()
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
            // 个别平台不允许设置默认代理时忽略；插件自身的请求仍走显式代理。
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
