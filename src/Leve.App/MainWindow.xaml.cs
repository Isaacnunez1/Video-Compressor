using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Leve.Core;
using Microsoft.Win32;

namespace Leve.App;

public partial class MainWindow : Window
{
    private readonly Compressor _compressor = Compressor.Find(AppContext.BaseDirectory);
    private bool _running, _stopping, _updating;
    private AvailableUpdate? _update;

    public ObservableCollection<QueuedVideo> Videos { get; } = [];

    public MainWindow()
    {
        InitializeComponent();
        VideoList.ItemsSource = Videos;
        UpdateStatus.Text = $"Leve by Noctera · Version {Updater.Current}";
        Videos.CollectionChanged += (_, _) => Refresh();
        MaxHeight = SystemParameters.WorkArea.Height;
        DarkTitle(this);
        // Windows is shutting down or an installer needs Leve closed: go without asking.
        Application.Current.SessionEnding += (_, _) => StopAll();
        Refresh();
    }

    // ---- The list ----

    public void Add(IEnumerable<string> files)
    {
        foreach (var file in files.Where(File.Exists))
            if (!Videos.Any(v => v.State is VideoState.Waiting or VideoState.Working && string.Equals(v.Source, file, StringComparison.OrdinalIgnoreCase)))
                Videos.Add(new QueuedVideo(file));
    }

