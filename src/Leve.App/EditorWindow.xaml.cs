using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Leve.Core;

namespace Leve.App;

/// <summary>One row of "Parts to keep": two times as typed.</summary>
public sealed class PartRow : INotifyPropertyChanged
{
    private string _from = "", _to = "";
    public event PropertyChangedEventHandler? PropertyChanged;

    public string From { get => _from; set { _from = value; PropertyChanged?.Invoke(this, new(nameof(From))); } }
    public string To { get => _to; set { _to = value; PropertyChanged?.Invoke(this, new(nameof(To))); } }

    /// <summary>What happens in it, when Claude picked it.</summary>
    public string What { get; init; } = "";
    public bool HasWhat => What.Length > 0;

    /// <summary>The part, or null while the times don't make one.</summary>
    public Part? Read() => Times.Parse(From) is { } from && Times.Parse(To) is { } to && to > from ? new Part(from, to) : null;
}

/// <summary>A simple editor: keep some parts of a video, crop it, save it or only its sound.</summary>
public partial class EditorWindow : Window
{
    private readonly Compressor _compressor;
    private readonly Func<Options?> _mainOptions;
    private readonly CropFrame _crop = new();
    private VideoInfo? _info;
    private Player? _player;
    private double _duration;
    private double? _started;
    private CancellationTokenSource? _saving;
    private string? _saved;
    private bool _closed;
    private Queue<Part>? _result;

    public string Source { get; }
    public ObservableCollection<PartRow> Parts { get; } = [];
    public Task Opened { get; }
    internal Player? Player => _player;
    internal string? Saved => _saved;

    public EditorWindow(string source, Compressor compressor, Func<Options?> mainOptions)
    {
        (Source, _compressor, _mainOptions) = (source, compressor, mainOptions);
        InitializeComponent();
        Title = $"{Path.GetFileName(source)} · Leve by Noctera";
        MaxHeight = SystemParameters.WorkArea.Height;
        MainWindow.DarkTitle(this);
        PartList.ItemsSource = Parts;
        Parts.CollectionChanged += (_, _) => Refresh();
        Line.Sought += t => Go(t);
        Status.Text = "Opening the video…";
        SaveButton.IsEnabled = SoundButton.IsEnabled = false;
        Closed += (_, _) => _player?.Dispose();
        Opened = OpenAsync();
    }

    private async Task OpenAsync()
    {
        try
        {
            _info = await _compressor.ProbeAsync(Source);
            if (_info.Duration is not { } duration) throw new CompressException("This video doesn't say how long it is. Compress it in Leve first, then edit that copy.");
            _duration = duration;
        }
        catch (Exception e) when (e is CompressException or IOException)
        {
            Status.Text = e.Message;
            return;
        }
        if (_closed) return;
        _player = new Player(_compressor, Source, _info);
        _player.Moved += ShowPosition;
        _player.Ended += NextPart;
        Screen.Source = _player.Picture;
        Stage.Children.Add(_crop);
        Line.Duration = _duration;
        Controls.IsEnabled = Side.IsEnabled = TikTokPanel.IsEnabled = SaveButton.IsEnabled = true;
        SoundButton.IsEnabled = _info.AudioChannels > 0;
        Status.Text = "Play to where a part should start, and press the gold button. Press it again where it ends.";
        Best.IsEnabled = true;
        Refresh();
        _player.Show(0);
        await PrepareBestAsync();
    }

    // ---- Moving and playing ----

    private void Go(double seconds)
    {
        _result = null;
        // The very last moment has no picture of its own.
        _player?.Show(Math.Clamp(seconds, 0, Math.Max(_duration - 0.05, 0)));
    }

    private void Play_Click(object sender, RoutedEventArgs e) => PlayOrStop();

    public void PlayOrStop()
    {
        if (_player is null) return;
        _result = null;
        if (_player.IsPlaying) _player.Stop();
        else _player.Play(_player.Position >= _duration - 0.2 ? 0 : _player.Position);
    }

