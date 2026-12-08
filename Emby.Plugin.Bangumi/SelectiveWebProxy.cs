using System;
using System.Net;

namespace Jellyfin.Plugin.Bangumi;

/// <summary>
/// 进程级默认代理选择器：只把 Bangumi 相关域名（bgm.tv / *.bgm.tv，例如图片站 lain.bgm.tv）
/// 交给内置代理，其它主机一律直连。
///
/// 作为 <see cref="System.Net.Http.HttpClient.DefaultProxy"/> 使用，目的是让 Emby 核心自己的下载
/// （ProviderManager.SaveImageFromRemoteUrl / HttpClientManager）也走代理——尤其是演员/人物图片，
/// 因为那是由核心按 PersonInfo.ImageUrl 下载的，插件无法直接接管。限制在 Bangumi 域名内，
/// 不影响 Emby 访问插件仓库、其它元数据源或局域网服务。
/// </summary>
internal sealed class SelectiveWebProxy : IWebProxy
{
    private readonly WebProxy _proxy;

    public SelectiveWebProxy(Uri proxyAddress)
    {
        _proxy = new WebProxy(proxyAddress);
    }

    public ICredentials? Credentials
    {
        get => _proxy.Credentials;
        set => _proxy.Credentials = value;
    }

    public Uri? GetProxy(Uri destination) => _proxy.GetProxy(destination);

    public bool IsBypassed(Uri host) => !ShouldProxy(host) || _proxy.IsBypassed(host);

    private static bool ShouldProxy(Uri uri)
    {
        var host = uri.Host;
        return string.Equals(host, "bgm.tv", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".bgm.tv", StringComparison.OrdinalIgnoreCase);
    }
}
