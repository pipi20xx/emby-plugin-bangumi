using System.Collections.Generic;
using System.Linq;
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

    public CharacterType Type { get; set; }

    public Dictionary<string, string>? Images { get; set; }

    [JsonIgnore]
    public string? DefaultImage => Images?.GetValueOrDefault("large");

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
            if (!string.IsNullOrWhiteSpace(ChineseNameRaw))
                return ChineseNameRaw;
            var chineseName = InfoBox?.Get("简体中文名");
            return string.IsNullOrWhiteSpace(chineseName) ? null : chineseName;
        }
    }

    [JsonIgnore]
    public string DisplayName => ChineseName ?? Name;

    public string Relation { get; set; } = "";

    public IEnumerable<Person>? Actors { get; set; } = [];

    public IEnumerable<PersonInfo> ToPersonInfos()
    {
        if (Actors == null || Relation is not ("主角" or "配角"))
            return [];
        return Actors.Select(actor =>
        {
            var info = new PersonInfo
            {
                Name = DisplayName,
                Role = actor.Name,
                ImageUrl = DefaultImage,
                Type = PersonEntityType.Actor
            };
            info.ProviderIds.Add(Constants.ProviderName, $"{actor.Id}");
            info.ProviderIds.Add(Constants.CharacterProviderName, $"{Id}");
            return info;
        });
    }
}
