using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Services;

namespace Emby.Plugin.Bangumi.OAuth;

public class AuthState
{
    public object? id { get; set; }
    public object? effective { get; set; }
    public object? expire { get; set; }
    public object? avatar { get; set; }
    public object? nickname { get; set; }
    public object? url { get; set; }
}

[Route("/Bangumi/OAuthState", "GET")]
public class OAuthState : IReturn<AuthState>
{
}

[Route("/Bangumi/RefreshOAuthToken", "POST")]
public class RefreshOAuthToken : IReturnVoid
{
}

[Route("/Bangumi/OAuth", "DELETE")]
public class DeAuth : IReturnVoid
{
}

[Route("/Bangumi/Redirect", "GET")]
public class Redirect : IReturnVoid
{
    public string prefix { get; set; } = string.Empty;
    public string user { get; set; } = string.Empty;
}

[Route("/Bangumi/OAuth", "GET")]
public class OAuth : IReturnVoid
{
    public string code { get; set; } = string.Empty;
    public string user { get; set; } = string.Empty;
}

[Route("/Bangumi/AccessToken", "POST")]
public class SetAccessToken : IReturnVoid
{
    public string token { get; set; } = string.Empty;
}

[Unauthenticated]
public class OAuthController(BangumiApi api, OAuthStore store, ILogger log, ISessionContext sessionContext)
    : IService, IRequiresRequest
{
    protected internal const string ApplicationId = "bgm16185f43c213d11c9";
    protected internal const string ApplicationSecret = "1b28040afd28882aecf23dcdd86be9f7";

    private static string? _oAuthPath;

    public IRequest Request { get; set; } = null!;

    public async Task<object?> Get(OAuthState oAuthState)
    {
        var user = sessionContext.GetUser(Request) ?? throw new ResourceNotFoundException();
        store.Load();
        var info = store.Get(user.Id);
        if (info == null)
        {
            return "null";
        }

        if (!info.ProfileLoaded && string.IsNullOrEmpty(info.Avatar))
        {
            // 仅在首次且资料缺失时拉取一次，失败也标记已尝试，避免每次打开配置页都重复请求。
            try
            {
                await info.GetProfile(api);
            }
            catch
            {
                // 忽略：资料不是授权必需项
            }
            info.ProfileLoaded = true;
            store.Save();
        }

        return new AuthState
        {
            id = info.UserId,
            effective = info.EffectiveTime,
            expire = info.ExpireTime,
            avatar = info.Avatar,
            nickname = info.NickName,
            url = info.ProfileUrl
        };
    }

    public async Task Post(RefreshOAuthToken refreshOAuthToken)
    {
        var user = await Task.Run(() => sessionContext.GetUser(Request)) ?? throw new ResourceNotFoundException();
        store.Load();
        var info = store.Get(user.Id) ?? throw new ResourceNotFoundException();
        await info.Refresh(api.GetHttpClient());
        await info.GetProfile(api);
        store.Save();
        PluginLog.Write("授权", "刷新令牌成功");
    }

    /// <summary>
    /// 手动填入 Access Token 授权。
    /// 用 token 向 BGM 换取身份信息，无法自动续期，因此 RefreshToken 置空。
    /// </summary>
    public async Task Post(SetAccessToken request)
    {
        var user = sessionContext.GetUser(Request) ?? throw new ResourceNotFoundException();
        if (string.IsNullOrWhiteSpace(request.token))
            throw new ArgumentException("Token 为空");

        using var formData = new FormUrlEncodedContent([
            new KeyValuePair<string, string>("access_token", request.token)
        ]);
        using var httpClient = api.GetHttpClient();
        var response = await httpClient.PostAsync($"{BangumiApi.BaseWebsiteUrl}/oauth/token_status", formData);
        var responseBody = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            var error = JsonSerializer.Deserialize<OAuthError>(responseBody, Constants.JsonSerializerOptions);
            throw new HttpRequestException(error?.ErrorDescription ?? $"Token 验证失败 ({(int)response.StatusCode}): {responseBody}");
        }

        var result = JsonSerializer.Deserialize<OAuthUser>(responseBody, Constants.JsonSerializerOptions)!;
        result.AccessToken = request.token;
        result.EffectiveTime = DateTime.Now;
        result.RefreshToken = "";
        // 手动填 Token 时顺带拉一次用户资料（头像/昵称），避免配置页每次打开都去请求。
        try
        {
            await result.GetProfile(api);
        }
        catch
        {
            // 忽略：资料不是授权必需项
        }
        result.ProfileLoaded = true;
        store.Load();
        store.Set(user.Id, result);
        store.Save();
        PluginLog.Write("授权", $"手动 Token 授权成功：{result.NickName ?? result.UserName}");
    }

    public void Delete(DeAuth deAuth)
    {
        var user = sessionContext.GetUser(Request) ?? throw new ResourceNotFoundException();
        store.Load();
        store.Delete(user.Id);
        store.Save();
        PluginLog.Write("授权", "取消授权");
    }

    public void Get(Redirect redirect)
    {
        _oAuthPath = $"{redirect.prefix}/Bangumi/OAuth";
        var redirectUri = Uri.EscapeDataString($"{_oAuthPath}?user={redirect.user}");
        var url = $"{BangumiApi.BaseWebsiteUrl}/oauth/authorize?client_id={ApplicationId}&redirect_uri={redirectUri}&response_type=code";
        Request.Response.Redirect(url);
    }

    public async Task MakeHtmlResp(string content)
    {
        var response = Request.Response;
        response.ContentType = "text/html";
        response.StatusCode = (int)HttpStatusCode.OK;

        var writer = response.OutputWriter;
        var bytes = Encoding.UTF8.GetBytes(content);
        await writer.WriteAsync(bytes);
        await response.CompleteAsync();
    }

    public async Task Get(OAuth oAuth)
    {
        var urlPrefix = _oAuthPath;
        if (urlPrefix == null)
        {
            await MakeHtmlResp("Please reopen the authorization page");
            return;
        }

        var formData = new FormUrlEncodedContent([
            new KeyValuePair<string, string>("grant_type", "authorization_code"),
            new KeyValuePair<string, string>("client_id", ApplicationId),
            new KeyValuePair<string, string>("client_secret", ApplicationSecret),
            new KeyValuePair<string, string>("code", oAuth.code),
            new KeyValuePair<string, string>("redirect_uri", $"{urlPrefix}?user={oAuth.user}")
        ]);
        using var httpClient = api.GetHttpClient();
        using var response = await httpClient.PostAsync($"{BangumiApi.BaseWebsiteUrl}/oauth/access_token", formData);
        var isFailed = !response.IsSuccessStatusCode;
        var responseBody = await response.Content.ReadAsStringAsync();
        try
        {
            if (isFailed)
            {
                await MakeHtmlResp(responseBody);
                return;
            }

            var result = JsonSerializer.Deserialize<OAuthUser>(responseBody, Constants.JsonSerializerOptions)!;
            result.EffectiveTime = DateTime.Now;
            await result.GetProfile(api);
            log.Info($"UserName: {result.NickName}, ProfileUrl: {result.ProfileUrl}");
            store.Load();
            store.Set(oAuth.user, result);
            store.Save();
            PluginLog.Write("授权", $"OAuth 授权成功：{result.NickName}");
        }
        catch (Exception e)
        {
            log.Error(e.Message);
            await MakeHtmlResp($"Failed to handle bangumi callback: {e.Message}");
            return;
        }

        await MakeHtmlResp("<script>window.opener.postMessage('BANGUMI-OAUTH-COMPLETE'); window.close()</script>");
    }
}
