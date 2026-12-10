using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugin.Bangumi.Archive.Data;

namespace Emby.Plugin.Bangumi.Archive.Relation;

/// <summary>条目 → 剧集 id 列表。</summary>
public class SubjectEpisodeRelation
{
    private const string FileName = "subject_episode.map";

    private readonly ArchiveData _archive;
    private readonly Dictionary<int, List<int>> _mapping = new();

    private bool _initialized;

    public SubjectEpisodeRelation(ArchiveData archive)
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

    public async Task GenerateIndex(CancellationToken token)
    {
        _mapping.Clear();
        foreach (var episode in _archive.Episode.Enumerate())
        {
            token.ThrowIfCancellationRequested();
            if (!_mapping.ContainsKey(episode.ParentId))
                _mapping[episode.ParentId] = [];
            _mapping[episode.ParentId].Add(episode.Id);
        }

        await Save();
        _initialized = true;
    }

    public async Task<bool> Ready()
    {
        await Load();
        return _mapping.Count > 0;
    }

    public async Task<IEnumerable<Episode>> GetEpisodes(int subjectId, CancellationToken token = default)
    {
        await Load();
        if (!_mapping.TryGetValue(subjectId, out var idList)) return [];
        var list = new List<Episode>();
        foreach (var id in idList)
        {
            var episode = await _archive.Episode.FindById(id, token);
            if (episode != null)
                list.Add(episode);
        }

        return list;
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
            var episodeCount = reader.ReadUInt16();
            var episodeIdList = new List<int>(episodeCount);
            for (var i = 0; i < episodeCount; i++)
                episodeIdList.Add(reader.ReadInt32());

            _mapping[subjectId] = episodeIdList;
        }
    }

    private async Task Save()
    {
        var tempFileName = Path.GetRandomFileName();
        var tempFilePath = Path.Join(_archive.TempPath, tempFileName);
        await using (var outStream = File.OpenWrite(tempFilePath))
        await using (var writer = new BinaryWriter(outStream))
        {
            foreach (var (subjectId, episodeIdList) in _mapping)
            {
                writer.Write(subjectId);
                writer.Write((ushort)episodeIdList.Count);
                foreach (var episodeId in episodeIdList)
                    writer.Write(episodeId);
            }

            writer.Flush();
            await outStream.FlushAsync();
        }

        if (File.Exists(FilePath))
            File.Move(FilePath, Path.Join(_archive.TempPath, Path.GetRandomFileName()), true);
        File.Move(tempFilePath, FilePath, true);
    }
}
