using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.Plugin.Bangumi.OAuth;

public partial class OAuthUser
{
    [JsonPropertyName("avatar")]
    public string? Avatar { get; set; }

    [JsonPropertyName("nickName")]
    public string? NickName { get; set; }

    [JsonPropertyName("profileUrl")]
    public string? ProfileUrl { get; set; }

    [JsonIgnore]
    public bool Expired => ExpireTime < DateTime.Now;

    /// <summary>
    /// 是否已尝试拉取过用户资料（头像/昵称）。避免每次打开配置页都因头像为空而重复请求 Bangumi。
    /// </summary>
    [JsonPropertyName("profileLoaded")]
    public bool ProfileLoaded { get; set; }

    public async Task GetProfile(BangumiApi api, CancellationToken cancellationToken = default)
    {
        var user = await api.GetAccountInfo(AccessToken, cancellationToken);
        if (user == null)
            return;
        Avatar = user.UserAvatar.Large;
        NickName = user.NickName;
        ProfileUrl = user.URL;
        ProfileLoaded = true;
    }

    public async Task Refresh(HttpClient httpClient, CancellationToken cancellationToken = default)
    {
        using var formData = new FormUrlEncodedContent([
            new KeyValuePair<string, string>("grant_type", "refresh_token"),
            new KeyValuePair<string, string>("client_id", OAuthController.ApplicationId),
            new KeyValuePair<string, string>("client_secret", OAuthController.ApplicationSecret),
            new KeyValuePair<string, string>("refresh_token", RefreshToken)
        ]!);

        var response = await httpClient.PostAsync($"{BangumiApi.BaseWebsiteUrl}/oauth/access_token", formData, cancellationToken);
        var isFailed = !response.IsSuccessStatusCode;
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        if (isFailed)
        {
            var error = JsonSerializer.Deserialize<OAuthError>(responseBody, Constants.JsonSerializerOptions)!;
            throw new HttpRequestException(error.ErrorDescription);
        }

        var newUser = JsonSerializer.Deserialize<OAuthUser>(responseBody, Constants.JsonSerializerOptions)!;
        AccessToken = newUser.AccessToken;
        RefreshToken = newUser.RefreshToken;
        ExpireTime = newUser.ExpireTime;
        EffectiveTime = DateTime.Now;
    }
}