using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.Plugin.Bangumi.Archive.Data;

public class RelatedSubject
{
    [JsonPropertyName("order")]
    public int Order { get; set; }

    [JsonPropertyName("related_subject_id")]
    public int RelatedSubjectId { get; set; }

    [JsonPropertyName("relation_type")]
    public short RelationType { get; set; }

    public async Task<Model.RelatedSubject> ToRelatedSubject(ArchiveData archive, CancellationToken token = default)
    {
        var subject = await archive.Subject.FindById(RelatedSubjectId, token);

        return new Model.RelatedSubject
        {
            Id = RelatedSubjectId,
            Type = subject?.Type ?? default,
            OriginalNameRaw = subject?.OriginalName ?? "",
            ChineseNameRaw = subject?.ChineseName,

            // https://github.com/bangumi/common/blob/master/subject_relations.yml
            Relation = RelationType switch
            {
                1 => "改编",
                2 => "前传",
                3 => "续集",
                4 => "总集篇",
                5 => "全集",
                6 => "番外篇",
                7 => "角色出演",
                8 => "相同世界观",
                9 => "不同世界观",
                10 => "不同演绎",
                11 => "衍生",
                12 => "主线故事",
                14 => "联动",
                99 => "其他",
                1002 => "系列",
                1003 => "单行本",
                1004 => "画集",
                1005 => "前传",
                1006 => "续集",
                1007 => "番外篇",
                1008 => "主线故事",
                1010 => "不同版本",
                1011 => "角色出演",
                1012 => "相同世界观",
                1013 => "不同世界观",
                1014 => "联动",
                1099 => "其他",
                3001 => "原声集",
                3002 => "角色歌",
                3003 => "片头曲",
                3004 => "片尾曲",
                3005 => "插入歌",
                3006 => "印象曲",
                3007 => "广播剧",
                3099 => "其他",
                4002 => "前传",
                4003 => "续集",
                4006 => "外传",
                4007 => "角色出演",
                4008 => "相同世界观",
                4009 => "不同世界观",
                4010 => "不同演绎",
                4011 => "不同版本",
                4012 => "主线故事",
                4013 => "主版本",
                4014 => "联动",
                4015 => "扩展包",
                4016 => "合集",
                4017 => "收录作品",
                4099 => "其他",
                _ => null
            }
        };
    }
}

public class RelatedSubjectRaw : RelatedSubject
{
    [JsonPropertyName("subject_id")]
    public int SubjectId { get; set; }
}
