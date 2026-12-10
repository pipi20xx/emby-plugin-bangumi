using System;

namespace Emby.Plugin.Bangumi.Archive;

// 当已有离线库需要重建本地索引时，递增 IndexVersion。
public sealed record ArchiveVersion(long Id, DateTime UpdateTime, long Size, int IndexVersion = 1,
    int SubjectCount = 0, int EpisodeCount = 0, int PersonCount = 0, int CharacterCount = 0);