    private void PlayResult_Click(object sender, RoutedEventArgs e)
    {
        var kept = Kept();
        _player?.Stop();
        _result = new Queue<Part>(kept.Count > 0 ? kept : [new Part(0, _duration)]);
        NextPart();
    }

    private void NextPart()
    {
        if (_result is { } parts && parts.TryDequeue(out var part)) _player?.Play(part.From, part.To);
        else _result = null;
    }

    private void ShowPosition()
    {
        if (_player is null) return;
        Clock.Text = $"{Times.Say(_player.Position)} of {Times.Say(_duration)}";
        PlayButton.Content = _player.IsPlaying ? "Stop" : "Play";
        Line.Position = _player.Position;
        Line.InvalidateVisual();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_player is null || Keyboard.FocusedElement is TextBox || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return;
        var step = Keyboard.Modifiers == ModifierKeys.Shift ? 0.1 : 1;
        switch (e.Key)
        {
            case Key.Space when Keyboard.FocusedElement is not System.Windows.Controls.Primitives.ButtonBase: PlayOrStop(); break;
            case Key.K when Controls.IsEnabled && MarkButton.IsEnabled: Mark(); break;
            case Key.Left when Keyboard.FocusedElement is not RadioButton: Go(_player.Position - step); break;
            case Key.Right when Keyboard.FocusedElement is not RadioButton: Go(_player.Position + step); break;
            default: return;
        }
        e.Handled = true;
    }

    // ---- Parts ----

    private IReadOnlyList<Part> Kept() => Edit.Tidy(Parts.Select(p => p.Read()).OfType<Part>(), _duration);

    private void Mark_Click(object sender, RoutedEventArgs e) => Mark();

    /// <summary>Starts a part where the video is now, or ends the one that was started.</summary>
    private void Mark()
    {
        if (_player is null) return;
        var now = _player.Position;
        if (_started is not { } start) _started = now;
        else
        {
            _started = null;
            // The last picture is a moment before the end: that means the end.
            var (from, to) = (Math.Min(start, now), Math.Max(start, now));
            if (to >= _duration - 0.1) to = _duration;
            if (to - from >= 0.1) AddPart(Times.Say(from), Times.Say(to));
        }
        Refresh();
    }

    private void AddPart_Click(object sender, RoutedEventArgs e) => AddPart("", "");

    public void AddPart(string from, string to, string what = "")
    {
        var row = new PartRow { From = from, To = to, What = what };
        row.PropertyChanged += (_, _) => Refresh();
        // In the order they happen; an empty one goes last.
        var place = row.Read() is { } part ? Parts.TakeWhile(p => p.Read() is not { } other || other.From <= part.From).Count() : Parts.Count;
        Parts.Insert(place, row);
    }

