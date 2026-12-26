namespace Leve.Core;

public enum Quality { High, Balanced, Small }

public enum Codec { H264, H265 }

/// <summary>What the person asked for. A target size, when set, takes the place of the quality.</summary>
/// <param name="MaxHeight">Limit for the picture's shorter side (1080 for "1080p"); null keeps it, or lets a target size decide.</param>
public sealed record Options(Quality Quality = Quality.Balanced, Codec Codec = Codec.H264, double? SizeMb = null, int? MaxHeight = null)
{
    /// <summary>Constant rate factor: lower is better quality and a bigger file. The two codecs use different scales.</summary>
    public int Crf => (Quality, Codec) switch
    {
        (Quality.High, Codec.H264) => 20,
        (Quality.Balanced, Codec.H264) => 25,
        (Quality.Small, Codec.H264) => 30,
        (Quality.High, _) => 23,
        (Quality.Balanced, _) => 28,
        _ => 33,
    };
}

/// <summary>A problem to show to the person as it is.</summary>
public sealed class CompressException(string message) : Exception(message);
