using System.Text.Json;
using Leve.Core;
using Leve.Core.Best;

namespace Leve.Core.Tests;

public class TikToksPlanTests
{
    private static readonly Part[] Kept = [new(10, 100), new(200, 300)];

    private static string Video(string title, string pieces, string text = "") =>
        $$"""{"title":"{{title}}","description":"What now? #a","dark":false,"pieces":[{{pieces}}],"text":[{{text}}]}""";

    private static string Piece(string from, string to) => $$"""{"from":"{{from}}","to":"{{to}}"}""";

    [Fact]
    public void Stays_in_order_inside_the_parts_and_uses_nothing_twice()
    {
        var plan = TikToks.Read(Video("Late", Piece("0:03:20", "0:06:00")) + "\n" + Video("Early", Piece("0:01:00", "0:03:30") + "," + Piece("0:00:00", "0:00:30")), Kept);
        Assert.Equal(["Early", "Late"], plan.Select(v => v.Title));
        Assert.Equal([new Part(10, 30), new Part(60, 100), new Part(200, 210)], plan[0].Parts);
        Assert.Equal([new Part(210, 300)], plan[1].Parts);
    }

    [Fact]
    public void Reads_an_answer_whatever_its_flaws()
    {
        string a = Video("A", Piece("0:00:10", "0:00:50")), b = Video("B {or} \\\"C\\\"", Piece("0:00:50", "0:01:30"));
        Assert.Equal(2, TikToks.Read($"{{\"videos\":[{a}]}},{b}]}}]}}", Kept).Count); // a bracket too many
        Assert.Equal(["A", "B (or) \"C\""], TikToks.Read($"Here:\n{a}\n{b}", Kept).Select(v => v.Title));
        Assert.Single(TikToks.Read(a + b[..40], Kept)); // cut off
        Assert.Empty(TikToks.Read("I can't help with that.", Kept));
        Assert.Empty(TikToks.Read("""{"title":"A","pieces":["x", 3]}""", Kept));
        Assert.Empty(TikToks.Read("""{"title":"A","pieces":[{"from":"soon","to":"later"}]}""", Kept));
    }

    [Fact]
    public void Text_follows_the_pieces_and_stays_long_enough_to_read()
    {
        var video = new TikTok("T", "D", [new(10, 20), new(50, 60)],
            [new(10, 10.5, "Short"), new(18, 22, "Over the cut"), new(30, 40, "In what was cut"), new(56, 60, "Would you?", true)]);
        Assert.Equal([new Caption(0, 1.8, "Short"), new Caption(8, 10, "Over the cut"), new Caption(10, 11.8, "In what was cut"), new Caption(16, 20, "Would you?", true)], TikToks.InVideo(video));
        var text = TikToks.Subtitles(video);
        Assert.Contains("Dialogue: 0,0:00:08.00,0:00:10.00,Line,,0,0,0,,Over the cut\n", text);
        Assert.Contains(",End,,0,0,0,,Would you?\n", text);
    }

    [Fact]
    public void Text_cannot_break_the_picture_or_the_file_name()
    {
        Assert.Equal("Fire (/pos) it’s 5 €", TikToks.Clean("Fire 🔥 {\\pos}\n it’s 5 €"));
        Assert.Equal("2-i-said-no.mp4", TikToks.NameFor(2, new TikTok("I said: \"No!\" ../", "", [], [])));
        Assert.Equal("3.mp4", TikToks.NameFor(3, new TikTok("???", "", [], [])));
        Assert.Equal("1-its-over.mp4", TikToks.NameFor(1, new TikTok("It's over", "", [], [])));
    }

    [Fact]
    public void Says_what_is_wrong_with_a_plan()
    {
        TikTok Of(double seconds, int lines) => new("T", "D", [new(0, seconds)], Enumerable.Repeat(new Caption(0, 2, "x"), lines).ToList());
        Assert.Empty(TikToks.Problems([Of(90, 9)], 60));
        Assert.Contains("only 40 seconds", Assert.Single(TikToks.Problems([Of(40, 5)], 60)));
        Assert.Contains("at most 180", Assert.Single(TikToks.Problems([Of(200, 20)], 60)));
        Assert.Contains("too little text", Assert.Single(TikToks.Problems([Of(100, 2)], 60)));
        Assert.NotEmpty(TikToks.Problems([], 60));
    }
}

[Collection("Claude")] // both point the whole process at a folder of their own
public class TikToksTests : RealVideos
{
    [Fact]
    public async Task Makes_tall_videos_with_text()
    {
        Environment.SetEnvironmentVariable("LEVE_HOME", At("home"));
        Environment.SetEnvironmentVariable("LEVE_CLAUDE", Path.Combine(AppContext.BaseDirectory, "claude-stand-in.py"));
        Environment.SetEnvironmentVariable("STAND_IN_LOG", At("sent.json"));
        var video = Make("play it's.mp4", seconds: 60);
        var claude = new Claude();
        await claude.CheckAsync();
        var info = await Leve.ProbeAsync(video);
        var find = new Find("a", video, 60, [new(5, 15, "Chase", 9)], [], Words: [new(6, 8, "Stop right there"), new(52, 54, "Not kept")]);
        var maker = new TikToks(Leve, claude, new BestParts(Leve, claude, ""));
        var plan = await maker.PlanAsync(video, info, [new(5, 15), new(20, 30), new(32, 50)], find, new Taste());
        Assert.Equal([[new Part(5, 15), new Part(20, 30)], [new Part(32, 50)]], plan.Select(v => v.Parts.ToArray()));

        foreach (var (v, i) in plan.Select((v, i) => (v with { Parts = v.Parts.Select(p => p with { To = p.From + 1.5 }).ToList() }, i)))
        {
            var output = At($"{i} it's.mp4");
            await maker.MakeAsync(video, v with { Dark = i == 1 }, output, i == 1 ? new CropBox(0, 0, 0.3, 1) : null);
            var made = await Leve.ProbeAsync(output);
            Assert.Equal((1080, 1920, 2), (made.Width, made.Height, made.AudioChannels));
            Assert.Equal(v.Length, made.Duration!.Value, 0.1);
        }
        Assert.Contains("Would you have paid?", TikToks.Descriptions(plan));
    }

    [Fact]
    public async Task Works_without_sound()
    {
        var video = Make("quiet.mp4", seconds: 5, audio: false);
        await new TikToks(Leve, new Claude(), new BestParts(Leve, new Claude(), "")).MakeAsync(video, new TikTok("T", "D", [new(1, 2), new(3, 4)], []), At("out.mp4"));
        var made = await Leve.ProbeAsync(At("out.mp4"));
        Assert.Equal((1920, 0), (made.Height, made.AudioChannels));
    }
}
