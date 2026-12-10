using System;
using System.IO;

namespace Emby.Plugin.Bangumi.Utils;

/// <summary>
/// 解析图片的 MIME 类型：优先用响应头，缺失或非图片时按 URL 扩展名兜底（默认 image/jpeg）。
/// 用于 DynamicImageResponse，避免部分 CDN 不返回 Content-Type 时 Emby 无法保存图片。
/// </summary>
public static class ImageMimeHelper
{
    public static string Resolve(string? contentTypeMediaType, string? url)
    {
        if (!string.IsNullOrWhiteSpace(contentTypeMediaType) &&
            contentTypeMediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            return contentTypeMediaType;

        var path = (url ?? "").Split('?')[0];
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".avif" => "image/avif",
            _ => "image/jpeg"
        };
    }
}
