using System.IO;
using System.Windows;
using Leve.Core;
using Leve.Core.Best;

namespace Leve.App;

/// <summary>A finished TikTok, with what to post with it.</summary>
public sealed record MadeTikTok(string File, TikTok Video)
{
    public string Title => $"{Video.Title} ({Times.Say(Math.Round(Video.Length))})";
    public string Description => Video.Description;
}

/// <summary>The part of the editor that makes TikToks of the kept parts, in one go.</summary>
public partial class EditorWindow
{
    private IReadOnlyList<Part> _picked = [];

    private async void TikToks_Click(object sender, RoutedEventArgs e) => await MakeTikToksAsync();

    public async Task MakeTikToksAsync()
    {
        if (_saving is not null || _finding is not null || _info is null) return;
        if (Claude.State != ClaudeState.Ready)
        {
            Status.Text = "Claude writes the TikToks. Set it up first with the gold button under Best parts.";
            return;
        }
        // Straight from a recording: the best parts first.
        if (Parts.Count == 0 && !await FindBestAsync(save: false)) return;
        if (_closed || ReadParts() is not { } parts) return;

        _player?.Stop();
        using var stop = _saving = new CancellationTokenSource();
        Busy(true);
        var folder = "";
        var made = new List<MadeTikTok>();
        var planned = 0;
        TikTokList.ItemsSource = null;
        MainWindow.SetThreadExecutionState(0x80000001); // stay awake
        try
        {
            const double planning = 0.25;
            var plans = new Progress<FindProgress>(p =>
            {
                if (_saving != stop || planned > 0) return;
                Status.Text = p.Stage;
                Progress.Value = p.Fraction * planning;
            });
            var maker = new TikToks(_compressor, Claude, new BestParts(_compressor, Claude, Path.Combine(AppContext.BaseDirectory, "silero_vad.onnx")));
            var (info, find, taste, crop) = (_info, _find, _taste, _crop.Box);
            var plan = await Task.Run(() => maker.PlanAsync(Source, info, parts, find, taste, plans, stop.Token));
            planned = plan.Count;

            folder = TikToks.FolderFor(Source);
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "Descriptions.txt"), TikToks.Descriptions(plan), stop.Token);
            double total = plan.Sum(v => v.Length), done = 0;
            for (var i = 0; i < plan.Count; i++)
            {
                var video = plan[i];
                var start = done;
                Status.Text = $"Making TikTok {i + 1} of {plan.Count}: {video.Title}";
                var progress = new Progress<double>(p => { if (_saving == stop) Progress.Value = Math.Max(Progress.Value, planning + (1 - planning) * (start + p * video.Length) / total); });
                var file = Path.Combine(folder, TikToks.NameFor(i + 1, video));
                await Task.Run(() => maker.MakeAsync(Source, video, file, crop, progress, stop.Token));
                done += video.Length;
                made.Add(new MadeTikTok(file, video));
                TikTokList.ItemsSource = made.ToList();
            }
            var learned = !parts.SequenceEqual(_picked) && Learn(Kept());
            Status.Text = $"Made {plan.Count} TikTok{(plan.Count == 1 ? "" : "s")}, in the folder {Path.GetFileName(folder)} beside the video."
                + (learned ? " Leve will remember what you changed." : "");
        }
        catch (OperationCanceledException) { Status.Text = made.Count > 0 ? $"Stopped. {made.Count} of {planned} TikToks are finished." : "Stopped. Nothing was made."; }
        catch (Exception x)
        {
            Status.Text = x is UnauthorizedAccessException ? "Windows doesn't let Leve save in this video's folder. Copy the video somewhere else, such as Videos, and try again." : x.Message;
            if (planned == 0 && x is CompressException) await Claude.CheckAsync(); // signed out meanwhile, perhaps
        }
        finally
        {
            if (made.Count > 0)
            {
                _saved = made[0].File;
                ShowButton.Visibility = Visibility.Visible;
            }
            MainWindow.SetThreadExecutionState(0x80000000);
            _saving = null;
            Busy(false);
        }
    }

    private void CopyDescription_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not MadeTikTok made) return;
        try
        {
            Clipboard.SetText(made.Description);
            Status.Text = "Copied. Paste it in TikTok.";
        }
        catch (System.Runtime.InteropServices.ExternalException) { Status.Text = "Another app is using the clipboard. Try again."; }
    }
}
