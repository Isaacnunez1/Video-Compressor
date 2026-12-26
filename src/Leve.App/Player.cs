using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Leve.Core;
using NAudio.Wave;

namespace Leve.App;

/// <summary>
/// Shows and plays a video through Leve's own ffmpeg, so every video Leve can compress can also be seen here
/// (Windows' own player lacks many formats, HEVC from phones among them). Used from the window's thread.
/// </summary>
internal sealed class Player : IDisposable
{
    private readonly Compressor _tools;
    private readonly string _source;
    private readonly VideoInfo _info;
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly int _width, _height;
    private Playing? _playing;
    private double? _wanted;
    private bool _showing, _disposed;

    public WriteableBitmap Picture { get; }
    public double Position { get; private set; }
    public bool IsPlaying => _playing is not null;

    public event Action? Moved;
    /// <summary>Playing reached its end by itself.</summary>
    public event Action? Ended;

    public Player(Compressor tools, string source, VideoInfo info)
    {
        (_tools, _source, _info) = (tools, source, info);
        var fit = Math.Min(1, Math.Min(960.0 / info.SeenWidth, 720.0 / info.SeenHeight));
        _width = Math.Max(2, (int)(info.SeenWidth * fit / 2) * 2);
        _height = Math.Max(2, (int)(info.SeenHeight * fit / 2) * 2);
        Picture = new WriteableBitmap(_width, _height, 96, 96, PixelFormats.Bgr32, null);
    }

    private static string Say(FormattableString text) => FormattableString.Invariant(text);

    private List<string> Pictures(double from, string filter) =>
        ["-ss", Say($"{from:0.###}"), "-i", _source, "-map", $"0:{_info.Index}", "-vf", $"{filter}scale={_width}:{_height}", "-f", "rawvideo", "-pix_fmt", "bgr0"];

    /// <summary>Stops, and shows the picture at a moment. Asked quickly many times (while dragging), it only fetches the latest.</summary>
    public async void Show(double seconds)
    {
        Stop();
        Position = seconds;
        Moved?.Invoke();
        _wanted = seconds;
        if (_showing) return;
        _showing = true;
        while (_wanted is { } at && !_disposed)
        {
            _wanted = null;
            var frame = await Task.Run(() => ReadOne(at));
            if (frame is not null && _playing is null && !_disposed) Draw(frame);
        }
        _showing = false;
    }

    private byte[]? ReadOne(double at)
    {
        try
        {
            using var process = _tools.StartReading([.. Pictures(at, ""), "-frames:v", "1"]);
            var frame = new byte[_width * _height * 4];
            return ReadFull(process.StandardOutput.BaseStream, frame) ? frame : null;
        }
        catch (Exception e) when (e is CompressException or IOException) { return null; }
    }

    public void Play(double from, double? until = null)
    {
        Stop();
        _wanted = null;
        Position = from;
        var playing = _playing = new Playing();
        Task.Run(() => Run(playing, from, until));
        Moved?.Invoke();
    }

    public void Stop()
    {
        if (_playing is not { } playing) return;
        _playing = null;
        playing.Stop();
        Moved?.Invoke();
    }

