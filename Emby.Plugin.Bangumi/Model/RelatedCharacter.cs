using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using MediaBrowser.Controller.Entities;
using PersonEntityType = MediaBrowser.Model.Entities.PersonType;

namespace Emby.Plugin.Bangumi.Model;

public class RelatedCharacter
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public CharacterType Type { get; set; }

    public Dictionary<string, string>? Images { get; set; }

    [JsonIgnore]
    public string? DefaultImage => Images?.GetValueOrDefault("large");

    public string Relation { get; set; } = "";

    public IEnumerable<Person>? Actors { get; set; } = [];

    public IEnumerable<PersonInfo> ToPersonInfos()
    {
        if (Actors == null)
            return [];
        return Actors.Select(actor =>
        {
            var info = new PersonInfo
            {
                Name = actor.Name,
                Role = Name,
                ImageUrl = actor.DefaultImage,
                Type = PersonEntityType.Actor
            };
            info.ProviderIds.Add(Constants.ProviderName, $"{actor.Id}");
            return info;
        });
    }
}
