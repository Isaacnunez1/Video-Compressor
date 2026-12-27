using System.Text.Json;
using Leve.Core;
using Leve.Core.Best;

namespace Leve.Core.Tests;

public class BestPartsPlanTests
{
    private static readonly Moment[] Moments =
    [
        new(0, 60, "Menu", 1), new(60, 120, "Chase", 9), new(120, 150, "Crash", 8), new(150, 300, "Driving about", 3),
        new(300, 360, "Shop", 5), new(360, 420, "Shootout", 7), new(420, 600, "Waiting in jail", 2),
    ];

    private static readonly Find Found = new("a", "a.mp4", 600, Moments, [new(60, 150), new(360, 420)]);

    [Fact]
    public void Picks_the_good_moments_and_joins_neighbours() =>
        Assert.Equal([new Part(60, 150), new Part(360, 420)], BestParts.Pick(Moments, 600, null, [], (0, 0)));

    [Fact]
    public void Picks_the_best_up_to_a_length()
    {
        Assert.Equal([new Part(60, 150)], BestParts.Pick(Moments, 600, 1.5, [], (0, 0)));
        Assert.Equal([new Part(60, 150), new Part(300, 420)], BestParts.Pick(Moments, 600, 3.5, [], (0, 0)));
    }

    [Fact]
    public void A_dull_video_still_gives_something() =>
        Assert.Equal([new Part(150, 360)], BestParts.Pick([.. Moments.Where(m => m.Score is > 2 and < 6)], 600, null, [], (0, 0)));

    [Fact]
    public void Never_cuts_a_sentence_in_two() =>
        Assert.Equal([new Part(57.5, 152), new Part(360, 420)],
            BestParts.Pick(Moments, 600, null, [new(57.5, 62, "Watch this"), new(148, 152, "No way"), new(350, 361, "long song")], (0, 0)));

    [Fact]
    public void Reads_an_answer_whatever_its_flaws()
    {
        const string answer = """
            Here you go:
            {"moments":[{"from":"0:01:00","to":"0:02:10","what":"Chase","score":"9"},{"from":"0:00:00","to":"0:01:00","what":"Menu","score":1},
            {"from":"0:02:00","to":"0:09:00","what":"Drive","score":14},{"from":"soon","to":"later","what":"?","score":3}]}
            """;
        Assert.Equal([new Moment(0, 60, "Menu", 1), new(60, 130, "Chase", 9), new(130, 300, "Drive", 10)], BestParts.ReadMoments(answer, 0, 300));
        Assert.Empty(BestParts.ReadMoments("I can't help with that.", 0, 300));
        Assert.Empty(BestParts.ReadMoments("{\"moments\":[{\"from\":", 0, 300));
    }

    [Fact]
    public void Learns_what_was_taken_out_and_put_back()
    {
        var taste = new Taste();
        // The shootout goes, the shop comes in, and the chase starts 3 seconds sooner.
        var lesson = taste.Learn(Found, [new(57, 150), new(300, 360)]);
        Assert.Contains(new Change(ChangeKind.TookOut, 60, "Shootout", 7), lesson.Changes);
        Assert.Contains(new Change(ChangeKind.PutBack, 60, "Shop", 5), lesson.Changes);
        Assert.Contains(new Change(ChangeKind.Kept, 60, "Chase", 9), lesson.Changes);
        Assert.DoesNotContain(lesson.Changes, c => c.What is "Driving about" or "Menu" && c.Kind != ChangeKind.PutBack);
        Assert.Equal([-3.0], lesson.Starts);

        var question = BestParts.Question(0, 600, 600, 5, Heard.Nothing, taste, null);
        Assert.Contains("They took out (you gave it 7): Shootout", question);
        Assert.Contains("They put back (you gave it 5): Shop", question);

        taste.Learn(Found, Found.Picks); // the same video, saved again another way: only that counts
        Assert.DoesNotContain(Assert.Single(taste.Lessons).Changes, c => c.Kind != ChangeKind.Kept);
    }

    [Fact]
    public void Learns_how_early_parts_should_start_and_does_not_unlearn_it()
    {
        var taste = new Taste();
        for (var i = 0; i < 2; i++) taste.Learn(Found with { Id = $"{i}" }, [new(58, 150), new(358, 420)]);
        Assert.Equal((-2, 0), taste.Edges());
        var picks = BestParts.Pick(Moments, 600, null, [], taste.Edges());
        Assert.Equal([new Part(58, 150), new Part(358, 420)], picks);
        for (var i = 2; i < 12; i++) taste.Learn(new Find($"{i}", "b", 600, Moments, picks, -2, 0), picks); // now they're right
        Assert.Equal((-2, 0), taste.Edges());
    }

    [Fact]
    public void Loudness_is_compared_with_the_rest_of_the_video()
    {
        var loud = BestParts.Relative([-60, -40, -40, -40, -10, -40, -60]);
        Assert.Equal((0, 9), (loud[0], loud[4]));
        Assert.InRange(loud[1], 2, 5);
        Assert.Single(BestParts.Relative(Enumerable.Repeat(-20.0, 50).ToList()).Distinct());
    }
}

/// <summary>The whole way with a stand-in for Claude, which writes down what it was sent.</summary>
[Collection("Claude")]
public class BestPartsTests : RealVideos
{
    [Fact]
    public async Task Finds_the_best_parts_of_a_real_video()
    {
        Environment.SetEnvironmentVariable("LEVE_HOME", At("home"));
        Environment.SetEnvironmentVariable("LEVE_CLAUDE", Path.Combine(AppContext.BaseDirectory, "claude-stand-in.py"));
        Environment.SetEnvironmentVariable("STAND_IN_LOG", At("sent.json"));
        var video = Make("play it's.mp4", seconds: 70, audio: false);
        var claude = new Claude();
        await claude.CheckAsync();
        Assert.Equal(ClaudeState.Ready, claude.State);

        var stages = new List<FindProgress>();
        var taste = new Taste { Wishes = "car chases" };
        var find = await new BestParts(Leve, claude, "").FindAsync(video, await Leve.ProbeAsync(video), taste, null, new Now(stages.Add));
        Assert.Equal([new Part(10, 20), new Part(40, 50)], find.Picks);
        Assert.Equal(1, stages[^1].Fraction);

        // 70 seconds, a picture every 2: 35 pictures on 3 sheets.
        var sent = JsonDocument.Parse(File.ReadAllText(At("sent.json"))).RootElement;
        Assert.Equal(3, sent.GetProperty("pictures").GetInt32());
        Assert.Contains("car chases", sent.GetProperty("text").GetString());
        Assert.Contains("Answer with only this JSON", sent.GetProperty("rules").GetString());

        Taste.Remember(find);
        Assert.Equal(find.Picks, Taste.FindFor(video)!.Picks);
        taste.Learn(find, [new(10, 20)]);
        taste.Save();
        Assert.Contains(Taste.Load().Lessons[0].Changes, c => c.Kind == ChangeKind.TookOut);
    }

    private sealed class Now(Action<FindProgress> tell) : IProgress<FindProgress>
    {
        public void Report(FindProgress value) => tell(value);
    }
}
