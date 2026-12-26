using System.Globalization;

namespace Leve.Core;

/// <summary>A stretch of the video to keep, in seconds.</summary>
public readonly record struct Part(double From, double To)
{
    public double Length => To - From;
}

/// <summary>What to keep of a video: which parts, joined in order (none means all of it), and which area of the picture.</summary>
public sealed record Edit(IReadOnlyList<Part> Parts, CropBox? Crop = null)
{
    public static readonly Edit None = new([]);

    public bool IsNone => Parts.Count == 0 && Crop is null;

    /// <summary>The same parts in the order they happen, inside the video, with overlapping ones made into one.</summary>
    public static IReadOnlyList<Part> Tidy(IEnumerable<Part> parts, double? duration)
    {
        var tidy = new List<Part>();
        foreach (var p in parts.Select(p => new Part(Math.Max(p.From, 0), Math.Min(p.To, duration ?? double.MaxValue))).Where(p => p.Length >= 0.05).OrderBy(p => p.From))
        {
            if (tidy.Count > 0 && p.From <= tidy[^1].To) tidy[^1] = tidy[^1] with { To = Math.Max(tidy[^1].To, p.To) };
            else tidy.Add(p);
        }
        return tidy;
    }
}

/// <summary>An area of the picture, as fractions of its width and height (0 to 1), as seen (after a phone video is turned upright).</summary>
public sealed record CropBox(double X, double Y, double Width, double Height)
{
    private const double Smallest = 0.05;

    /// <summary>The largest box of a shape that fits, in the middle. <paramref name="shape"/> is <see cref="Shape"/>'s.</summary>
    public static CropBox Largest(double shape)
    {
        var (w, h) = shape >= 1 ? (1.0, 1 / shape) : (shape, 1.0);
        return new CropBox((1 - w) / 2, (1 - h) / 2, w, h);
    }

    /// <summary>A shape such as 16:9 in fractions of this picture: 1 when the picture has that shape already.</summary>
    public static double Shape(double across, double down, VideoInfo info) => across / down * info.SeenHeight / info.SeenWidth;

    public CropBox MovedBy(double dx, double dy) =>
        this with { X = Math.Clamp(X + dx, 0, 1 - Width), Y = Math.Clamp(Y + dy, 0, 1 - Height) };

    /// <summary>Drags one corner to a point; the opposite corner stays. Keeps the shape when one is given.</summary>
    public CropBox Resized(bool right, bool bottom, double x, double y, double? shape)
    {
        double ax = right ? X : X + Width, ay = bottom ? Y : Y + Height;
        double roomX = right ? 1 - ax : ax, roomY = bottom ? 1 - ay : ay;
        var w = Math.Clamp(right ? x - ax : ax - x, Math.Min(Smallest, roomX), roomX);
        var h = Math.Clamp(bottom ? y - ay : ay - y, Math.Min(Smallest, roomY), roomY);
        if (shape is { } r)
        {
            w = Math.Min(Math.Max(w, h * r), Math.Min(roomX, roomY * r));
            h = w / r;
        }
        return new CropBox(right ? ax : ax - w, bottom ? ay : ay - h, w, h);
    }
}

/// <summary>Times as people write them: 1:30, 1:02:03 or 90.</summary>
public static class Times
{
    public static double? Parse(string text)
    {
        var pieces = text.Trim().Replace(',', '.').Split(':');
        if (pieces.Length > 3) return null;
        double total = 0;
        for (var i = 0; i < pieces.Length; i++)
        {
            var style = i == pieces.Length - 1 ? NumberStyles.AllowDecimalPoint : NumberStyles.None;
            if (!double.TryParse(pieces[i], style, CultureInfo.InvariantCulture, out var n) || (i > 0 && n >= 60)) return null;
            total = total * 60 + n;
        }
        return total;
    }

    /// <summary>1:30, or 1:30.4 when it isn't a whole second.</summary>
    public static string Say(double seconds)
    {
        var tenths = (long)Math.Round(Math.Max(seconds, 0) * 10);
        var (h, m, s, t) = (tenths / 36000, tenths / 600 % 60, tenths / 10 % 60, tenths % 10);
        return (h > 0 ? $"{h}:{m:00}" : $"{m}") + $":{s:00}" + (t > 0 ? $".{t}" : "");
    }
}
