using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaBrowser.Controller.Entities;
using PersonEntityType = MediaBrowser.Model.Entities.PersonType;

namespace Emby.Plugin.Bangumi.Model;

public class RelatedCharacter
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    [JsonPropertyName("name_cn")]
    public string? ChineseNameRaw { get; set; }

    [JsonPropertyName("nameCN")]
    public string? ChineseNameAlt { get; set; }

    public CharacterType Type { get; set; }

    public Dictionary<string, string>? Images { get; set; }

    [JsonIgnore]
    public string? DefaultImage => Images?.GetValueOrDefault("large") ?? Images?.GetValueOrDefault("medium");

    [JsonPropertyName("infobox")]
    public JsonElement? JsonInfoBox
    {
        get => null;
        set => InfoBox = InfoBox.ParseJson(value!.Value);
    }

    [JsonIgnore]
    public InfoBox? InfoBox { get; set; }

    [JsonIgnore]
    public string? ChineseName
    {
        get
        {
            foreach (var value in new[]
                     {
                         ChineseNameRaw,
                         ChineseNameAlt,
                         InfoBox?.Get("简体中文名"),
                         InfoBox?.Get("中文名"),
                         InfoBox?.Get("简体中文名/中文名")
                     })
            {
                if (string.IsNullOrWhiteSpace(value))
                    continue;
                var first = value.Split('\n', 2)[0].Trim();
                if (!string.IsNullOrWhiteSpace(first))
                    return WebUtility.HtmlDecode(first);
            }
            return null;
        }
    }

    [JsonIgnore]
    public string DisplayName => WebUtility.HtmlDecode(ChineseName ?? Name);

    public string Relation { get; set; } = "";

    public IEnumerable<Person>? Actors { get; set; } = [];

    public IEnumerable<PersonInfo> ToPersonInfos()
    {
        if (Relation is not ("主角" or "配角"))
            return [];
        var actor = Actors?.FirstOrDefault();
        var info = new PersonInfo
        {
            Name = DisplayName,
            Role = string.IsNullOrEmpty(actor?.Name) ? "" : $"CV {WebUtility.HtmlDecode(actor!.Name)}",
            ImageUrl = DefaultImage ?? actor?.DefaultImage,
            Type = PersonEntityType.Actor
        };
        // 只挂角色 ID。不能挂声优的 Bangumi ProviderId，否则 PersonProvider 会用声优名覆盖这里的角色名。
        info.ProviderIds.Add(Constants.CharacterProviderName, $"{Id}");
        return [info];
    }
}
