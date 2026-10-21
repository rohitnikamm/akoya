// GPU spike: times the Parakeet encoder (the bulk of the compute) on CPU vs DirectML with
// ONNX Runtime directly. Features are synthetic (values do not change the encoder's cost).
// Usage: OrtBench <encoder.onnx> <cpu|dml> [threads]
using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

var path = args[0];
var ep = args.Length > 1 ? args[1] : "cpu";
var threads = args.Length > 2 ? int.Parse(args[2]) : Math.Max(1, Environment.ProcessorCount / 2);

using var opts = new SessionOptions();
if (ep == "dml")
{
    opts.EnableMemoryPattern = false;
    opts.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
    opts.AppendExecutionProvider_DML(0);
}
else
{
    opts.IntraOpNumThreads = threads;
}

var sw = Stopwatch.StartNew();
using var session = new InferenceSession(path, opts);
Console.WriteLine($"ep={ep} threads={threads} load {sw.ElapsedMilliseconds} ms");
foreach (var (k, v) in session.InputMetadata) Console.WriteLine($"  in  {k} {v.ElementType.Name} [{string.Join(",", v.Dimensions)}]");
foreach (var (k, v) in session.OutputMetadata) Console.WriteLine($"  out {k} {v.ElementType.Name} [{string.Join(",", v.Dimensions)}]");

var names = session.InputMetadata.Keys.ToArray();
var featDim = session.InputMetadata[names[0]].Dimensions[1];
var rng = new Random(1);

void Run(string label, double seconds)
{
    int frames = (int)(seconds * 100); // 10 ms hop
    var feats = new DenseTensor<float>(new[] { 1, featDim, frames });
    for (int i = 0; i < feats.Length; i++) feats.Buffer.Span[i] = (float)(rng.NextDouble() * 2 - 1);
    var len = new DenseTensor<long>(new long[] { frames }, new[] { 1 });
    var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(names[0], feats), NamedOnnxValue.CreateFromTensor(names[1], len) };
    var t = Stopwatch.StartNew();
    using var r = session.Run(inputs);
    Console.WriteLine($"{label,-24} {t.ElapsedMilliseconds,7} ms");
}

Run("warm-up 0.5 s", 0.5);
Run("7.4 s", 7.4);
Run("7.4 s again", 7.4);
Run("10 s", 10);
Run("120 s", 120);
Run("120 s again", 120);
Console.WriteLine($"peak working set: {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MiB");
