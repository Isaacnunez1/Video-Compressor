using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Leve.Core.Best;

/// <summary>What happens in a stretch of the video, and how good Claude thinks it is (1 to 10).</summary>
public sealed record Moment(double From, double To, string What, int Score)
{
    [JsonIgnore] public Part Part => new(From, To);
}

/// <summary>What Leve found in a video: every moment of it, and the parts it picked, with how far their edges were moved to this person's taste.</summary>
public sealed record Find(string Id, string Video, double Duration, IReadOnlyList<Moment> Moments, IReadOnlyList<Part> Picks, double StartShift = 0, double EndShift = 0,
    IReadOnlyList<Said>? Words = null);

public enum ChangeKind { TookOut, PutBack, Trimmed, Kept }

public sealed record Change(ChangeKind Kind, double Seconds, string What, int Score);

/// <summary>What the person made of Leve's picks for one video.</summary>
public sealed record Lesson(string Id, string Video, double Duration, double Picked, double Kept, IReadOnlyList<Change> Changes, IReadOnlyList<double> Starts, IReadOnlyList<double> Ends);

/// <summary>What Leve knows about what this person likes: what they wrote, and what they changed in its picks. Kept on this PC.</summary>
public sealed class Taste
{
    public string Wishes { get; set; } = "";
    public List<Lesson> Lessons { get; set; } = [];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private static string FilePath => Path.Combine(LevePaths.Root, "taste.json");
    private static string FindsFolder => Path.Combine(LevePaths.Root, "finds");

    public static Taste Load()
    {
        try { return JsonSerializer.Deserialize<Taste>(File.ReadAllText(FilePath), Json) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save() => Write(FilePath, this);

    private static void Write<T>(string file, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(value, Json));
        File.Move(file + ".new", file, true);
    }

    // ---- Finds, kept so a video opened again shows them ----

    public static string IdOf(string source)
    {
        var file = new FileInfo(source);
        var bytes = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"{file.Name}|{file.Length}|{file.LastWriteTimeUtc.Ticks}"));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }

    public static Find? FindFor(string source)
    {
        try { return JsonSerializer.Deserialize<Find>(File.ReadAllText(Path.Combine(FindsFolder, IdOf(source) + ".json")), Json); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static void Remember(Find find)
    {
        Write(Path.Combine(FindsFolder, find.Id + ".json"), find);
        foreach (var old in new DirectoryInfo(FindsFolder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Skip(40)) old.Delete();
    }

    // ---- Learning ----

    /// <summary>Learns from what the person kept in the end. Saving the same video again replaces what was learned from it.</summary>
    public Lesson Learn(Find find, IReadOnlyList<Part> kept)
    {
        if (kept.Count == 0) kept = [new Part(0, find.Duration)];
        var changes = new List<Change>();
        foreach (var m in find.Moments)
        {
            double picked = Overlap(m.Part, find.Picks), final = Overlap(m.Part, kept), both = find.Picks.Sum(p => Overlap(new Part(Math.Max(p.From, m.From), Math.Min(p.To, m.To)), kept));
            double gone = picked - both, back = final - both;
            if (gone >= 2 && gone >= picked / 2) changes.Add(new(ChangeKind.TookOut, gone, m.What, m.Score));
            else if (back >= 2 && back >= (m.To - m.From - picked) / 2) changes.Add(new(ChangeKind.PutBack, back, m.What, m.Score));
            else if (gone >= 3) changes.Add(new(ChangeKind.Trimmed, gone, m.What, m.Score));
            else if (both >= 3) changes.Add(new(ChangeKind.Kept, both, m.What, m.Score));
        }
        // How the edges were moved, where a part stayed but starts or ends elsewhere. What Leve had moved already counts too, or it would unlearn it.
        var starts = new List<double>();
        var ends = new List<double>();
        foreach (var pick in find.Picks)
        {
            var same = kept.Where(k => Overlap(pick, [k]) >= pick.Length / 2).ToList();
            if (same.Count != 1) continue;
            if (Math.Abs(same[0].From - pick.From) <= 10) starts.Add(Math.Round(find.StartShift + same[0].From - pick.From, 1));
            if (Math.Abs(same[0].To - pick.To) <= 10) ends.Add(Math.Round(find.EndShift + same[0].To - pick.To, 1));
        }
        var lesson = new Lesson(find.Id, find.Video, find.Duration, find.Picks.Sum(p => p.Length), kept.Sum(p => p.Length), changes, starts, ends);
        Lessons.RemoveAll(l => l.Id == find.Id);
        Lessons.Add(lesson);
        if (Lessons.Count > 50) Lessons.RemoveRange(0, Lessons.Count - 50);
        return lesson;
    }

    private static double Overlap(Part a, IEnumerable<Part> parts) => parts.Sum(p => Math.Max(0, Math.Min(a.To, p.To) - Math.Max(a.From, p.From)));

    /// <summary>How much earlier or later this person likes parts to start and end, in seconds: the middle of what they did in their last videos.</summary>
    public (double Start, double End) Edges()
    {
        static double Middle(IEnumerable<double> all)
        {
            var sorted = all.Order().ToList();
            return sorted.Count < 4 ? 0 : Math.Clamp(sorted[sorted.Count / 2], -5, 5);
        }
        var last = Lessons.TakeLast(8).ToList();
        return (Middle(last.SelectMany(l => l.Starts)), Middle(last.SelectMany(l => l.Ends)));
    }

    /// <summary>All of it in words, for Claude. Empty when nothing is known yet.</summary>
    public string Say()
    {
        var text = new StringBuilder();
        if (Wishes.Trim().Length > 0) text.AppendLine($"What they say they like: {Wishes.Trim()}");
        if (Lessons.Count == 0) return text.ToString();

        text.AppendLine("What they did with your picks in earlier videos, newest first. This is the best guide to their taste: work out what it has in common and rate this video accordingly, even where it goes against your own idea.");
        var room = 90;
        foreach (var lesson in Lessons.AsEnumerable().Reverse().Take(12))
        {
            text.AppendLine($"- A video of {Times.Say(lesson.Duration)}: you picked {Times.Say(lesson.Picked)}, they kept {Times.Say(lesson.Kept)}.");
            foreach (var (kind, label, most) in new[] { (ChangeKind.TookOut, "They took out", 12), (ChangeKind.PutBack, "They put back", 12), (ChangeKind.Trimmed, "They shortened", 5), (ChangeKind.Kept, "They kept", 5) })
                foreach (var c in lesson.Changes.Where(c => c.Kind == kind).OrderByDescending(c => c.Seconds).Take(most))
                {
                    if (room-- <= 0) return text.ToString();
                    text.AppendLine($"  {label} (you gave it {c.Score}): {c.What}");
                }
        }
        return text.ToString();
    }
}