    private void RemovePart_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is PartRow row) Parts.Remove(row);
    }

    private void Refresh()
    {
        var kept = Kept();
        Line.Parts = kept;
        Line.Started = _started;
        Line.InvalidateVisual();
        ShowLeftOut(kept);
        MarkButton.Content = _started is null ? "Start a part here" : "End the part here";
        ResultButton.IsEnabled = kept.Count > 0;
        PartsNote.Text = kept.Count == 0 ? "All of it, until you pick some. Times are minutes:seconds, like 1:30."
            : $"{(kept.Count == 1 ? "1 part" : $"{kept.Count} parts, joined")}: {Times.Say(kept.Sum(p => p.Length))} in all.";
    }

    // ---- Crop ----

    private void Shape_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is RadioButton { Tag: string shape }) Crop(shape);
    }

    public void Crop(string shape)
    {
        if (_info is null) return;
        if (Shapes.Children.OfType<RadioButton>().FirstOrDefault(b => (string)b.Tag == shape) is { } button) button.IsChecked = true;
        if (shape is "" or "free")
        {
            _crop.Shape = null;
            _crop.Box = shape == "" ? null : _crop.Box ?? new CropBox(0.1, 0.1, 0.8, 0.8);
            return;
        }
        var sides = shape.Split(':');
        _crop.Shape = CropBox.Shape(int.Parse(sides[0]), int.Parse(sides[1]), _info);
        _crop.Box = CropBox.Largest(_crop.Shape.Value);
    }

    // ---- Saving ----

    private async void SaveVideo_Click(object sender, RoutedEventArgs e)
    {
        if (_saving is not null) _saving.Cancel();
        else await SaveAsync(soundOnly: false);
    }

    private async void SaveSound_Click(object sender, RoutedEventArgs e) => await SaveAsync(soundOnly: true);

    public async Task SaveAsync(bool soundOnly, bool learn = true)
    {
        if (_saving is not null || _finding is not null || _info is null) return;
        if (ReadParts() is not { } parts) return;
        var edit = new Edit(parts, _crop.Box);
        if (!soundOnly && edit.IsNone)
        {
            Status.Text = "Nothing to change yet: pick a part to keep, or a crop.";
            return;
        }
        var options = new Options(Quality.High);
        if (!soundOnly && Lighter.IsChecked == true)
        {
            if (_mainOptions() is not { } main)
            {
                Status.Text = "The size in Leve's main window isn't a number. Fix it there first.";
                return;
            }
            options = main;
        }

        _player?.Stop();
        _result = null;
        using var stop = _saving = new CancellationTokenSource();
        Busy(true);
        Status.Text = soundOnly ? "Saving the sound…" : "Saving the video…";
        MainWindow.SetThreadExecutionState(0x80000001); // stay awake
        try
        {
            var output = soundOnly ? Compressor.OutputFor(Source, "sound", ".mp3") : Compressor.OutputFor(Source, "edited");
            var progress = new Progress<double>(p => Progress.Value = p);
            await Task.Run(() => soundOnly
                ? _compressor.SaveSoundAsync(Source, output, edit, progress, stop.Token)
                : _compressor.CompressAsync(Source, output, options, progress, stop.Token, edit));
            _saved = output;
            ShowButton.Visibility = Visibility.Visible;
            Status.Text = $"Saved beside the original as {Path.GetFileName(output)} ({QueuedVideo.Size(new FileInfo(output).Length)})."
                + (learn && Learn(Kept()) ? " Leve will remember what you changed." : "");
        }
        catch (OperationCanceledException) { Status.Text = "Stopped. Nothing was saved."; }
        catch (Exception x) when (x is CompressException or IOException or UnauthorizedAccessException) { Status.Text = x.Message; }
        finally
        {
            MainWindow.SetThreadExecutionState(0x80000000);
            _saving = null;
            Busy(false);
        }
    }

    /// <summary>The parts as typed, or null after saying what is wrong with them.</summary>
    private List<Part>? ReadParts()
    {
        if (Parts.FirstOrDefault(p => p.Read() is null) is { } bad)
        {
            Status.Text = bad.From.Trim() == "" && bad.To.Trim() == "" ? "Fill in or remove the empty part first."
                : $"\"{bad.From}\" to \"{bad.To}\" isn't a part of the video. Write times like 1:30, the earlier one first.";
            return null;
        }
        if (_started is not null)
        {
            Status.Text = "You started a part but didn't end it. Go to where it ends and press the gold button.";
            return null;
        }
        return Parts.Select(p => p.Read()!.Value).ToList();
    }

    /// <summary>Locks everything but the Stop button while something is being made.</summary>
    private void Busy(bool busy)
    {
        Side.IsEnabled = Controls.IsEnabled = _crop.IsEnabled = Best.IsEnabled = TikTokPanel.IsEnabled = !busy;
        SoundButton.IsEnabled = !busy && _info?.AudioChannels > 0;
        SaveButton.Content = busy ? "Stop" : "Save video";
        Progress.Value = 0;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy) ShowButton.Visibility = Visibility.Collapsed;
        else ShowBest();
    }

    private void Show_Click(object sender, RoutedEventArgs e)
    {
        if (_saved is not null) MainWindow.ShowInFolder(_saved);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_saving is not null && !SelfCheck.Running
            && MessageBox.Show(this, "Leve is still saving. Close the editor and stop it?", "Leve", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        _saving?.Cancel();
        _finding?.Cancel();
        _closed = true;
    }
}
