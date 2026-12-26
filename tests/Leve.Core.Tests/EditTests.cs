using System.Diagnostics;
using Leve.Core;

namespace Leve.Core.Tests;

public class EditPlanTests
{
    [Theory]
    [InlineData("1:30", 90.0)]
    [InlineData("90", 90.0)]
    [InlineData("1:02:03.5", 3723.5)]
    [InlineData(" 0:05,25 ", 5.25)]
    [InlineData("1:75", null)]
    [InlineData("five", null)]
    [InlineData("", null)]
    [InlineData("-3", null)]
    public void Reads_times(string text, double? seconds) => Assert.Equal(seconds, Times.Parse(text));

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(59.97, "1:00")]
    [InlineData(300, "5:00")]
    [InlineData(3723.5, "1:02:03.5")]
    public void Says_times(double seconds, string text) => Assert.Equal(text, Times.Say(seconds));

    [Fact]
    public void Puts_parts_in_order_and_joins_overlaps() =>
        Assert.Equal([new Part(60, 300), new Part(480, 900)],
            Edit.Tidy([new(480, 2000), new(200, 300), new(60, 250), new(950, 960), new(20, 10)], 900));

    [Fact]
    public void Crops_to_a_shape_and_stays_inside()
    {
        var info = new VideoInfo(0, 1920, 1080, 30, 60, null, 2);
        var shape = CropBox.Shape(9, 16, info);
        var box = CropBox.Largest(shape);
        Assert.Equal(1, box.Height);
        Assert.Equal(9.0 / 16, box.Width * 1920 / (box.Height * 1080), 6);
        box = box.Resized(right: true, bottom: true, 0.4, 0.5, shape).MovedBy(5, 5);
        Assert.Equal(1, box.X + box.Width, 6);
        Assert.Equal(1, box.Y + box.Height, 6);
        Assert.Equal(shape, box.Width / box.Height, 6);
        var free = new CropBox(0.2, 0.2, 0.5, 0.5).Resized(right: false, bottom: false, -3, 0.9, null);
        Assert.Equal((0, 0.7), (free.X, free.X + free.Width));
        Assert.Equal(0.05, free.Height, 6);
    }
}

public class EditTests : RealVideos
{
    /// <summary>A video whose brightness and pitch change each second, so what was kept can be told from the result.</summary>
    private string Steps(int seconds = 8)
    {
        var tools = Environment.GetEnvironmentVariable("LEVE_FFMPEG") ?? "";
        var exe = Path.Combine(tools, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
        using var p = Process.Start(new ProcessStartInfo(File.Exists(exe) ? exe : "ffmpeg", [
            "-y", "-loglevel", "error", "-f", "lavfi", "-i", $"color=black:s=320x180:r=30:d={seconds},format=yuv420p,geq=lum='40+20*floor(T)':cb=128:cr=128",
            "-f", "lavfi", "-i", $"aevalsrc='0.1*floor(t)':d={seconds}:s=48000", "-c:v", "libx264", "-g", "250", "-c:a", "pcm_s16le", At("steps.mov")]))!;
        p.WaitForExit();
        return At("steps.mov");
    }

    private async Task<byte[]> Raw(string file, params string[] how)
    {
        using var p = Leve.StartReading(["-i", At(file), .. how]);
        using var all = new MemoryStream();
        await p.StandardOutput.BaseStream.CopyToAsync(all);
        await p.WaitForExitAsync();
        return all.ToArray();
    }

    [Fact]
    public async Task Keeps_exactly_the_chosen_parts_joined()
    {
        var source = Steps();
        // Keep second 1 to 3, skip to 5, keep to 7.
        var edit = new Edit([new(1, 3), new(5, 7)]);
        await Leve.CompressAsync(source, At("a.mp4"), new Options(Quality.High), edit: edit);
        Assert.InRange((await Leve.ProbeAsync(At("a.mp4"))).Duration!.Value, 3.95, 4.1);
        var frames = await Raw("a.mp4", "-vf", "scale=1:1", "-f", "rawvideo", "-pix_fmt", "gray");
        Assert.InRange(frames.Length, 119, 121);
        var steps = new[] { 15, 45, 75, 105 }.Select(i => (int)frames[i]).ToArray();
        Assert.Equal(1, Math.Round((steps[1] - steps[0]) / 27.2)); // 20 steps of video brightness is about 27 of grey
        Assert.Equal(3, Math.Round((steps[2] - steps[1]) / 27.2)); // seconds 3 and 4 are gone
        Assert.Equal(1, Math.Round((steps[3] - steps[2]) / 27.2));
        Assert.Equal(frames[2], (byte)steps[0]); // starts right at second 1
        Assert.Equal(frames[58], (byte)steps[1]); // and the join is where it should be
        Assert.Equal(frames[62], (byte)steps[2]);
    }

    [Fact]
    public async Task Saves_the_sound_of_the_parts()
    {
        var source = Make("music.mp4");
        await Leve.SaveSoundAsync(source, At("all.mp3"));
        await Leve.SaveSoundAsync(source, At("some.mp3"), new Edit([new(0.5, 1), new(2, 2.5)], new CropBox(0, 0, 0.5, 0.5)));
        Assert.InRange((await Raw("all.mp3", "-f", "s16le", "-ar", "8000", "-ac", "1")).Length / 16000.0, 2.9, 3.2);
        Assert.InRange((await Raw("some.mp3", "-f", "s16le", "-ar", "8000", "-ac", "1")).Length / 16000.0, 0.95, 1.15);
        var silent = Make("silent.mp4", audio: false);
        Assert.Contains("no sound", (await Assert.ThrowsAsync<CompressException>(() => Leve.SaveSoundAsync(silent, At("x.mp3")))).Message);
    }

    [Fact]
    public async Task Crops_as_seen_with_an_exact_size_and_silent_parts()
    {
        var tall = Make("flat.mp4", audio: false);
        var turned = At("turned.mp4");
        using (var p = Leve.StartReading(["-display_rotation", "90", "-i", tall, "-c", "copy", turned, "-f", "null"])) p.WaitForExit();
        var info = await Leve.ProbeAsync(turned);
        Assert.Equal((360, 640), (info.SeenWidth, info.SeenHeight));
        var square = CropBox.Largest(CropBox.Shape(1, 1, info));
        await Leve.CompressAsync(turned, At("a.mp4"), new Options(SizeMb: 0.3), edit: new Edit([new(0, 1), new(2, 3)], square));
        info = await Leve.ProbeAsync(At("a.mp4"));
        Assert.Equal((360, 360, 0), (info.Width, info.Height, info.AudioChannels));
        Assert.InRange(info.Duration!.Value, 1.95, 2.1);
        Assert.InRange(Size("a.mp4"), 1, 300_000);
    }
}
