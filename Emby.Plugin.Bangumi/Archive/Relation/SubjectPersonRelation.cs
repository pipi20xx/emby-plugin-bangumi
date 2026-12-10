using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugin.Bangumi.Archive.Data;

namespace Emby.Plugin.Bangumi.Archive.Relation;

/// <summary>条目 → 人物/职员（含职位）。</summary>
public class SubjectPersonRelation
{
    private const string FileName = "subject_person.v2.map";

    private readonly ArchiveData _archive;
    private readonly Dictionary<int, List<RelatedPerson>> _mapping = new();

    private bool _initialized;

    public SubjectPersonRelation(ArchiveData archive)
    {
        _archive = archive;
    }

    private string FilePath => Path.Join(_archive.BasePath, FileName);

    public bool Exists() => File.Exists(FilePath);

    public void Reset()
    {
        _initialized = false;
        _mapping.Clear();
    }

    public async Task GenerateIndex(ZipArchive zipStream, CancellationToken token)
    {
        _mapping.Clear();
        var entry = zipStream.GetEntry("subject-persons.jsonlines");
        if (entry == null)
        {
            _initialized = true;
            return;
        }

        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (await reader.ReadLineAsync() is { } line)
        {
            token.ThrowIfCancellationRequested();
            var item = JsonSerializer.Deserialize<RelatedPersonRaw>(line, Constants.JsonSerializerOptions);
            if (item == null) continue;
            if (!_mapping.ContainsKey(item.SubjectId))
                _mapping.Add(item.SubjectId, []);
            _mapping[item.SubjectId].Add(item);
        }

        await Save();
        _initialized = true;
    }

    public async Task<bool> Ready()
    {
        await Load();
        return _mapping.Count > 0;
    }

    public async Task<IEnumerable<Model.RelatedPerson>> Get(int subjectId, CancellationToken token = default)
    {
        await Load();
        if (!_mapping.TryGetValue(subjectId, out var rawList)) return [];

        var relatedPersons = new List<Model.RelatedPerson>();
        foreach (var relatedPerson in rawList)
            relatedPersons.Add(await relatedPerson.ToRelatedPerson(_archive, token));

        return relatedPersons;
    }

    private async Task Load()
    {
        if (_initialized) return;
        _initialized = true;

        if (!File.Exists(FilePath)) return;
        await using var fileStream = File.OpenRead(FilePath);
        using var reader = new BinaryReader(fileStream);
        while (reader.BaseStream.Position < reader.BaseStream.Length)
        {
            var subjectId = reader.ReadInt32();
            var personId = reader.ReadInt32();
            var position = reader.ReadInt16();
            var appearEps = JsonSerializer.Deserialize<JsonElement?>(reader.ReadString());

            if (!_mapping.ContainsKey(subjectId))
                _mapping.Add(subjectId, []);

            _mapping[subjectId].Add(new RelatedPerson
            {
                PersonId = personId,
                Position = position,
                AppearEps = appearEps
            });
        }
    }

    private async Task Save()
    {
        var tempFileName = Path.GetRandomFileName();
        var tempFilePath = Path.Join(_archive.TempPath, tempFileName);
        await using (var outStream = File.OpenWrite(tempFilePath))
        await using (var writer = new BinaryWriter(outStream))
        {
            foreach (var (subjectId, relatedPersons) in _mapping)
            foreach (var relatedPerson in relatedPersons)
            {
                writer.Write(subjectId);
                writer.Write(relatedPerson.PersonId);
                writer.Write(relatedPerson.Position);
                writer.Write(JsonSerializer.Serialize(relatedPerson.AppearEps));
            }

            writer.Flush();
            await outStream.FlushAsync();
        }

        if (File.Exists(FilePath))
            File.Move(FilePath, Path.Join(_archive.TempPath, Path.GetRandomFileName()), true);
        File.Move(tempFilePath, FilePath, true);
    }
}
