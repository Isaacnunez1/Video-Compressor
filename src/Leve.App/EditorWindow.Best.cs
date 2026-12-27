using System.Windows;
using Leve.Core;
using Leve.Core.Best;

namespace Leve.App;

/// <summary>A moment that isn't in the result, to put back with one click.</summary>
public sealed record LeftOut(Moment Moment)
{
    public string When => $"{Times.Say(Moment.From)} to {Times.Say(Moment.To)}";
    public string What => Moment.What;
}

/// <summary>The part of the editor where Claude picks the best parts, and Leve learns from what the person changes.</summary>
public partial class EditorWindow
{
    private Taste _taste = Taste.Load();
    private Find? _find;
    private CancellationTokenSource? _finding;

    private static Claude Claude => ClaudeSetup.Claude;
    internal Find? Found => _find;

    /// <summary>Shows what was found before in this video, and whether Claude is ready.</summary>
    private async Task PrepareBestAsync()
    {
        Wishes.Text = _taste.Wishes;
        if (Taste.FindFor(Source) is { } before)
        {
            Use(before);
            Status.Text = "These are the parts picked last time.";
        }
        ShowBest();
        if (Claude.State != ClaudeState.Ready) await Claude.CheckAsync();
        ShowBest();
    }

    private void ShowBest()
    {
        FindButton.IsEnabled = _saving is null;
        FindButton.Content = _finding is not null ? "Stop" : Claude.State switch
        {
            ClaudeState.NotInstalled => "Set up Claude",
            ClaudeState.SignedOut => "Sign in to Claude",
            _ => _find is null ? "Find the best parts" : "Find them again",
        };
        BestNote.Text = Claude.State switch
        {
            ClaudeState.NotInstalled => "Claude watches the video and picks the parts. Leve reaches your own Claude account through Claude Code, Anthropic's app, and installs it for you.",
            ClaudeState.SignedOut => "Sign in to your Claude account in the browser. Leve waits for you here.",
            _ => $"Your Claude account{(Claude.Email is { } email ? $" ({email})" : "")} gets the words said and small still pictures. The video itself stays on this PC."
                + (Engines.Choose().Ready ? "" : " The first time, Leve also downloads speech recognition (482 MB)."),
        };
        LearnedNote.Text = _taste.Lessons.Count switch
        {
            0 => "Leve learns from what you change before you save.",
            1 => "Leve learned from your changes to 1 video.",
            var n => $"Leve learned from your changes to {n} videos.",
        };
        ForgetButton.Visibility = _taste.Lessons.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Find_Click(object sender, RoutedEventArgs e)
    {
        if (_finding is not null) _finding.Cancel();
        else await FindBestAsync();
    }

    /// <returns>Whether something was picked.</returns>
    public async Task<bool> FindBestAsync(bool save = true)
    {
        if (_finding is not null || _saving is not null || _info is null) return false;
        double? minutes = null;
        if (Minutes.Text.Trim().Length > 0)
        {
            if (!double.TryParse(Minutes.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var m) || m <= 0)
            {
                Status.Text = "Type the length in minutes, such as 20, or leave it empty.";
                return false;
            }
            minutes = m;
        }
        if (Parts.Count > 0 && _find is null
            && MessageBox.Show(this, "Leve's picks will take the place of the parts you have now. Go on?", "Leve", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;

        using var stop = _finding = new CancellationTokenSource();
        var found = false;
        ShowBest();
        TikTokPanel.IsEnabled = Side.IsEnabled = SaveButton.IsEnabled = SoundButton.IsEnabled = Wishes.IsEnabled = Minutes.IsEnabled = MarkButton.IsEnabled = false;
        MainWindow.SetThreadExecutionState(0x80000001); // stay awake
        try
        {
            if (Claude.State != ClaudeState.Ready)
            {
                if (Claude.State == ClaudeState.NotInstalled)
                {
                    Status.Text = "Installing Claude Code…";
                    await ClaudeSetup.InstallAsync();
                }
                else
                {
                    Status.Text = "Sign in to Claude in your browser…";
                    await ClaudeSetup.SignInAsync(stop.Token);
                }
                Status.Text = Claude.State == ClaudeState.Ready ? "Claude is ready. Press Find the best parts." : "Now sign in to Claude.";
                return false;
            }

            _taste = Taste.Load(); // another editor may have learned something
            _taste.Wishes = Wishes.Text.Trim();
            _taste.Save();
            Progress.Value = 0;
            Progress.Visibility = Visibility.Visible;
            var progress = new Progress<FindProgress>(p =>
            {
                if (_finding != stop) return;
                Status.Text = p.Stage;
                Progress.Value = p.Fraction;
            });
            var best = new BestParts(_compressor, Claude, Path.Combine(AppContext.BaseDirectory, "silero_vad.onnx"));
            var (info, taste) = (_info, _taste);
            var find = await Task.Run(() => best.FindAsync(Source, info, taste, minutes, progress, stop.Token));
            Taste.Remember(find);
            if (_closed) return false;
            Use(find);
            found = true;
            Status.Text = $"Picked {Times.Say(find.Picks.Sum(p => p.Length))} of {Times.Say(_duration)}. Change what you like, then save: Leve learns from it."
                + (best.Note is { } note ? " " + note : "");
        }
        catch (OperationCanceledException) { Status.Text = "Stopped."; }
        catch (Exception x)
        {
            Status.Text = x.Message;
            if (x is CompressException) await Claude.CheckAsync(); // signed out meanwhile, perhaps
        }
        finally
        {
            MainWindow.SetThreadExecutionState(0x80000000);
            _finding = null;
            Progress.Visibility = Visibility.Collapsed;
            TikTokPanel.IsEnabled = Side.IsEnabled = SaveButton.IsEnabled = Wishes.IsEnabled = Minutes.IsEnabled = MarkButton.IsEnabled = true;
            SoundButton.IsEnabled = _info.AudioChannels > 0;
            ShowBest();
        }
        if (found && save && AutoSave.IsChecked == true) await SaveAsync(soundOnly: false, learn: false); // nobody looked at it, so there's nothing to learn
        return found;
    }

    /// <summary>Puts the picks in the list, each with what happens in it.</summary>
    private void Use(Find find)
    {
        _find = null;
        _started = null;
        Parts.Clear();
        foreach (var pick in find.Picks) AddPart(Times.Say(pick.From), Times.Say(pick.To), Describe(find, pick));
        _find = find;
        _picked = Kept();
        Refresh();
    }

    private static string Describe(Find find, Part part) => string.Join(". ", find.Moments
        .Where(m => Shared(m, [part]) >= m.Part.Length / 2).OrderByDescending(m => m.Score).Take(2).OrderBy(m => m.From).Select(m => m.What.TrimEnd('.')));

    private static double Shared(Moment m, IEnumerable<Part> parts) => parts.Sum(p => Math.Max(0, Math.Min(m.To, p.To) - Math.Max(m.From, p.From)));

    /// <summary>The best of what isn't kept, in the order it happens.</summary>
    private void ShowLeftOut(IReadOnlyList<Part> kept)
    {
        var left = _find is null || kept.Count == 0 ? [] : _find.Moments.Where(m => m.Score > 1 && Shared(m, kept) < m.Part.Length / 2)
            .OrderByDescending(m => m.Score).Take(12).OrderBy(m => m.From).Select(m => new LeftOut(m)).ToList();
        LeftOutList.ItemsSource = left;
        LeftOutPanel.Visibility = left.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PutBack_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is LeftOut left) PutBack(left);
    }

    internal void PutBack(LeftOut left) => AddPart(Times.Say(left.Moment.From), Times.Say(left.Moment.To), left.What);

    private void SeeLeftOut_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is LeftOut left) _player?.Play(left.Moment.From, left.Moment.To);
    }

    private void SeePart_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is PartRow row && row.Read() is { } part) _player?.Play(part.From, Math.Min(part.To, _duration));
    }

    /// <summary>Compares what was saved with what was picked. True when there was something to compare.</summary>
    private bool Learn(IReadOnlyList<Part> kept)
    {
        if (_find is null) return false;
        try
        {
            _taste = Taste.Load();
            _taste.Learn(_find, kept);
            _taste.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        return true;
    }

    private void Forget_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Forget everything Leve learned from your changes? What you wrote about what you like stays.", "Leve", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _taste = Taste.Load();
        _taste.Lessons.Clear();
        _taste.Save();
        ShowBest();
    }
}
