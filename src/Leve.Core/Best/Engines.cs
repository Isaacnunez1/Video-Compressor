namespace Leve.Core.Best;

public enum EngineKind { NemoTransducer, Whisper }

/// <summary>A speech engine that is downloaded once and then runs on the PC. The same files, in the same layout, as Dilo's.</summary>
public sealed record EngineInfo(string Id, string Name, EngineKind Kind, string ArchiveUrl, long ArchiveBytes, string Sha256, IReadOnlyList<string> Files);

/// <summary>The engines Leve knows. English only for now.</summary>
public static class Engines
{
    private const string Release = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/";

    /// <summary>NVIDIA Parakeet TDT 0.6B v2 (CC-BY-4.0), 8-bit. Runs on any PC's processor.</summary>
    public static readonly EngineInfo Parakeet = new("parakeet", "Parakeet", EngineKind.NemoTransducer,
        Release + "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8.tar.bz2", 482_440_461,
        "6fc4426b54aa549a0019b8a75b8dea59164e71790a37ac56a045ad57f915f714",
        ["encoder.int8.onnx", "decoder.int8.onnx", "joiner.int8.onnx", "tokens.txt"]);

    /// <summary>OpenAI Whisper base.en (MIT), 8-bit. Only used when Dilo has it already.</summary>
    public static readonly EngineInfo WhisperBase = new("whisper-base", "Whisper", EngineKind.Whisper,
        Release + "sherpa-onnx-whisper-base.en.tar.bz2", 208_576_005,
        "475bc7052ce299c007f6d5d5407ba8601f819a2867f6eecee510ed17df581542",
        ["base.en-encoder.int8.onnx", "base.en-decoder.int8.onnx", "base.en-tokens.txt"]);

    /// <summary>Whisper tiny.en: small enough for the build's checks (LEVE_ENGINE=whisper-tiny).</summary>
    public static readonly EngineInfo WhisperTiny = new("whisper-tiny", "Whisper Tiny", EngineKind.Whisper,
        Release + "sherpa-onnx-whisper-tiny.en.tar.bz2", 118_071_777,
        "2bd6cf965c8bb3e068ef9fa2191387ee63a9dfa2a4e37582a8109641c20005dd",
        ["tiny.en-encoder.int8.onnx", "tiny.en-decoder.int8.onnx", "tiny.en-tokens.txt"]);

    /// <summary>The engine to use and where: one that Dilo or Leve downloaded before, or else the one to download.</summary>
    public static (EngineInfo Engine, EngineStore Store, bool Ready) Choose()
    {
        var own = new EngineStore(Path.Combine(LevePaths.Root, "engines"));
        if (Environment.GetEnvironmentVariable("LEVE_ENGINE") == WhisperTiny.Id) return (WhisperTiny, own, own.IsInstalled(WhisperTiny));
        var dilo = new EngineStore(Path.Combine(LevePaths.Dilo, "engines"));
        foreach (var engine in new[] { Parakeet, WhisperBase })
            foreach (var store in new[] { dilo, own })
                if (store.IsInstalled(engine)) return (engine, store, true);
        return (Parakeet, own, false);
    }
}

/// <summary>Where Leve keeps what it learned, on this PC only: %LOCALAPPDATA%\Noctera\Leve.</summary>
public static class LevePaths
{
    private static readonly string Noctera = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera");

    /// <summary>Tests and the build's checks point it elsewhere with LEVE_HOME.</summary>
    public static string Root => Environment.GetEnvironmentVariable("LEVE_HOME") is { Length: > 0 } home ? home : Path.Combine(Noctera, "Leve");

    /// <summary>Dilo's folder: its speech engine and its choice of Claude account are used too, never changed.</summary>
    public static string Dilo => Environment.GetEnvironmentVariable("LEVE_HOME") is { Length: > 0 } home ? Path.Combine(home, "no-dilo") : Path.Combine(Noctera, "Dilo");
}