    private void Run(Playing playing, double from, double? until)
    {
        try
        {
            var fps = Math.Min(_info.Fps, 30);
            List<string> length = until is { } end ? ["-t", Say($"{Math.Max(end - from, 0.05):0.###}")] : [];
            using var pictures = playing.Keep(_tools.StartReading([.. Pictures(from, Say($"fps={fps:0.###},")), .. length]));
            var stream = pictures.StandardOutput.BaseStream;
            var frame = new byte[_width * _height * 4];
            var any = ReadFull(stream, frame);
            if (_info.AudioChannels > 0)
                playing.StartSound(playing.Keep(_tools.StartReading(["-ss", Say($"{from:0.###}"), "-i", _source, "-map", "0:a:0", "-f", "s16le", "-ar", "48000", "-ac", "2", .. length])));
            playing.Clock.Start();

            for (long n = 0; any && !playing.Stopped; n++, any = ReadFull(stream, frame))
            {
                var due = n / fps;
                var wait = due - playing.Time;
                while (wait > 0 && !playing.Stopped)
                {
                    Thread.Sleep(TimeSpan.FromSeconds(Math.Min(wait, 0.02)));
                    wait = due - playing.Time;
                }
                if (wait < -0.15 && n % 10 != 0) continue; // behind: skip pictures to stay with the sound
                _ui.Invoke(() =>
                {
                    if (_playing != playing) return;
                    Draw(frame);
                    Position = from + due;
                    Moved?.Invoke();
                });
            }
            _ui.BeginInvoke(() =>
            {
                if (_playing != playing) return;
                if (until is { } e) Position = e;
                Stop();
                Ended?.Invoke();
            });
        }
        catch (Exception e) when (e is CompressException or IOException or InvalidOperationException or ObjectDisposedException or TaskCanceledException)
        {
            _ui.BeginInvoke(() => { if (_playing == playing) Stop(); });
        }
        finally { playing.Stop(); }
    }

    private void Draw(byte[] frame) => Picture.WritePixels(new Int32Rect(0, 0, _width, _height), frame, _width * 4, 0);

    private static bool ReadFull(Stream stream, byte[] buffer) => stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) == buffer.Length;

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }

    /// <summary>One run of playing: its ffmpegs, its sound and its clock.</summary>
    private sealed class Playing
    {
        private readonly object _lock = new();
        private readonly List<Process> _processes = [];
        private WaveOutEvent? _sound;
        private double _before;

        public volatile bool Stopped;
        public Stopwatch Clock { get; } = new();

        public Process Keep(Process process)
        {
            lock (_lock)
            {
                _processes.Add(process);
                if (Stopped) Compressor.Kill(process);
            }
            return process;
        }

        /// <summary>Seconds played: what has been heard or, without sound (or once it is over), the time that has passed.</summary>
        public double Time
        {
            get
            {
                lock (_lock)
                {
                    if (_sound is null) return _before + Clock.Elapsed.TotalSeconds;
                    try { return _sound.GetPosition() / (48000.0 * 4); }
                    catch (NAudio.MmException) { return _before + Clock.Elapsed.TotalSeconds; }
                }
            }
        }

        public void StartSound(Process process)
        {
            var sound = new WaveOutEvent { DesiredLatency = 200 };
            try
            {
                sound.Init(new PipeSound(process.StandardOutput.BaseStream));
                lock (_lock)
                {
                    if (Stopped) { sound.Dispose(); return; }
                    sound.PlaybackStopped += (_, _) => SoundOver();
                    _sound = sound;
                    sound.Play();
                }
            }
            catch (NAudio.MmException) // no speakers: the picture plays by itself
            {
                lock (_lock) _sound = null;
                sound.Dispose();
                Compressor.Kill(process);
            }
        }

        private void SoundOver()
        {
            lock (_lock)
            {
                if (_sound is null) return;
                try { _before = _sound.GetPosition() / (48000.0 * 4); }
                catch (NAudio.MmException) { }
                Clock.Restart();
                _sound.Dispose();
                _sound = null;
            }
        }

        public void Stop()
        {
            WaveOutEvent? sound;
            lock (_lock)
            {
                Stopped = true;
                foreach (var process in _processes) Compressor.Kill(process);
                _processes.Clear();
                (sound, _sound) = (_sound, null);
            }
            sound?.Dispose();
        }
    }

    private sealed class PipeSound(Stream stream) : IWaveProvider
    {
        public WaveFormat WaveFormat { get; } = new(48000, 16, 2);

        public int Read(byte[] buffer, int offset, int count)
        {
            try { return stream.ReadAtLeast(buffer.AsSpan(offset, count), count, throwOnEndOfStream: false) / 4 * 4; }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { return 0; }
        }
    }
}
