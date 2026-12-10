using System.Text.Json.Serialization;
using Emby.Plugin.Bangumi.Model;

namespace Emby.Plugin.Bangumi.Archive.Data;

public class Character
{
    [JsonPropertyName("comments")]
    public int Comments { get; set; }

    [JsonPropertyName("collects")]
    public int Collects { get; set; }

    [JsonPropertyName("role")]
    public CharacterType Role { get; set; }

    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("infobox")]
    public string RawInfoBox { get; set; } = "";

    [JsonPropertyName("summary")]
    public string Summary { get; set; } = "";
}
