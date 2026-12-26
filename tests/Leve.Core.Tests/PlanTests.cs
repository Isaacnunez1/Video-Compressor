using Leve.Core;

namespace Leve.Core.Tests;

public class PlanTests
{
    private static readonly VideoInfo Hd = new(0, 1920, 1080, 30, 60, null, 2);

    [Theory]
    [InlineData(100, 1080)] // plenty of room: kept as it is
    [InlineData(10, 720)]
    [InlineData(1, 360)]
    public void Lowers_the_resolution_only_when_bits_are_short(double mb, int height) =>
        Assert.Equal(height, SizePlan.For(Hd, new Options(SizeMb: mb)).MaxHeight);

    [Fact]
    public void Keeps_the_resolution_the_person_chose() =>
        Assert.Equal(1080, SizePlan.For(Hd, new Options(SizeMb: 1, MaxHeight: 1080)).MaxHeight);

    [Fact]
    public void Suggests_a_size_that_then_works()
    {
        var error = Assert.Throws<CompressException>(() => SizePlan.For(Hd with { Duration = 3600 }, new Options(SizeMb: 5)));
        var suggested = double.Parse(error.Message.Split("at least ")[1].Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);
        SizePlan.For(Hd with { Duration = 3600 }, new Options(SizeMb: suggested));
    }

    [Fact]
    public void Says_so_when_the_length_is_unknown() =>
        Assert.Throws<CompressException>(() => SizePlan.For(Hd with { Duration = null }, new Options(SizeMb: 5)));

    [Fact]
    public void Skips_cover_art()
    {
        var info = VideoInfo.Parse("""
            {"streams":[{"index":0,"codec_type":"video","width":600,"height":600,"disposition":{"attached_pic":1}},
            {"index":1,"codec_type":"video","width":1280,"height":720,"avg_frame_rate":"30000/1001","disposition":{"attached_pic":0}}],
            "format":{"duration":"12.5"}}
            """);
        Assert.Equal((1, 1280, 12.5, 0), (info.Index, info.Width, info.Duration, info.AudioChannels));
        Assert.Equal(29.97, info.Fps, 2);
    }

    private const string Release = """
        {"tag_name":"v0.1.9","assets":[{"name":"Leve-Setup-0.1.9.exe","size":5,"digest":"sha256:ABC",
        "browser_download_url":"https://github.com/Isaacnunez1/Video-Compressor/releases/download/v0.1.9/Leve-Setup-0.1.9.exe"}]}
        """;

    [Fact]
    public void Offers_only_newer_versions_from_its_own_releases()
    {
        Assert.Equal("abc", UpdateCheck.FromRelease(Release, new Version(0, 1, 8))!.Sha256);
        Assert.Null(UpdateCheck.FromRelease(Release, new Version(0, 1, 9)));
        Assert.Null(UpdateCheck.FromRelease(Release.Replace("github.com/Isaacnunez1", "github.com/someone"), new Version(0, 1, 8)));
    }
}
