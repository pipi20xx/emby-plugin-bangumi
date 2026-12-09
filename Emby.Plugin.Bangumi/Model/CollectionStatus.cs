using System.Collections.Generic;

namespace Emby.Plugin.Bangumi.Model;

public class CollectionStatus
{
    public CollectionType? Type { get; set; }

    public int? Rate { get; set; }

    public string? Comment { get; set; }

    public bool? Private { get; set; }

    public IEnumerable<string>? Tags { get; set; }
}
