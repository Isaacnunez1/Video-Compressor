using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Leve.Core;

/// <summary>Makes a video smaller with ffmpeg. The original is only ever read.</summary>
public sealed class Compressor(string ffmpeg = "ffmpeg", string ffprobe = "ffprobe")
{
    private const int AudioKbps = 128;

    /// <summary>The ffmpeg beside the app, or the one on the PATH where there is none (while developing).</summary>
    public static Compressor Find(string folder)
    {
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        string Tool(string name) => Path.Combine(folder, name + exe) is var own && File.Exists(own) ? own : name;
        return new Compressor(Tool("ffmpeg"), Tool("ffprobe"));
    }

    /// <summary>"holiday.mov" → "holiday-compressed.mp4" beside it, or "-compressed-2" if that is taken.</summary>
    public static string OutputFor(string source)
    {
        var stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source))!, Path.GetFileNameWithoutExtension(source) + "-compressed");
        var candidate = stem + ".mp4";
        for (var n = 2; File.Exists(candidate); n++) candidate = $"{stem}-{n}.mp4";
        return candidate;
    }

    /// <summary>Compresses <paramref name="source"/> into an MP4. The output only appears once everything went well.</summary>
    public async Task CompressAsync(string source, string output, Options options, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        source = Path.GetFullPath(source);
        output = Path.GetFullPath(output);
        if (File.Exists(output)) throw new CompressException("There is already a file with that name.");
        if (!File.Exists(source)) throw new CompressException("The video isn't there any more. Was it moved?");
        var info = await ProbeAsync(source, cancel);
        var before = new FileInfo(source).Length;
        var limit = options.SizeMb * 1e6;
        if (before <= limit) throw new CompressException(Say($"Already under {options.SizeMb:0.##} MB, so there's nothing to do."));
        var plan = options.SizeMb is null ? null : SizePlan.For(info, options);

        List<string> input =
        [
            "-i", source, "-map", $"0:{info.Index}", "-vf", Filter(info, options, plan?.MaxHeight ?? options.MaxHeight),
            "-c:v", options.Codec == Codec.H264 ? "libx264" : "libx265", "-preset", "medium",
        ];
        if (options.Codec == Codec.H265) input.AddRange(["-tag:v", "hvc1"]); // Apple's players need this tag
        List<string> sound = [];
        if (info.AudioChannels > 0)
        {
            sound.AddRange(["-map", "0:a:0", "-c:a", "aac", "-b:a", $"{plan?.AudioKbps ?? AudioKbps}k"]);
            if (info.AudioChannels > 2) sound.AddRange(["-ac", "2"]);
        }

        // Beside the output, so the last step is only a rename on the same disk.
        var work = Path.Combine(Path.GetDirectoryName(output)!, ".leve-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            try
            {
                Directory.CreateDirectory(work).Attributes |= FileAttributes.Hidden;
            }
            catch (UnauthorizedAccessException)
            {
                throw new CompressException("Windows doesn't let Leve save in this video's folder. Copy the video somewhere else, such as Videos, and try again.");
            }
            var partial = Path.Combine(work, "out.mp4");
            List<string> finish = [.. sound, "-movflags", "+faststart", partial];

            if (plan is null)
            {
                List<string> rate = ["-crf", Say($"{options.Crf}")];
                if (options.Codec == Codec.H265) rate.AddRange(["-x265-params", "log-level=error"]);
                await RunAsync([.. input, .. rate, .. finish], work, info.Duration, 0, 1, progress, cancel);
            }
            else
            {
                var kbps = plan.VideoKbps;
                Task Pass(int number, List<string> target)
                {
                    List<string> rate = ["-b:v", Say($"{(int)(kbps * 1000)}")];
                    // The log's name is relative (the colon of a Windows drive would break the option) and given to the
                    // encoder itself: ffmpeg's own -passlogfile numbers it differently from version to version.
                    // The rest makes x264's first pass quick, as ffmpeg's -pass 1 does; x265 does that by itself.
                    rate.AddRange(options.Codec == Codec.H265
                        ? ["-x265-params", $"log-level=error:pass={number}:stats=x265.log"]
                        : ["-x264-params", $"pass={number}:stats=x264.log" + (number == 1 ? ":ref=1:me=dia:subme=2:trellis=0:8x8dct=0" : "")]);
                    return RunAsync([.. input, .. rate, .. target], work, info.Duration, (number - 1) / 2.0, 0.5, progress, cancel);
                }

                await Pass(1, ["-an", "-f", "null", "-"]);
                for (var attempt = 1; ; attempt++)
                {
                    await Pass(2, finish);
                    var size = new FileInfo(partial).Length;
                    if (size <= limit) break;
                    if (attempt == 4) throw new CompressException(Say($"Leve couldn't get this video under {options.SizeMb:0.##} MB. Try a larger size or a lower resolution."));
                    kbps *= limit!.Value / size * 0.96; // the encoder overshot: lower the bitrate by as much, and a bit more
                }
            }

            if (new FileInfo(partial).Length >= before)
                throw new CompressException("Already well compressed: the result would be bigger. Try a smaller quality, a lower resolution or an exact size.");
            File.Move(partial, output);
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // a virus scanner may still hold a file
        }
    }

    public async Task<VideoInfo> ProbeAsync(string source, CancellationToken cancel = default)
    {
        using var process = Start(ffprobe, ["-v", "error", "-show_streams", "-show_format", "-of", "json", source], null);
        using var stop = cancel.Register(() => Kill(process));
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var json = await process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        await errors;
        await process.WaitForExitAsync(CancellationToken.None);
        cancel.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new CompressException("Leve can't read this file as a video.");
        return VideoInfo.Parse(json);
    }

    private static string Filter(VideoInfo info, Options options, int? maxHeight)
    {
        // ffmpeg has already turned phone videos upright here, so iw and ih are as seen.
        // Never enlarges, and keeps both sides even, as the encoders require.
        var limit = maxHeight ?? 100000;
        var scale = $"scale=w='if(gte(iw,ih),-2,trunc(min(iw,{limit})/2)*2)':h='if(gte(iw,ih),trunc(min(ih,{limit})/2)*2,-2)'";
        if (info.HdrTransfer is null) return scale + ",format=yuv420p";
        if (options.Codec == Codec.H265) return scale + ",format=yuv420p10le"; // H.265 keeps the HDR
        // H.264 can't carry HDR well: bring its brightness and colours down to an ordinary screen's.
        return scale + $",zscale=tin={info.HdrTransfer}:pin=bt2020:min=bt2020nc:rin=tv:t=linear:npl=203,format=gbrpf32le,"
            + "zscale=p=bt709,tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p";
    }

    private async Task RunAsync(IEnumerable<string> arguments, string folder, double? duration, double from, double share, IProgress<double>? progress, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        using var process = Start(ffmpeg, ["-y", "-nostdin", "-hide_banner", "-loglevel", "error", "-nostats", "-progress", "pipe:1", .. arguments], folder);
        using var stop = cancel.Register(() => Kill(process));
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } // the PC stays comfortable to use meanwhile
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }

        var problem = ""; // the first complaint says what went wrong; the later ones only follow from it
        var full = false;
        var errors = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(CancellationToken.None) is { } line)
            {
                if (problem.Length == 0) problem = line.Trim();
                full |= line.Contains("No space left", StringComparison.OrdinalIgnoreCase);
            }
        }, CancellationToken.None);
        while (await process.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
        {
            if (duration is { } total && line.StartsWith("out_time_us=", StringComparison.Ordinal)
                && long.TryParse(line.AsSpan(12), CultureInfo.InvariantCulture, out var microseconds))
                progress?.Report(from + share * Math.Clamp(microseconds / 1e6 / total, 0, 1));
        }
        await errors;
        await process.WaitForExitAsync(CancellationToken.None);
        cancel.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new CompressException(full
                ? "The disk is full. Free up some space and try again."
                : $"This video couldn't be compressed ({(problem.Length > 0 ? problem : $"ffmpeg code {process.ExitCode}")}).");
        progress?.Report(from + share);
    }

    private static Process Start(string tool, IEnumerable<string> arguments, string? folder)
    {
        var start = new ProcessStartInfo(tool, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = folder ?? "",
        };
        try { return Process.Start(start)!; }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new CompressException("Leve's video engine (ffmpeg) is missing. Install Leve again to put it back.");
        }
    }

    private static void Kill(Process process)
    {
        try { process.Kill(true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } // already over
    }

    private static string Say(FormattableString text) => FormattableString.Invariant(text);
}
