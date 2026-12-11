using System;
using System.Net;

namespace Emby.Plugin.Bangumi;

/// <summary>
/// 进程级默认代理选择器：只把 Bangumi 相关域名（bgm.tv / *.bgm.tv，例如图片站 lain.bgm.tv）
/// 交给插件配置的代理，其它主机回落到 <see cref="_fallback"/>（通常是系统/环境变量代理）。
///
/// 作为 <see cref="System.Net.Http.HttpClient.DefaultProxy"/> 使用，目的是让 Emby 核心自己的下载
/// （ProviderManager.SaveImageFromRemoteUrl / HttpClientManager）也走代理——尤其是演员/人物图片，
/// 因为那是由核心按 PersonInfo.ImageUrl 下载的，插件无法直接接管。
///
/// 同时作为 <see cref="System.Net.WebRequest.DefaultWebProxy"/> 使用，以兼容仍走
/// HttpWebRequest 的 Emby 4.9 及更早版本。
/// </summary>
internal sealed class SelectiveWebProxy : IWebProxy
{
    private readonly IWebProxy _proxy;
    private readonly IWebProxy? _fallback;

    /// <param name="proxy">插件配置的代理。</param>
    /// <param name="fallback">被覆盖前的原始默认代理（非 bangumi 域名回落到它）。</param>
    public SelectiveWebProxy(IWebProxy proxy, IWebProxy? fallback = null)
    {
        _proxy = proxy;
        _fallback = fallback;
    }

    public ICredentials? Credentials
    {
        get => _proxy.Credentials;
        set => _proxy.Credentials = value;
    }

    public Uri? GetProxy(Uri destination) => ShouldProxy(destination)
        ? _proxy.GetProxy(destination)
        : (_fallback?.GetProxy(destination) ?? destination);

    public bool IsBypassed(Uri host) => ShouldProxy(host)
        ? _proxy.IsBypassed(host)
        : (_fallback?.IsBypassed(host) ?? true);

    private static bool ShouldProxy(Uri uri)
    {
        var host = uri.Host;
        return string.Equals(host, "bgm.tv", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".bgm.tv", StringComparison.OrdinalIgnoreCase);
    }
}
