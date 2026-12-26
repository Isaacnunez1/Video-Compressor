using System.ComponentModel;

namespace Leve.App;

public enum VideoState { Waiting, Working, Done, Failed }

/// <summary>One row in the list.</summary>
public sealed class QueuedVideo(string source) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Source { get; } = source;
    public string Name { get; } = Path.GetFileName(source);
    public string? Output { get; private set; }
    public VideoState State { get; private set; }
    public string Note { get; private set; } = Describe(source);
    public double Progress { get; private set; }
    public CancellationTokenSource? Stop { get; set; }

    public bool IsWorking => State == VideoState.Working;
    public bool IsDone => State == VideoState.Done;
    public bool IsFailed => State == VideoState.Failed;
    public bool CanEdit => !IsWorking;
    public string RemoveText => IsWorking ? "Cancel" : "Remove";

    public void Wait() => Change(VideoState.Waiting, Describe(Source));

    public void Work(double progress)
    {
        Progress = progress;
        Change(VideoState.Working, $"Compressing, {Math.Floor(progress * 100)}%");
    }

    public void Finish(string output)
    {
        Output = output;
        long before = new FileInfo(Source).Length, after = new FileInfo(output).Length;
        Change(VideoState.Done, $"{Size(before)} → {Size(after)}, {Math.Floor((1 - (double)after / before) * 100)}% smaller");
    }

    public void Fail(string why) => Change(VideoState.Failed, why);

    private void Change(VideoState state, string note)
    {
        (State, Note) = (state, note);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null)); // all of them
    }

    private static string Describe(string file)
    {
        try { return Size(new FileInfo(file).Length); }
        catch (IOException) { return ""; }
    }

    public static string Size(long bytes) => bytes switch
    {
        >= 1_000_000_000 => $"{bytes / 1e9:0.00} GB",
        >= 100_000 => $"{bytes / 1e6:0.0} MB",
        _ => $"{Math.Ceiling(bytes / 1e3)} KB",
    };
}
