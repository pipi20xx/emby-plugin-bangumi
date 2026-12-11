using System;
using System.Net;

namespace Emby.Plugin.Bangumi.Proxy;

/// <summary>
/// 解析后的代理配置：目标地址 + 可选的认证凭据。
/// 所有涉及代理地址的代码都必须经过 <see cref="Parse"/>，避免各处解析规则不一致。
/// </summary>
internal readonly record struct ProxySettings(Uri? Address, ICredentials? Credentials)
{
    /// <summary>未配置代理。</summary>
    public static readonly ProxySettings None = new(null, null);

    /// <summary>是否配置了可用代理。</summary>
    public bool HasProxy => Address is not null;

    /// <summary>
    /// 解析用户填写的代理地址。支持：
    ///   http://127.0.0.1:7890 / https://... / socks5://127.0.0.1:1080
    ///   127.0.0.1:7890（缺协议按 http:// 处理）
    ///   http://user:pass@127.0.0.1:7890（提取为认证凭据）
    /// 无法识别时返回 <see cref="None"/>，不抛异常。
    /// </summary>
    public static ProxySettings Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return None;

        var text = raw.Trim().Trim('"').Trim();
        if (text.Length == 0) return None;

        // 先拆出 userinfo，避免它进入 Uri 影响后续解析
        string? userInfo = null;
        var schemeSep = text.IndexOf("://", StringComparison.Ordinal);
        if (schemeSep > 0)
        {
            var rest = text.Substring(schemeSep + 3);
            var at = rest.IndexOf('@');
            if (at >= 0)
            {
                userInfo = rest.Substring(0, at);
                text = string.Concat(text.AsSpan(0, schemeSep + 3), rest.AsSpan(at + 1));
            }
        }

        // 兼容只填 host:port
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "http://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return None;

        // .NET 只接受这几种代理协议，其它一律拒绝（否则运行期抛 NotSupportedException）
        if (uri.Scheme is not ("http" or "https" or "socks4" or "socks4a" or "socks5")) return None;
        if (string.IsNullOrEmpty(uri.Host)) return None;

        ICredentials? credentials = null;
        if (!string.IsNullOrEmpty(userInfo))
        {
            var parts = userInfo.Split(':', 2);
            var user = Uri.UnescapeDataString(parts[0]);
            var password = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
            credentials = new NetworkCredential(user, password);
        }

        return new ProxySettings(uri, credentials);
    }

    /// <summary>构造带凭据的 <see cref="WebProxy"/>；未配置代理时返回 null。</summary>
    public WebProxy? CreateWebProxy()
    {
        if (!HasProxy) return null;
        return new WebProxy(Address!) { BypassProxyOnLocal = false, Credentials = Credentials };
    }
}
