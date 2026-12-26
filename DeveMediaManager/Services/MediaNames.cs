namespace DeveMediaManager.Services;

/// <summary>Makes what different services call the same thing comparable.</summary>
public static class MediaNames
{
    /// <summary>
    /// The last folder and the file name. Services see the same files under different paths, because every container
    /// mounts them somewhere else, but this part is always the same.
    /// </summary>
    public static string? FileKey(string? path)
    {
        var parts = path?.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return parts is { Length: >= 2 } ? $"{parts[^2]}/{parts[^1]}".ToLowerInvariant() : null;
    }

    public static string? LastFolder(string? path) => path?.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.ToLowerInvariant();

    /// <summary>The height of a video, from texts such as "1080p", "4k", "sd" and "1920x800".</summary>
    public static int? Resolution(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.ToLowerInvariant().TrimEnd('p', 'i');
        if (text is "4k") return 2160;
        if (text is "8k") return 4320;
        if (text is "sd") return 480;
        var size = text.Split('x');
        if (size.Length == 2 && int.TryParse(size[0], out var width) && int.TryParse(size[1], out var height))
        {
            // Wide movies have black bars cut off, so the width says more than the height: 1920x800 is still 1080p.
            return width > 2600 || height > 1500 ? 2160 : width > 1500 || height > 800 ? 1080 : width > 1100 || height > 600 ? 720 : height > 500 ? 576 : 480;
        }

        return int.TryParse(text, out var lines) && lines > 0 ? lines : null;
    }

    public static string? Codec(string? codec) => codec?.ToLowerInvariant() switch
    {
        null or "" => null,
        "x265" or "h265" or "hevc" => "H.265",
        "x264" or "h264" or "avc" => "H.264",
        "av1" => "AV1",
        "mpeg2video" or "mpeg2" => "MPEG-2",
        "mpeg4" or "xvid" or "divx" => "MPEG-4",
        "vc1" => "VC-1",
        "vp9" => "VP9",
        _ => codec.ToUpperInvariant()
    };
}
