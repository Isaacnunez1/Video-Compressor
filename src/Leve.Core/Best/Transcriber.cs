using SherpaOnnx;

namespace Leve.Core.Best;

/// <summary>One loaded speech engine. Loading takes a few seconds, so one is used for a whole video.</summary>
public sealed class Transcriber : IDisposable
{
    public const int SampleRate = 16000;

    private readonly OfflineRecognizer _recognizer;
    private readonly object _gate = new();
    private bool _disposed;

    public EngineInfo Engine { get; }

    private Transcriber(EngineInfo engine, OfflineRecognizer recognizer)
    {
        Engine = engine;
        _recognizer = recognizer;
    }

    /// <summary>Loads <paramref name="engine"/> from <paramref name="folder"/>, where its files were unpacked.</summary>
    public static Transcriber Load(EngineInfo engine, string folder, int? threads = null)
    {
        foreach (var f in engine.Files)
            if (!File.Exists(Path.Combine(folder, f)))
                throw new FileNotFoundException($"{engine.Name} is missing {f}.", Path.Combine(folder, f));

        string P(string name) => Path.Combine(folder, name);
        var config = new OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = SampleRate;
        config.FeatConfig.FeatureDim = engine.Kind == EngineKind.NemoTransducer ? 128 : 80;
        config.ModelConfig.NumThreads = threads ?? DefaultThreads();
        config.ModelConfig.Provider = "cpu";
        config.ModelConfig.Debug = 0;
        config.DecodingMethod = "greedy_search";

        switch (engine.Kind)
        {
            case EngineKind.NemoTransducer:
                config.ModelConfig.Transducer.Encoder = P(engine.Files[0]);
                config.ModelConfig.Transducer.Decoder = P(engine.Files[1]);
                config.ModelConfig.Transducer.Joiner = P(engine.Files[2]);
                config.ModelConfig.Tokens = P(engine.Files[3]);
                config.ModelConfig.ModelType = "nemo_transducer";
                break;
            case EngineKind.Whisper:
                config.ModelConfig.Whisper.Encoder = P(engine.Files[0]);
                config.ModelConfig.Whisper.Decoder = P(engine.Files[1]);
                config.ModelConfig.Whisper.Language = "en";
                config.ModelConfig.Whisper.Task = "transcribe";
                config.ModelConfig.Whisper.TailPaddings = -1;
                config.ModelConfig.Tokens = P(engine.Files[2]);
                break;
        }
        return new Transcriber(engine, new OfflineRecognizer(config));
    }

    /// <summary>Half the cores, between 2 and 8: fast, without freezing whatever the person is doing.</summary>
    public static int DefaultThreads() => Math.Clamp(Environment.ProcessorCount / 2, 2, 8);

    /// <summary>Turns a piece of speech (16 kHz mono) into text; empty when there were no words in it.</summary>
    public string Transcribe(float[] piece)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var stream = _recognizer.CreateStream();
            stream.AcceptWaveform(SampleRate, piece);
            _recognizer.Decode(stream);
            return stream.Result.Text?.Trim() ?? "";
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _recognizer.Dispose();
        }
    }
}
