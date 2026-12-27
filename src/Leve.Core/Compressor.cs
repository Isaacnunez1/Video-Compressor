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
    public static string OutputFor(string source, string ending = "compressed", string type = ".mp4")
    {
        var stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source))!, Path.GetFileNameWithoutExtension(source) + "-" + ending);
        var candidate = stem + type;
        for (var n = 2; File.Exists(candidate); n++) candidate = $"{stem}-{n}{type}";
        return candidate;
    }

    /// <summary>
    /// Compresses <paramref name="source"/>, or the parts of it in <paramref name="edit"/>, into an MP4.
    /// The output only appears once everything went well.
    /// </summary>
    public async Task CompressAsync(string source, string output, Options options, IProgress<double>? progress = null, CancellationToken cancel = default, Edit? edit = null)
    {
        (source, var info, edit) = await PrepareAsync(source, output, edit, cancel);
        var before = new FileInfo(source).Length;
        var limit = options.SizeMb * 1e6;
        if (edit.IsNone && before <= limit) throw new CompressException(Say($"Already under {options.SizeMb:0.##} MB, so there's nothing to do."));
        var result = After(info, edit);
        var plan = options.SizeMb is null ? null : SizePlan.For(result, options);
        // A short piece of a video has room to spare: more than the original's own bitrate would only waste it.
        if (plan is not null && info.Duration is { } whole) plan = plan with { VideoKbps = Math.Min(plan.VideoKbps, before * 8 / 1000.0 / whole) };

        var look = Filter(info, options, edit.Crop, plan?.MaxHeight ?? options.MaxHeight);
        List<string> encode = ["-c:v", options.Codec == Codec.H264 ? "libx264" : "libx265", "-preset", "medium"];
        if (options.Codec == Codec.H265) encode.AddRange(["-tag:v", "hvc1"]); // Apple's players need this tag
        List<string> sound = [];
        if (info.AudioChannels > 0)
        {
            sound.AddRange(["-c:a", "aac", "-b:a", $"{plan?.AudioKbps ?? AudioKbps}k"]);
            if (info.AudioChannels > 2) sound.AddRange(["-ac", "2"]);
        }

        await IntoAsync(output, async partial =>
        {
            var work = Path.GetDirectoryName(partial)!;
            List<string> picture = [.. Read(source, info, edit, look, false), .. encode];
            List<string> both = [.. Read(source, info, edit, look, info.AudioChannels > 0), .. encode];
            List<string> finish = [.. sound, "-movflags", "+faststart", partial];

            if (plan is null)
            {
                List<string> rate = ["-crf", Say($"{options.Crf}")];
                if (options.Codec == Codec.H265) rate.AddRange(["-x265-params", "log-level=error"]);
                await RunAsync([.. both, .. rate, .. finish], work, result.Duration, 0, 1, progress, cancel);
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
                    return RunAsync([.. number == 1 ? picture : both, .. rate, .. target], work, result.Duration, (number - 1) / 2.0, 0.5, progress, cancel);
                }

                await Pass(1, ["-f", "null", "-"]);
                for (var attempt = 1; ; attempt++)
                {
                    await Pass(2, finish);
                    var size = new FileInfo(partial).Length;
                    if (size <= limit) break;
                    if (attempt == 4) throw new CompressException(Say($"Leve couldn't get this video under {options.SizeMb:0.##} MB. Try a larger size or a lower resolution."));
                    kbps *= limit!.Value / size * 0.96; // the encoder overshot: lower the bitrate by as much, and a bit more
                }
            }

            if (edit.IsNone && new FileInfo(partial).Length >= before)
                throw new CompressException("Already well compressed: the result would be bigger. Try a smaller quality, a lower resolution or an exact size.");
        });
    }

    /// <summary>Saves only the sound, or the sound of the parts in <paramref name="edit"/>, as an MP3.</summary>
    public async Task SaveSoundAsync(string source, string output, Edit? edit = null, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        (source, var info, edit) = await PrepareAsync(source, output, edit, cancel);
        if (info.AudioChannels == 0) throw new CompressException("This video has no sound.");
        await IntoAsync(output, partial => RunAsync([.. Read(source, info, edit, null, true), "-c:a", "libmp3lame", "-q:a", "2", "-ac", info.AudioChannels == 1 ? "1" : "2", partial],
            Path.GetDirectoryName(partial)!, After(info, edit).Duration, 0, 1, progress, cancel));
    }

    /// <summary>
    /// Makes a tall 1080 x 1920 video of the parts: the middle of the picture large, over a blurred dark copy that fills the frame, with text on it.
    /// </summary>
    /// <param name="subtitles">The text, in the ASS format.</param>
    /// <param name="brighten">Lifts footage that is hard to see on a phone.</param>
    internal async Task MakeTallAsync(string source, string output, Edit edit, string subtitles, bool brighten, IProgress<double>? progress, CancellationToken cancel)
    {
        (source, var info, edit) = await PrepareAsync(source, output, edit, cancel);
        var result = After(info, edit);
        var first = Filter(info, new Options(), edit.Crop, 1080) + ",fps=30" + (brighten ? ",curves=all='0/0 0.12/0.2 0.4/0.55 1/1'" : "");
        // A recording that is tall already fills the frame.
        var look = result.Width * 1.3 <= result.Height
            ? first + ",scale=1080:1920:force_original_aspect_ratio=increase,crop=1080:1920,setsar=1"
            : first + ",split[front][back];[back]scale=270:480:force_original_aspect_ratio=increase,crop=270:480,gblur=sigma=14,eq=brightness=-0.12,scale=1080:1920,setsar=1[behind];"
                + "[front]crop=w='min(iw,ih*10/9)':h=ih,scale=1080:-2:flags=lanczos,unsharp=5:5:0.4,setsar=1[large];[behind][large]overlay=x=0:y=440+(972-h)/2";
        look += ",ass=text.ass:fontsdir=fonts,format=yuv420p";
        await IntoAsync(output, async partial =>
        {
            var work = Path.GetDirectoryName(partial)!;
            await File.WriteAllTextAsync(Path.Combine(work, "text.ass"), subtitles, cancel);
            Directory.CreateDirectory(Path.Combine(work, "fonts"));
            Best.BestParts.WriteResource("Leve.Core.InterExtraBold.ttf", Path.Combine(work, "fonts", "InterExtraBold.ttf"));
            var sound = info.AudioChannels > 0;
            List<string> how = ["-c:v", "libx264", "-preset", "medium", "-crf", "18", "-r", "30"];
            if (sound) how.AddRange(["-c:a", "aac", "-b:a", "192k", "-ar", "48000", "-ac", "2"]);
            await RunAsync([.. Read(source, info, edit, look, sound, "acompressor=threshold=-30dB:ratio=3:attack=5:release=200:makeup=4,loudnorm=I=-15:TP=-1.5:LRA=11"), .. how, "-movflags", "+faststart", partial],
                work, result.Duration, 0, 1, progress, cancel);
        });
    }

    private async Task<(string Source, VideoInfo Info, Edit Edit)> PrepareAsync(string source, string output, Edit? edit, CancellationToken cancel)
    {
        if (File.Exists(output)) throw new CompressException("There is already a file with that name.");
        source = Path.GetFullPath(source);
        if (!File.Exists(source)) throw new CompressException("The video isn't there any more. Was it moved?");
        var info = await ProbeAsync(source, cancel);
        edit ??= Edit.None;
        var parts = Edit.Tidy(edit.Parts, info.Duration);
        if (parts.Count == 0 && edit.Parts.Count > 0) throw new CompressException("Those parts are outside the video.");
        return (source, info, edit with { Parts = parts });
    }

    /// <summary>What the video is once edited.</summary>
    private static VideoInfo After(VideoInfo info, Edit edit) => info with
    {
        Width = (int)(info.SeenWidth * (edit.Crop?.Width ?? 1)),
        Height = (int)(info.SeenHeight * (edit.Crop?.Height ?? 1)),
        Sideways = false,
        Duration = edit.Parts.Count > 0 ? edit.Parts.Sum(p => p.Length) : info.Duration,
    };

    /// <summary>The arguments that open the video, take the parts to keep, join them and pick the streams for the output.</summary>
    /// <param name="look">The filter for the picture; null leaves the picture out.</param>
    private static List<string> Read(string source, VideoInfo info, Edit edit, string? look, bool sound, string soundLook = "anull")
    {
        List<string> arguments = [];
        // Each part is opened by itself, starting there: what is skipped is never decoded.
        // With many parts, fewer threads for each keeps the memory they take in check.
        foreach (var part in edit.Parts) arguments.AddRange([.. edit.Parts.Count > 6 ? new[] { "-threads", "2" } : [], "-ss", Say($"{part.From:0.###}"), "-t", Say($"{part.Length:0.###}"), "-i", source]);
        if (edit.Parts.Count == 0) arguments.AddRange(["-i", source]);

        var count = Math.Max(edit.Parts.Count, 1);
        string picture = $"[0:{info.Index}]", audio = "[0:a:0]", join = "";
        if (count > 1)
        {
            // A moment's fade at each end of the sound, or the joins would click.
            if (sound) join = string.Concat(edit.Parts.Select((p, i) => Say($"[{i}:a:0]afade=t=in:d=0.03,afade=t=out:st={Math.Max(p.Length - 0.03, 0):0.###}:d=0.03[a{i}];")));
            join += string.Concat(Enumerable.Range(0, count).Select(i => (look is null ? "" : $"[{i}:{info.Index}]") + (sound ? $"[a{i}]" : "")))
                + $"concat=n={count}:v={(look is null ? 0 : 1)}:a={(sound ? 1 : 0)}" + (look is null ? "" : "[v]") + (sound ? "[a]" : "") + ";";
            (picture, audio) = ("[v]", "[a]");
        }
        arguments.AddRange(["-filter_complex", join + string.Join(";", new[]
        {
            look is null ? null : $"{picture}{look}[picture]",
            sound ? $"{audio}{soundLook}[sound]" : null,
        }.OfType<string>())]);
        if (look is not null) arguments.AddRange(["-map", "[picture]"]);
        if (sound) arguments.AddRange(["-map", "[sound]"]);
        return arguments;
    }

    /// <summary>Has <paramref name="make"/> write to a hidden folder beside the output, and moves the result into place once it is whole.</summary>
    private static async Task IntoAsync(string output, Func<string, Task> make)
    {
        output = Path.GetFullPath(output);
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
            var partial = Path.Combine(work, "out" + Path.GetExtension(output));
            await make(partial);
            File.Move(partial, output);
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // a virus scanner may still hold a file
        }
    }

    /// <summary>Whether whole pictures (keyframes) come at least every ten seconds, so looking only at those is enough.</summary>
    internal async Task<bool> HasFrequentKeyframesAsync(string source, VideoInfo info, CancellationToken cancel)
    {
        using var process = Start(ffprobe, ["-v", "quiet", "-select_streams", $"{info.Index}", "-read_intervals", "%+60", "-show_entries", "packet=flags", "-of", "csv=p=0", source], null);
        using var stop = cancel.Register(() => Kill(process));
        var keys = 0;
        while (await process.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line) if (line.StartsWith('K')) keys++;
        cancel.ThrowIfCancellationRequested();
        return keys >= Math.Min(info.Duration ?? 60, 60) / 10;
    }

    /// <summary>Starts ffmpeg writing raw pictures or sound to its output, for playing in the editor.</summary>
    public Process StartReading(IEnumerable<string> arguments) => Start(ffmpeg, ["-nostdin", "-loglevel", "quiet", .. arguments, "pipe:1"], null);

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

    private static string Filter(VideoInfo info, Options options, CropBox? crop, int? maxHeight)
    {
        // ffmpeg has already turned phone videos upright here, so iw and ih are as seen.
        // Never enlarges, and keeps both sides even, as the encoders require.
        var limit = maxHeight ?? 100000;
        var scale = (crop is null ? "" : Say($"crop=w='max(2,trunc(iw*{crop.Width:0.#####}/2)*2)':h='max(2,trunc(ih*{crop.Height:0.#####}/2)*2)':x='iw*{crop.X:0.#####}':y='ih*{crop.Y:0.#####}',"))
            + $"scale=w='if(gte(iw,ih),-2,trunc(min(iw,{limit})/2)*2)':h='if(gte(iw,ih),trunc(min(ih,{limit})/2)*2,-2)'";
        if (info.HdrTransfer is null) return scale + ",format=yuv420p";
        if (options.Codec == Codec.H265) return scale + ",format=yuv420p10le"; // H.265 keeps the HDR
        // H.264 can't carry HDR well: bring its brightness and colours down to an ordinary screen's.
        return scale + $",zscale=tin={info.HdrTransfer}:pin=bt2020:min=bt2020nc:rin=tv:t=linear:npl=203,format=gbrpf32le,"
            + "zscale=p=bt709,tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p";
    }

    internal async Task RunAsync(IEnumerable<string> arguments, string folder, double? duration, double from, double share, IProgress<double>? progress, CancellationToken cancel)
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
                : $"Leve couldn't get through this video ({(problem.Length > 0 ? problem : $"ffmpeg code {process.ExitCode}")}).");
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

    public static void Kill(Process process)
    {
        try { process.Kill(true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } // already over
    }

    private static string Say(FormattableString text) => FormattableString.Invariant(text);
}
