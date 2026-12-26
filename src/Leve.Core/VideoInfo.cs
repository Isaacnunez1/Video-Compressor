using System.Globalization;
using System.Text.Json;

namespace Leve.Core;

/// <summary>What ffprobe says about a video.</summary>
/// <param name="Duration">Seconds, or null when the file doesn't say (some screen recordings).</param>
/// <param name="HdrTransfer">The HDR curve (smpte2084 or arib-std-b67), or null for ordinary video.</param>
/// <param name="AudioChannels">0 when there is no sound.</param>
public sealed record VideoInfo(int Index, int Width, int Height, double Fps, double? Duration, string? HdrTransfer, int AudioChannels)
{
    public static VideoInfo Parse(string ffprobeJson)
    {
        using var doc = JsonDocument.Parse(ffprobeJson);
        var root = doc.RootElement;
        var streams = root.TryGetProperty("streams", out var s) ? s.EnumerateArray().ToList() : [];
        // Cover art is stored as a video stream too; skip it.
        var video = streams.FirstOrDefault(x => Text(x, "codec_type") == "video" && !IsCover(x));
        if (video.ValueKind == JsonValueKind.Undefined) throw new CompressException("This file has no video in it.");
        var audio = streams.FirstOrDefault(x => Text(x, "codec_type") == "audio");
        var transfer = Text(video, "color_transfer");
        var format = root.TryGetProperty("format", out var f) ? f : default;
        return new VideoInfo(
            video.GetProperty("index").GetInt32(),
            video.GetProperty("width").GetInt32(),
            video.GetProperty("height").GetInt32(),
            Number(Text(video, "avg_frame_rate")) ?? 30,
            Number(Text(format, "duration")) ?? Number(Text(video, "duration")),
            transfer is "smpte2084" or "arib-std-b67" ? transfer : null,
            audio.ValueKind == JsonValueKind.Undefined ? 0
                : audio.TryGetProperty("channels", out var c) && c.TryGetInt32(out var n) && n > 0 ? n : 2);
    }

    private static bool IsCover(JsonElement stream) =>
        stream.TryGetProperty("disposition", out var d) && d.TryGetProperty("attached_pic", out var p) && p.GetInt32() == 1;

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>"12.5" or "30000/1001"; null for anything that isn't above zero.</summary>
    private static double? Number(string? text)
    {
        if (text is null) return null;
        var parts = text.Split('/');
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return null;
        if (parts.Length > 1)
        {
            if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var bottom) || bottom == 0) return null;
            value /= bottom;
        }
        return value > 0 && double.IsFinite(value) ? value : null;
    }
}
