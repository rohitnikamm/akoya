// GPU spike: times sherpa-onnx Parakeet on a given provider.
// Usage: SherpaBench <modelDir> <provider: cpu|cuda|directml> [threads] [nativeDir]
// nativeDir (optional) holds an alternative sherpa-onnx-c-api.dll + onnxruntime*.dll (+ CUDA DLLs).
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using SherpaOnnx;

var modelDir = args[0];
var provider = args.Length > 1 ? args[1] : "cpu";
var threads = args.Length > 2 ? int.Parse(args[2]) : Math.Max(1, Environment.ProcessorCount / 2);
var nativeDir = args.Length > 3 ? args[3] : null;

if (nativeDir != null)
{
    Environment.SetEnvironmentVariable("PATH", nativeDir + ";" + Environment.GetEnvironmentVariable("PATH"));
    NativeLibrary.SetDllImportResolver(typeof(OfflineRecognizer).Assembly, (name, _, _) =>
        name.Contains("sherpa-onnx-c-api") ? NativeLibrary.Load(Path.Combine(nativeDir, "sherpa-onnx-c-api.dll")) : IntPtr.Zero);
}

Console.WriteLine($"provider={provider} threads={threads} native={nativeDir ?? "(NuGet win-x64)"} cores={Environment.ProcessorCount}");
var gpuBefore = GpuMemUsedMiB();

var sw = Stopwatch.StartNew();
var config = new OfflineRecognizerConfig();
config.ModelConfig.Transducer.Encoder = Find(modelDir, "encoder");
config.ModelConfig.Transducer.Decoder = Find(modelDir, "decoder");
config.ModelConfig.Transducer.Joiner = Find(modelDir, "joiner");
Console.WriteLine($"encoder={Path.GetFileName(config.ModelConfig.Transducer.Encoder)}");
config.ModelConfig.Tokens = Path.Combine(modelDir, "tokens.txt");
config.ModelConfig.ModelType = "nemo_transducer";
config.ModelConfig.Provider = provider;
config.ModelConfig.NumThreads = threads;
using var recognizer = new OfflineRecognizer(config);
Report("load", sw.Elapsed);

var wav = ReadWav16kMono(Path.Combine(modelDir, "test_wavs", "0.wav"));
var longClip = Repeat(wav, double.Parse(Environment.GetEnvironmentVariable("SPIKE_LONG_SECONDS") ?? "120"));

Time("warm-up 0.5 s silence", new float[8000]);
Time($"0.wav ({wav.Length / 16000.0:F1} s)", wav);
Time($"0.wav again", wav);
Time($"repeated clip ({longClip.Length / 16000.0:F1} s)", longClip);
Time($"repeated clip again", longClip);
var gpuAfter = GpuMemUsedMiB();
Console.WriteLine($"peak working set: {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MiB; GPU memory used (whole GPU) before/after: {gpuBefore}/{gpuAfter} MiB");

void Time(string label, float[] samples)
{
    var t = Stopwatch.StartNew();
    using var stream = recognizer.CreateStream();
    stream.AcceptWaveform(16000, samples);
    recognizer.Decode(stream);
    var text = stream.Result.Text.Trim();
    Report(label, t.Elapsed, text.Length > 80 ? text[..80] + "..." : text);
}

static void Report(string label, TimeSpan t, string? text = null) =>
    Console.WriteLine($"{label,-32} {t.TotalMilliseconds,8:F0} ms  {text}");

static float[] Repeat(float[] s, double seconds)
{
    var n = (int)(seconds * 16000);
    var gap = 8000; // 0.5 s silence between copies
    var o = new float[n];
    for (int i = 0; i < n; i += s.Length + gap) Array.Copy(s, 0, o, i, Math.Min(s.Length, n - i));
    return o;
}

static float[] ReadWav16kMono(string path)
{
    var b = File.ReadAllBytes(path);
    int pos = 12;
    while (pos + 8 <= b.Length)
    {
        var id = System.Text.Encoding.ASCII.GetString(b, pos, 4);
        var size = BitConverter.ToInt32(b, pos + 4);
        if (id == "data")
        {
            var o = new float[size / 2];
            for (int i = 0; i < o.Length; i++) o[i] = BitConverter.ToInt16(b, pos + 8 + i * 2) / 32768f;
            return o;
        }
        pos += 8 + size;
    }
    throw new InvalidDataException("no data chunk");
}

static string Find(string dir, string prefix) =>
    Directory.GetFiles(dir, prefix + "*.onnx").OrderBy(f => f.Length).First();

static string GpuMemUsedMiB()
{
    try
    {
        var p = Process.Start(new ProcessStartInfo("nvidia-smi", "--query-gpu=memory.used --format=csv,noheader,nounits") { RedirectStandardOutput = true })!;
        var s = p.StandardOutput.ReadToEnd().Trim(); p.WaitForExit(); return s;
    }
    catch { return "?"; }
}