    private void Choose_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose videos",
            Multiselect = true,
            Filter = "Videos|*.mp4;*.mov;*.mkv;*.avi;*.webm;*.wmv;*.m4v;*.mts;*.m2ts;*.ts;*.flv;*.mpg;*.mpeg;*.3gp;*.ogv|All files|*.*",
        };
        if (dialog.ShowDialog(this) == true) Add(dialog.FileNames);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        var files = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = files ? DragDropEffects.Copy : DragDropEffects.None;
        DropButton.Tag = files ? "over" : null;
        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e) => DropButton.Tag = null;

    private void Window_Drop(object sender, DragEventArgs e)
    {
        DropButton.Tag = null;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) Add(files);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not QueuedVideo video) return;
        video.Stop?.Cancel();
        Videos.Remove(video);
    }

    private void Show_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is QueuedVideo { Output: { } output }) ShowInFolder(output);
    }

    public static void ShowInFolder(string file) => Process.Start("explorer.exe", $"/select,\"{file}\"")?.Dispose();

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is QueuedVideo video) OpenEditor(video.Source);
    }

    /// <summary>The editor for a video: the one already open for it, or a new one.</summary>
    public EditorWindow OpenEditor(string file)
    {
        var editor = Application.Current.Windows.OfType<EditorWindow>().FirstOrDefault(w => w.Source == file)
            ?? new EditorWindow(file, _compressor, ReadOptions);
        editor.Show();
        editor.Activate();
        return editor;
    }

    // ---- Compressing ----

    private void SizeBox_Focus(object sender, KeyboardFocusChangedEventArgs e) => ExactSize.IsChecked = true;

    private Options? ReadOptions()
    {
        double? size = null;
        if (ExactSize.IsChecked == true)
        {
            if (!double.TryParse(SizeBox.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var mb) || mb <= 0)
            {
                Status.Text = "Type a size in MB, such as 25.";
                SizeBox.Focus();
                SizeBox.SelectAll();
                return null;
            }
            size = mb;
        }
        var quality = High.IsChecked == true ? Quality.High : Small.IsChecked == true ? Quality.Small : Quality.Balanced;
        int? height = Height1080.IsChecked == true ? 1080 : Height720.IsChecked == true ? 720 : Height480.IsChecked == true ? 480 : null;
        return new Options(quality, H265.IsChecked == true ? Codec.H265 : Codec.H264, size, height);
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_running) StopAll();
        else await RunQueueAsync();
    }

    private void StopAll()
    {
        _stopping = true;
        foreach (var video in Videos) video.Stop?.Cancel();
    }

    /// <summary>Compresses everything that is waiting, one at a time (ffmpeg already uses the whole processor), including videos added meanwhile.</summary>
    public async Task RunQueueAsync()
    {
        if (_running || ReadOptions() is not { } options) return;
        _running = true;
        _stopping = false;
        Refresh();
        // The PC doesn't fall asleep half way.
        SetThreadExecutionState(0x80000001);
        try
        {
            while (!_stopping && Videos.FirstOrDefault(v => v.State == VideoState.Waiting) is { } video)
                await CompressAsync(video, options);
        }
        finally
        {
            SetThreadExecutionState(0x80000000);
            _running = false;
            Refresh();
        }
    }

    private async Task CompressAsync(QueuedVideo video, Options options)
    {
        using var stop = video.Stop = new CancellationTokenSource();
        var output = Compressor.OutputFor(video.Source);
        video.Work(0);
        Refresh();
        try
        {
            // Progress can arrive just after the end: only a video still being worked on shows it.
            var progress = new Progress<double>(p => { if (video.IsWorking) video.Work(p); });
            await Task.Run(() => _compressor.CompressAsync(video.Source, output, options, progress, stop.Token));
            video.Finish(output);
        }
        catch (OperationCanceledException) { video.Wait(); }
        catch (CompressException e) { video.Fail(e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { video.Fail(e.Message); }
        finally { video.Stop = null; }
    }

    private void Refresh()
    {
        var waiting = Videos.Count(v => v.State == VideoState.Waiting);
        Settings.IsEnabled = !_running;
        Settings.Opacity = _running ? 0.5 : 1;
        StartButton.Content = _running ? "Stop" : waiting > 1 ? $"Compress {waiting} videos" : "Compress";
        StartButton.IsEnabled = _running || waiting > 0;
        var done = Videos.Count(v => v.IsDone);
        Status.Text = _running ? (waiting > 0 ? $"Working. {waiting} more waiting." : "Working on the last one.")
            : waiting > 0 ? "The lighter copy is saved beside the original."
            : done > 0 ? "Done. The lighter copies are beside the originals."
            : "Add a video to begin.";
        UpdateButton.IsEnabled = !_updating && !(_running && _update is not null);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_running && !_stopping && !SelfCheck.Running
            && MessageBox.Show(this, "A video is still being compressed. Close Leve and stop it?", "Leve", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        StopAll();
    }

    // ---- Updates ----

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_update is null) await CheckForUpdateAsync(asked: true);
        else await InstallUpdateAsync(_update);
    }

    /// <summary>Looks for a newer Leve. Quiet about problems unless the person asked.</summary>
    public async Task CheckForUpdateAsync(bool asked)
    {
        _updating = true;
        Refresh();
        if (asked) UpdateStatus.Text = "Checking…";
        try
        {
            _update = await Updater.CheckAsync();
            if (_update is not null)
            {
                UpdateStatus.Text = $"Leve {_update.Version} is ready to install.";
                UpdateButton.Content = "Update and reopen";
            }
            else if (asked) UpdateStatus.Text = $"Version {Updater.Current} is the newest.";
        }
        catch (Exception x) when (x is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (asked) UpdateStatus.Text = "Leve couldn't check for updates. Try again later.";
        }
        _updating = false;
        Refresh();
    }

    private async Task InstallUpdateAsync(AvailableUpdate update)
    {
        _updating = true;
        Refresh();
        UpdateProgress.Value = 0;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateStatus.Text = $"Downloading Leve {update.Version}…";
        try
        {
            var installer = await Updater.DownloadAsync(update, new Progress<double>(p => UpdateProgress.Value = p));
            if (_running || Application.Current.Windows.OfType<EditorWindow>().Any()) UpdateStatus.Text = "Downloaded. Finish your videos and close the editor, then press Update again.";
            else
            {
                Updater.RunInstaller(installer);
                Application.Current.Shutdown();
                return;
            }
        }
        catch (Exception x) when (x is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or Win32Exception)
        {
            UpdateStatus.Text = $"The update didn't work: {x.Message}";
        }
        UpdateProgress.Visibility = Visibility.Collapsed;
        _updating = false;
        Refresh();
    }

    public static void DarkTitle(Window window) => window.SourceInitialized += (_, _) =>
    {
        var dark = 1;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 20 /* dark title bar */, ref dark, sizeof(int));
    };

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("kernel32.dll")]
    public static extern uint SetThreadExecutionState(uint flags);
}
