using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugin.Bangumi.Archive.Data;
using Emby.Plugin.Bangumi.Archive.Relation;

namespace Emby.Plugin.Bangumi.Archive;

/// <summary>
/// 离线数据库目录与各数据/关系索引的入口。路径由外部传入（无 Jellyfin 依赖）。
/// </summary>
public class ArchiveData
{
    internal readonly string BasePath;

    internal readonly string TempPath;

    private string VersionPath => Path.Join(BasePath, "version.json");

    private readonly SubjectCharacterRelation _subjectCharacterRelation;
    private readonly SubjectRelations _subjectRelations;
    private readonly SubjectEpisodeRelation _subjectEpisodeRelation;
    private readonly SubjectPersonRelation _subjectPersonRelation;

    public ArchiveData(string basePath)
    {
        BasePath = basePath;
        TempPath = Path.Join(basePath, "temp");
        _subjectCharacterRelation = new SubjectCharacterRelation(this);
        _subjectRelations = new SubjectRelations(this);
        _subjectEpisodeRelation = new SubjectEpisodeRelation(this);
        _subjectPersonRelation = new SubjectPersonRelation(this);
    }

    public async Task<bool> IsCurrent(ArchiveVersion version, CancellationToken token = default)
    {
        if (!Stores.All(store => store.Exists()) || !SubjectCharacterRelation.Exists() ||
            !SubjectRelations.Exists() || !SubjectEpisodeRelation.Exists() || !SubjectPersonRelation.Exists())
            return false;
        try
        {
            await using var stream = File.OpenRead(VersionPath);
            var current = await JsonSerializer.DeserializeAsync<ArchiveVersion>(stream, cancellationToken: token);
            // 只按数据版本 Id 与索引版本判断，避免 UpdateTime/Size 变化导致每次都重新下载。
            return current != null && current.Id == version.Id && current.IndexVersion == version.IndexVersion;
        }
        catch (IOException)
        {
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public bool IsReady()
    {
        return File.Exists(VersionPath) &&
               Stores.All(store => store.Exists()) &&
               SubjectCharacterRelation.Exists() &&
               SubjectRelations.Exists() &&
               SubjectEpisodeRelation.Exists() &&
               SubjectPersonRelation.Exists();
    }

    /// <summary>
    /// 旧版本存档的 version.json 没有条目统计；升级后后台补一次计数（只读行数，不重新下载）。
    /// </summary>
    public async Task RecountAsync(CancellationToken token = default)
    {
        var version = await ReadVersion(token);
        if (version == null) return;
        if (version.SubjectCount > 0 || version.EpisodeCount > 0 || version.PersonCount > 0 || version.CharacterCount > 0)
            return;

        int CountFile(string name)
        {
            var path = Path.Join(BasePath, name);
            if (!File.Exists(path)) return 0;
            var count = 0;
            using var reader = new StreamReader(path);
            while (reader.ReadLine() != null)
            {
                token.ThrowIfCancellationRequested();
                count++;
            }
            return count;
        }

        var updated = version with
        {
            SubjectCount = CountFile("subject.jsonlines"),
            EpisodeCount = CountFile("episode.jsonlines"),
            PersonCount = CountFile("person.jsonlines"),
            CharacterCount = CountFile("character.jsonlines")
        };
        await SaveVersion(updated, token);
    }

    public async Task<ArchiveVersion?> ReadVersion(CancellationToken token = default)
    {
        if (!File.Exists(VersionPath))
            return null;
        try
        {
            await using var stream = File.OpenRead(VersionPath);
            return await JsonSerializer.DeserializeAsync<ArchiveVersion>(stream, cancellationToken: token);
        }
        catch
        {
            return null;
        }
    }

    public async Task CleanupObsoleteIndexes(ArchiveVersion version, CancellationToken token = default)
    {
        if (!await IsCurrent(version, token)) return;

        // 只清理明确被替代的旧索引，保留未知文件。
        string[] obsoleteFiles = ["subject_person.map", "subject_relation.map"];
        foreach (var fileName in obsoleteFiles)
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Join(BasePath, fileName);
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    public void InvalidateVersion()
    {
        if (!File.Exists(VersionPath)) return;
        Directory.CreateDirectory(TempPath);
        File.Move(VersionPath, Path.Join(TempPath, Path.GetRandomFileName()));
    }

    public async Task SaveVersion(ArchiveVersion version, CancellationToken token = default)
    {
        Directory.CreateDirectory(BasePath);
        var tempPath = Path.Join(BasePath, Path.GetRandomFileName());
        await using (var stream = File.Create(tempPath))
        {
            await JsonSerializer.SerializeAsync(stream, version, cancellationToken: token);
            await stream.FlushAsync(token);
        }
        token.ThrowIfCancellationRequested();
        File.Move(tempPath, VersionPath, true);
    }

    public void ResetRelations()
    {
        _subjectCharacterRelation.Reset();
        _subjectRelations.Reset();
        _subjectEpisodeRelation.Reset();
        _subjectPersonRelation.Reset();
    }

    public ICollection<IArchiveStore> Stores =>
    [
        Character,
        Subject,
        Episode,
        Person
    ];

    public ArchiveStore<Character> Character => new(BasePath, "character.jsonlines");

    public ArchiveStore<Subject> Subject => new(BasePath, "subject.jsonlines");

    public ArchiveStore<Episode> Episode => new(BasePath, "episode.jsonlines");

    public ArchiveStore<Person> Person => new(BasePath, "person.jsonlines");

    public SubjectCharacterRelation SubjectCharacterRelation => _subjectCharacterRelation;

    public SubjectRelations SubjectRelations => _subjectRelations;

    public SubjectEpisodeRelation SubjectEpisodeRelation => _subjectEpisodeRelation;

    public SubjectPersonRelation SubjectPersonRelation => _subjectPersonRelation;
}
