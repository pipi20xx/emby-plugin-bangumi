using System;
using System.Net;
using System.Net.Http;

namespace Emby.Plugin.Bangumi.Proxy;

/// <summary>
/// 把插件配置的代理注入进程级默认代理，使 Emby 核心自身的下载（人物/演员图片）也能走代理。
///
/// 说明：
/// · Emby 4.10+ 核心走 System.Net.Http（SocketsHttpHandler 未设置 Proxy），使用
///   <see cref="HttpClient.DefaultProxy"/>；
/// · Emby 4.9 及更早核心走 HttpWebRequest，使用 <see cref="WebRequest.DefaultWebProxy"/>。
/// 两者都要设置，才能兼容各版本。
/// </summary>
internal static class ProxyApplier
{
    private static readonly object Sync = new();

    private static IWebProxy? _originalHttpProxy;
    private static IWebProxy? _originalWebProxy;
    private static bool _captured;

    /// <summary>当前生效的代理设置，供日志显示。</summary>
    public static ProxySettings Current { get; private set; } = ProxySettings.None;

    /// <summary>
    /// 应用代理设置。传入 <see cref="ProxySettings.None"/> 表示「未配置代理」，
    /// 此时会把默认代理还原为插件加载前的原始值。
    /// </summary>
    public static void Apply(ProxySettings settings)
    {
        lock (Sync)
        {
            // 相同设置直接跳过，避免每次请求都重建并重新赋值全局静态量（对应缺陷 D7）。
            if (settings.Equals(Current) && (_captured || !settings.HasProxy))
            {
                return;
            }

            Current = settings;

            if (!settings.HasProxy)
            {
                Restore();
                return;
            }

            if (!_captured)
            {
                // 第一次覆盖前先记住原始默认值，以便「非 bangumi 域名」回落、以及清空配置时还原
                _originalHttpProxy = HttpClient.DefaultProxy;
                _originalWebProxy = WebRequest.DefaultWebProxy;
                _captured = true;
            }

            var webProxy = settings.CreateWebProxy()!;

            HttpClient.DefaultProxy = new SelectiveWebProxy(webProxy, _originalHttpProxy);
            WebRequest.DefaultWebProxy = new SelectiveWebProxy(webProxy, _originalWebProxy);
        }
    }

    private static void Restore()
    {
        if (!_captured) return;
        if (_originalHttpProxy is not null) HttpClient.DefaultProxy = _originalHttpProxy;
        if (_originalWebProxy is not null) WebRequest.DefaultWebProxy = _originalWebProxy;
    }
}
