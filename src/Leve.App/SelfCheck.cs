using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Leve.App;

/// <summary>Used by the build: Leve.exe --check VIDEO PICTURES-FOLDER RESULT-FILE PLAY-VIDEO. Compresses the video through the real window and pictures it.</summary>
internal static class SelfCheck
{
    public static bool Running { get; private set; }

    public static async void Start(MainWindow window, string[] args)
    {
        Running = true;
        var (video, pictures, result) = (args[0], args[1], args[2]);
        var code = 1;
        try
        {
            Directory.CreateDirectory(pictures);
            window.Show();
            await Task.Delay(1500);
            Picture(window.Root, Path.Combine(pictures, "1-empty.png"));

            var notVideo = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(video))!, "notes.mp4");
            File.WriteAllText(notVideo, "not a video");
            // If the check never ends, this file says how far it got.
            var steps = Stopwatch.StartNew();
            void Step(string what) => File.WriteAllText(result, $"Got as far as: {what}, after {steps.Elapsed.TotalSeconds:0} s");
            Step("compressing");
            window.Add([video, notVideo]);
            window.ExactSize.IsChecked = true;
            window.SizeBox.Text = "2";
            await Task.Delay(300);
            var run = window.RunQueueAsync();
            var deadline = DateTime.UtcNow.AddMinutes(4);
            while (window.Videos[0].Progress < 0.6 && !run.IsCompleted && DateTime.UtcNow < deadline) await Task.Delay(50);
            Picture(window.Root, Path.Combine(pictures, "2-working.png"));
            await run.WaitAsync(TimeSpan.FromMinutes(4));
            await Task.Delay(300);
            Picture(window.Root, Path.Combine(pictures, "3-done.png"));

