using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugin.Bangumi.Archive.Data;
using Emby.Plugin.Bangumi.Model;

namespace Emby.Plugin.Bangumi.Archive.Relation;

/// <summary>条目 → 角色 → 声优（演员）。</summary>
public class SubjectCharacterRelation
{
    private readonly ArchiveData _archive;

    public SubjectCharacterRelation(ArchiveData archive)
    {
        _archive = archive;
    }

    private string FilePath => Path.Join(_archive.BasePath, "subject_character.v1.map");

    public bool Exists() => File.Exists(FilePath);

    public void Reset()
    {
        // 该实现每次查询直接读文件，无内存缓存，Reset 无需处理。
    }

    public async Task GenerateIndex(ZipArchive zip, CancellationToken token)
    {
        var charactersEntry = zip.GetEntry("subject-characters.jsonlines");
        var actorsEntry = zip.GetEntry("person-characters.jsonlines");
        if (charactersEntry == null || actorsEntry == null) return;

        var actors = new Dictionary<(int Subject, int Character), List<int>>();
        using (var stream = actorsEntry.Open())
        using (var reader = new StreamReader(stream))
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                token.ThrowIfCancellationRequested();
                var row = JsonSerializer.Deserialize<ActorRow>(line, Constants.JsonSerializerOptions);
                if (row == null) continue;
                var key = (row.SubjectId, row.CharacterId);
                if (!actors.TryGetValue(key, out var ids)) actors[key] = ids = [];
                if (!ids.Contains(row.PersonId)) ids.Add(row.PersonId);
            }
        }

        var rows = new List<CharacterRow>();
        using (var stream = charactersEntry.Open())
        using (var reader = new StreamReader(stream))
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                token.ThrowIfCancellationRequested();
                var row = JsonSerializer.Deserialize<CharacterRow>(line, Constants.JsonSerializerOptions);
                if (row != null) rows.Add(row);
            }
        }

        var tempPath = Path.Join(_archive.TempPath, Path.GetRandomFileName());
        await using (var output = File.Create(tempPath))
        using (var writer = new BinaryWriter(output))
        {
            foreach (var row in rows.OrderBy(row => row.SubjectId).ThenBy(row => row.Type).ThenBy(row => row.Order))
            {
                token.ThrowIfCancellationRequested();
                writer.Write(row.SubjectId);
                writer.Write(row.CharacterId);
                writer.Write(row.Type);
                var ids = actors.GetValueOrDefault((row.SubjectId, row.CharacterId)) ?? [];
                writer.Write(ids.Count);
                foreach (var id in ids) writer.Write(id);
            }
        }
        File.Move(tempPath, FilePath, true);
    }

    // 老库或不完整记录返回 null，触发在线兜底。
    public async Task<IEnumerable<RelatedCharacter>?> Get(int subjectId, CancellationToken token = default)
    {
        if (!File.Exists(FilePath)) return null;
        var result = new List<RelatedCharacter>();
        using var reader = new BinaryReader(File.OpenRead(FilePath));
        while (reader.BaseStream.Position < reader.BaseStream.Length)
        {
            token.ThrowIfCancellationRequested();
            var currentSubject = reader.ReadInt32();
            if (currentSubject > subjectId) break;
            var characterId = reader.ReadInt32();
            var type = reader.ReadInt32();
            var count = reader.ReadInt32();
            if (currentSubject != subjectId)
            {
                reader.BaseStream.Seek((long)count * sizeof(int), SeekOrigin.Current);
                continue;
            }
            var character = await _archive.Character.FindById(characterId, token);
            if (character == null || character.Id != characterId) return null;
            var people = new List<Model.Person>();
            for (var i = 0; i < count; i++)
            {
                var personId = reader.ReadInt32();
                var person = await _archive.Person.FindById(personId, token);
                if (person == null || person.Id != personId) return null;
                people.Add(new Model.Person
                {
                    Id = person.Id, Name = person.Name, Type = person.Type, Career = person.Career
                });
            }
            result.Add(new RelatedCharacter
            {
                Id = character.Id,
                Name = character.Name,
                Type = character.Role,
                Relation = type switch { 1 => "主角", 2 => "配角", 3 => "客串", _ => "" },
                Actors = people,
                InfoBox = character.ToInfoBox()
            });
        }
        return result.Count > 0 ? result : null;
    }

    private sealed class CharacterRow
    {
        [JsonPropertyName("subject_id")]
        public int SubjectId { get; set; }

        [JsonPropertyName("character_id")]
        public int CharacterId { get; set; }

        [JsonPropertyName("type")]
        public int Type { get; set; }

        [JsonPropertyName("order")]
        public int Order { get; set; }
    }

    private sealed class ActorRow
    {
        [JsonPropertyName("subject_id")]
        public int SubjectId { get; set; }

        [JsonPropertyName("character_id")]
        public int CharacterId { get; set; }

        [JsonPropertyName("person_id")]
        public int PersonId { get; set; }

        [JsonPropertyName("summary")]
        public string Summary { get; set; } = "";
    }
}
