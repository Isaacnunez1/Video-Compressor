using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Leve.App;

/// <summary>Used by the build: Leve.exe --check VIDEO PICTURES-FOLDER RESULT-FILE. Compresses the video through the real window and pictures it.</summary>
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
            Picture(window, Path.Combine(pictures, "1-empty.png"));

            var notVideo = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(video))!, "notes.mp4");
            File.WriteAllText(notVideo, "not a video");
            window.Add([video, notVideo]);
            window.ExactSize.IsChecked = true;
            window.SizeBox.Text = "2";
            await Task.Delay(300);
            var run = window.RunQueueAsync();
            var deadline = DateTime.UtcNow.AddMinutes(4);
            while (window.Videos[0].Progress < 0.6 && !run.IsCompleted && DateTime.UtcNow < deadline) await Task.Delay(50);
            Picture(window, Path.Combine(pictures, "2-working.png"));
            await run.WaitAsync(TimeSpan.FromMinutes(4));
            await Task.Delay(300);
            Picture(window, Path.Combine(pictures, "3-done.png"));

            var (first, second) = (window.Videos[0], window.Videos[1]);
            if (first.State != VideoState.Done) throw new InvalidOperationException($"The video wasn't compressed: {first.Note}");
            var size = new FileInfo(first.Output!).Length;
            if (size is < 1_000_000 or > 2_000_000) throw new InvalidOperationException($"Asked for under 2 MB, got {size} bytes.");
            if (second.State != VideoState.Failed) throw new InvalidOperationException($"A text file was taken for a video: {second.Note}");
            File.WriteAllText(result, $"OK: {first.Note} / {second.Note}");
            code = 0;
        }
        catch (Exception e)
        {
            File.WriteAllText(result, $"FAILED: {e}");
        }
        Application.Current.Shutdown(code);
    }

    private static void Picture(MainWindow window, string file)
    {
        window.UpdateLayout();
        var root = window.Root;
        var bitmap = new RenderTargetBitmap((int)(root.ActualWidth * 2), (int)(root.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using var to = File.Create(file);
        png.Save(to);
    }
}
