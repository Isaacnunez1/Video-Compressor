using System.Globalization;

namespace Leve.Core;

/// <summary>The bitrates and picture size that fit a video under a target size.</summary>
public sealed record SizePlan(double VideoKbps, int AudioKbps, int MaxHeight)
{
    private const double MinVideoKbps = 40;
    private const double Overhead = 0.97; // 3% for the MP4 container
    private static readonly int[] Heights = [2160, 1440, 1080, 720, 480, 360];

    public static SizePlan For(VideoInfo info, Options options)
    {
        var size = options.SizeMb!.Value;
        if (info.Duration is not { } duration)
            throw new CompressException("This video doesn't say how long it is, so it can't be fitted to a size. Pick a quality instead.");

        var total = size * 8000 / duration * Overhead;
        var audio = info.AudioChannels == 0 ? 0 : new[] { 128, 96, 64 }.FirstOrDefault(a => a <= total * 0.15, 32);
        var video = total - audio;
        if (video < MinVideoKbps)
        {
            var smallest = (MinVideoKbps + (audio > 0 ? 32 : 0)) * duration / 8000 / Overhead * 1.1;
            throw new CompressException(string.Create(CultureInfo.InvariantCulture,
                $"{size:0.##} MB is too small for a video this long. Try at least {Math.Ceiling(smallest * 10) / 10:0.0} MB."));
        }

        var shorter = Math.Min(info.Width, info.Height);
        var longer = Math.Max(info.Width, info.Height);
        if (options.MaxHeight is { } chosen) return new SizePlan(video, audio, chosen);

        // With too few bits for each pixel, a smaller picture looks better than a blocky one.
        var enough = options.Codec == Codec.H264 ? 0.04 : 0.025;
        var fps = Math.Min(info.Fps, 60);
        var height = shorter;
        foreach (var candidate in Heights.Where(h => h < shorter).Prepend(shorter))
        {
            height = candidate;
            var pixels = (double)candidate * candidate * longer / shorter;
            if (video * 1000 / (pixels * fps) >= enough) break;
        }
        return new SizePlan(video, audio, height);
    }
}