            var (first, second) = (window.Videos[0], window.Videos[1]);
            if (first.State != VideoState.Done) throw new InvalidOperationException($"The video wasn't compressed: {first.Note}");
            var size = new FileInfo(first.Output!).Length;
            if (size is < 1_000_000 or > 2_000_000) throw new InvalidOperationException($"Asked for under 2 MB, got {size} bytes.");
            if (second.State != VideoState.Failed) throw new InvalidOperationException($"A text file was taken for a video: {second.Note}");
            Step("the editor");
            var edited = await CheckEditorAsync(window, video, pictures);
            var best = await CheckBestPartsAsync(window, args[3], pictures, Step);
            File.WriteAllText(result, $"OK: {first.Note} / {second.Note} / {edited} / {best}");
            code = 0;
        }
        catch (Exception e)
        {
            File.WriteAllText(result, $"FAILED: {e}");
        }
        Application.Current.Shutdown(code);
    }

    /// <summary>Cuts and crops the 15-second test video through the real editor, and saves its sound.</summary>
    private static async Task<string> CheckEditorAsync(MainWindow window, string video, string pictures)
    {
        var editor = window.OpenEditor(video);
        await editor.Opened.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(1500);
        editor.PlayOrStop();
        await Task.Delay(3000);
        var played = editor.Player!.Position;
        editor.PlayOrStop();
        if (played is < 1 or > 4) throw new InvalidOperationException($"Playing for 3 seconds got to {played:0.0}.");

        editor.AddPart("0:01", "0:05");
        editor.AddPart("0:08", "0:14");
        editor.Crop("1:1");
        editor.Player.Show(9);
        await Task.Delay(1500);
        Picture(editor.Root, Path.Combine(pictures, "4-editor.png"));
        await editor.SaveAsync(soundOnly: false).WaitAsync(TimeSpan.FromMinutes(3));
        Picture(editor.Root, Path.Combine(pictures, "5-saved.png"));
        var tools = Leve.Core.Compressor.Find(AppContext.BaseDirectory);
        var info = await tools.ProbeAsync(editor.Saved ?? throw new InvalidOperationException($"Not saved: {editor.Status.Text}"));
        if (info.Width != info.Height || info.Duration is not (> 9.9 and < 10.2)) throw new InvalidOperationException($"Expected 10 square seconds, got {info}.");
        await editor.SaveAsync(soundOnly: true).WaitAsync(TimeSpan.FromMinutes(1));
        if (!editor.Saved!.EndsWith("-sound.mp3")) throw new InvalidOperationException($"No sound saved: {editor.Status.Text}");
        editor.Close();
        return $"played to {played:0.0} s, cut to {info.Duration:0.0} s, {info.Width}x{info.Height}, {Path.GetFileName(editor.Saved)}";
    }

    /// <summary>
    /// Finds the best parts of a minute of play with a stand-in for Claude (tests/Leve.Core.Tests/claude-stand-in.py) and the real
    /// speech recognition, changes them as a person would, saves, and checks that Leve learned from it.
    /// </summary>
    private static async Task<string> CheckBestPartsAsync(MainWindow window, string video, string pictures, Action<string> step)
    {
        static void Must(bool so, string what) { if (!so) throw new InvalidOperationException(what); }
        var editor = window.OpenEditor(video);
        await editor.Opened.WaitAsync(TimeSpan.FromSeconds(60));
        editor.Wishes.Text = "Police chases, big fights and funny deaths. No menus or walking around.";
        step("finding the best parts");
        await editor.FindBestAsync().WaitAsync(TimeSpan.FromMinutes(4));
        step("showing them");
        Must(editor.Parts.Select(p => p.From + "-" + p.To).SequenceEqual(["0:10-0:20", "0:40-0:50"]), $"Unexpected picks ({editor.Status.Text}): {string.Join(", ", editor.Parts.Select(p => p.From + "-" + p.To))}");
        var sent = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("STAND_IN_LOG")!))!;
        var text = sent["text"]!.ToString();
        Must(text.Contains("police", StringComparison.OrdinalIgnoreCase) && text.IndexOf("What was said", StringComparison.Ordinal) is var at && text.IndexOf("police", at, StringComparison.OrdinalIgnoreCase) > 0, $"The words weren't heard: {text}");
        editor.Player!.Show(12);
        await Task.Delay(1200);
        Picture(editor.Root, Path.Combine(pictures, "6-best-parts.png"));
        Must(Shown(editor.Root).Any(t => t.StartsWith("Police chase through")), "What happens in a part isn't shown.");

        Must(Shown(editor.Root).Any(t => t.StartsWith("Walks to the shop")), "What was left out isn't shown.");
        editor.Parts.RemoveAt(1);
        editor.PutBack(editor.LeftOutList.Items.OfType<LeftOut>().First(l => l.Moment.From == 20));
        editor.SideScroll.ScrollToEnd();
        await Task.Delay(300);
        Picture(editor.Root, Path.Combine(pictures, "7-left-out.png"));
        await editor.SaveAsync(soundOnly: false).WaitAsync(TimeSpan.FromMinutes(2));
        Must(editor.Saved is not null, $"Not saved: {editor.Status.Text}");
        step("finding them again");
        editor.SideScroll.ScrollToTop();
        await Task.Delay(300);
        Picture(editor.Root, Path.Combine(pictures, "8-learned.png"));
        var changes = Leve.Core.Best.Taste.Load().Lessons.Single().Changes;
        Must(changes.Any(c => c.Kind == Leve.Core.Best.ChangeKind.TookOut && c.What.StartsWith("Shootout")) && changes.Any(c => c.Kind == Leve.Core.Best.ChangeKind.PutBack && c.What.StartsWith("Walks")), "Nothing was learned.");

        // The next question tells Claude about it.
        await editor.FindBestAsync().WaitAsync(TimeSpan.FromMinutes(2));
        Must(File.ReadAllText(Environment.GetEnvironmentVariable("STAND_IN_LOG")!).Contains("They took out (you gave it 7): Shootout"), "What was learned wasn't used.");

        step("making TikToks");
        await editor.MakeTikToksAsync().WaitAsync(TimeSpan.FromMinutes(4));
        var made = editor.TikTokList.Items.OfType<MadeTikTok>().ToList();
        Must(made.Count == 1, $"No TikTok made: {editor.Status.Text}");
        var tall = await Leve.Core.Compressor.Find(AppContext.BaseDirectory).ProbeAsync(made[0].File);
        Must(tall is { Width: 1080, Height: 1920, AudioChannels: 2, Duration: > 19.5 and < 20.5 }, $"Expected a tall video of 20 seconds, got {tall}.");
        Must(File.ReadAllText(Path.Combine(Path.GetDirectoryName(made[0].File)!, "Descriptions.txt")).Contains(made[0].Description), "The descriptions weren't saved.");
        await Task.Delay(300);
        Picture(editor.Root, Path.Combine(pictures, "9-tiktoks.png"));
        using (var frame = System.Diagnostics.Process.Start(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"), ["-y", "-loglevel", "error", "-ss", "2", "-i", made[0].File, "-frames:v", "1", Path.Combine(pictures, "10-tiktok.png")]))
            await frame.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(1));
        editor.Close();
        return $"TikTok made ({tall.Width}x{tall.Height}), best parts found ({sent["pictures"]} sheets, words heard), changed, saved and learned from";
    }

    /// <summary>Every text that is on the window.</summary>
    private static IEnumerable<string> Shown(DependencyObject root)
    {
        if (root is System.Windows.Controls.TextBlock { IsVisible: true } text) yield return text.Text;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var inner in Shown(VisualTreeHelper.GetChild(root, i))) yield return inner;
    }

    private static void Picture(FrameworkElement root, string file)
    {
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)(root.ActualWidth * 2), (int)(root.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using var to = File.Create(file);
        png.Save(to);
    }
}
