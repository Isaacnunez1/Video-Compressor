using System.Diagnostics;
using Leve.Core;

namespace Leve.Core.Tests;

/// <summary>Real compressions with real ffmpeg: from LEVE_FFMPEG (a folder) or the PATH.</summary>
public abstract class RealVideos : IDisposable
{
    private static readonly string Tools = Environment.GetEnvironmentVariable("LEVE_FFMPEG") ?? "";
    protected readonly string Dir = Directory.CreateTempSubdirectory("leve test é ").FullName;
    protected readonly Compressor Leve = Compressor.Find(Tools);

    public void Dispose()
    {
        Directory.Delete(Dir, true);
        GC.SuppressFinalize(this);
    }

    protected string At(string name) => Path.Combine(Dir, name);

    protected string Make(string name, string size = "640x360", int seconds = 3, bool audio = true, params string[] extra)
    {
        List<string> args = ["-y", "-loglevel", "error", "-f", "lavfi", "-i", $"testsrc2=size={size}:rate=30:duration={seconds},noise=alls=12:allf=t"];
        if (audio) args.AddRange(["-f", "lavfi", "-i", $"sine=duration={seconds}", "-c:a", "aac"]);
        args.AddRange(["-c:v", "libx264", "-preset", "ultrafast", "-crf", "12", "-pix_fmt", "yuv420p", .. extra, At(name)]);
        var exe = Path.Combine(Tools, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
        using var p = Process.Start(new ProcessStartInfo(File.Exists(exe) ? exe : "ffmpeg", args) { UseShellExecute = false })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return At(name);
    }

    protected async Task<VideoInfo> Run(string source, string output, Options options)
    {
        await Leve.CompressAsync(source, At(output), options);
        return await Leve.ProbeAsync(At(output));
    }

    protected long Size(string name) => new FileInfo(At(name)).Length;
}

public class QualityTests : RealVideos
{
    [Fact]
    public async Task Each_quality_is_smaller_than_the_last()
    {
        var source = Make("it's 100% %d.mp4");
        var last = new FileInfo(source).Length;
        foreach (var quality in Enum.GetValues<Quality>())
        {
            var info = await Run(source, $"{quality}.mp4", new Options(quality));
            Assert.Equal((640, 360, 1), (info.Width, info.Height, info.AudioChannels));
            Assert.InRange(info.Duration!.Value, 2.8, 3.2);
            Assert.True(Size($"{quality}.mp4") < last);
            last = Size($"{quality}.mp4");
        }
    }
}

public class ShapeTests : RealVideos
{
    [Fact]
    public async Task Portrait_odd_and_silent_videos()
    {
        var tall = Make("tall.mp4", "360x640", audio: false);
        var info = await Run(tall, "a.mp4", new Options(MaxHeight: 180));
        Assert.Equal((180, 320, 0), (info.Width, info.Height, info.AudioChannels));
        info = await Run(tall, "b.mp4", new Options(MaxHeight: 1080)); // never enlarged
        Assert.Equal((360, 640), (info.Width, info.Height));
        info = await Run(Make("odd.mkv", "321x241", extra: ["-pix_fmt", "yuv444p"]), "c.mp4", new Options());
        Assert.Equal((0, 0), (info.Width % 2, info.Height % 2));
    }

    [Fact]
    public async Task Hdr_is_kept_in_h265_and_turned_into_ordinary_colour_in_h264()
    {
        var hdr = Make("hdr.mov", extra: ["-c:v", "libx265", "-x265-params", "log-level=error", "-pix_fmt", "yuv420p10le",
            "-vf", "format=yuv420p10le,setparams=color_trc=arib-std-b67:color_primaries=bt2020:colorspace=bt2020nc:range=tv"]);
        Assert.Equal("arib-std-b67", (await Leve.ProbeAsync(hdr)).HdrTransfer);
        Assert.Equal("arib-std-b67", (await Run(hdr, "a.mp4", new Options(Quality.Small, Codec.H265))).HdrTransfer);
        Assert.Null((await Run(hdr, "b.mp4", new Options(Quality.Small))).HdrTransfer);
    }
}

public abstract class SizeTests(Codec codec) : RealVideos
{
    [Fact]
    public async Task Fits_under_the_size_and_uses_most_of_it()
    {
        var source = Make("in.mp4", "1280x720", 5);
        foreach (var mb in new[] { 0.3, 1 })
        {
            await Leve.CompressAsync(source, At($"{mb}.mp4"), new Options(Codec: codec, SizeMb: mb));
            Assert.InRange(Size($"{mb}.mp4"), mb * 0.6e6, mb * 1e6);
        }
    }
}

public class H264SizeTests() : SizeTests(Codec.H264);

public class H265SizeTests() : SizeTests(Codec.H265);

public class RefusalTests : RealVideos
{
    [Fact]
    public async Task Says_why_and_leaves_nothing_behind()
    {
        var source = Make("in.mp4");
        await Run(source, "small.mp4", new Options(Quality.Small));
        File.WriteAllText(At("junk.mp4"), "not a video");
        var before = Directory.GetFileSystemEntries(Dir).Order().ToList();
        var original = File.ReadAllBytes(source);

        async Task Refuses(string file, string output, Options options, string because) =>
            Assert.Contains(because, (await Assert.ThrowsAsync<CompressException>(() => Leve.CompressAsync(At(file), At(output), options))).Message);

        await Refuses("junk.mp4", "x.mp4", new Options(SizeMb: 5), "can't read");
        await Refuses("in.mp4", "in.mp4", new Options(), "already a file");
        await Refuses("in.mp4", "x.mp4", new Options(SizeMb: 0.01), "too small");
        await Refuses("in.mp4", "x.mp4", new Options(SizeMb: 500), "Already under 500 MB");
        await Refuses("small.mp4", "x.mp4", new Options(Quality.High), "Already well compressed");
        await Refuses("gone.mp4", "x.mp4", new Options(), "isn't there");
        Assert.Equal(before, Directory.GetFileSystemEntries(Dir).Order());
        Assert.Equal(original, File.ReadAllBytes(source));
        Assert.Equal(At("in-compressed.mp4"), Compressor.OutputFor(source));
    }

    [Fact]
    public async Task Cancelling_stops_ffmpeg_and_cleans_up()
    {
        var source = Make("in.mp4", "1920x1080", 6);
        using var stop = new CancellationTokenSource();
        var progress = new Relay(_ => stop.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Leve.CompressAsync(source, At("x.mp4"), new Options(Codec: Codec.H265), progress, stop.Token));
        Assert.Equal([source], Directory.GetFileSystemEntries(Dir));
    }

    private sealed class Relay(Action<double> action) : IProgress<double>
    {
        public void Report(double value) => action(value);
    }
}
