using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugin.Bangumi.Archive.Data;

namespace Emby.Plugin.Bangumi.Archive.Relation;

/// <summary>条目关联（前传/续集/衍生等），从 subject-relations.jsonlines 生成二进制映射。</summary>
public class SubjectRelations
{
    private const string FileName = "subject_relation.v2.map";

    private readonly ArchiveData _archive;
    private readonly Dictionary<int, List<RelatedSubject>> _mapping = new();

    private bool _initialized;

    public SubjectRelations(ArchiveData archive)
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
        var entry = zipStream.GetEntry("subject-relations.jsonlines");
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
            var item = JsonSerializer.Deserialize<RelatedSubjectRaw>(line, Constants.JsonSerializerOptions);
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

    public async Task<IEnumerable<Model.RelatedSubject>> Get(int subjectId, CancellationToken token = default)
    {
        await Load();
        if (!_mapping.TryGetValue(subjectId, out var rawList)) return [];

        var relatedSubjects = new List<Model.RelatedSubject>();
        foreach (var relatedSubject in rawList.OrderBy(item => item.Order))
            relatedSubjects.Add(await relatedSubject.ToRelatedSubject(_archive, token));

        return relatedSubjects;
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
            var relatedSubjectId = reader.ReadInt32();
            var relationType = reader.ReadInt16();
            var order = reader.ReadInt32();

            if (!_mapping.ContainsKey(subjectId))
                _mapping.Add(subjectId, []);

            _mapping[subjectId].Add(new RelatedSubject
            {
                RelatedSubjectId = relatedSubjectId,
                RelationType = relationType,
                Order = order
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
            foreach (var (subjectId, relatedSubjects) in _mapping)
            foreach (var relatedSubject in relatedSubjects)
            {
                writer.Write(subjectId);
                writer.Write(relatedSubject.RelatedSubjectId);
                writer.Write(relatedSubject.RelationType);
                writer.Write(relatedSubject.Order);
            }

            writer.Flush();
            await outStream.FlushAsync();
        }

        if (File.Exists(FilePath))
            File.Move(FilePath, Path.Join(_archive.TempPath, Path.GetRandomFileName()), true);
        File.Move(tempFilePath, FilePath, true);
    }
}
