// FodCli: run the in-app FOD detector on DICOM files and print predict_fod.py-style results plus timing.
//   dotnet run --project tools/FodCli -c Release -- [--provider auto|cpu|directml] [--gpu-adapter A5000|0]
//        [--thr 0.175] [--no-tta] [--split-flips] [--threads N] [--warmup] [--repeat N] [--steps] [--log [DIR]]
//        [--steps-csv FILE] [--out DIR] file.dcm|folder ...
//   --warmup      run the GPU once before the first picture (as the app does at start-up); without it the first
//                 picture is a cold run (shader compilation included)
//   --steps       print the time of every step of every picture
//   --steps-csv   append one row per picture and step (run, file, provider, cold, step, ms) to FILE
//   --log [DIR]   write the app's JSON-lines log (default %LOCALAPPDATA%\MyUserApp\logs)
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MyUserApp.Fod;

string? provider = null, outDir = null, gpu = null, logDir = null, csv = null; double? thr = null;
bool noTta = false, splitFlips = false, warmup = false, steps = false, log = false; int threads = 0, repeat = 1;
var inputs = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--provider": provider = args[++i]; break;
        case "--gpu-adapter": gpu = args[++i]; break;
        case "--thr": thr = double.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--no-tta": noTta = true; break;
        case "--split-flips": splitFlips = true; break;
        case "--threads": threads = int.Parse(args[++i]); break;
        case "--warmup": warmup = true; break;
        case "--repeat": repeat = int.Parse(args[++i]); break;
        case "--steps": steps = true; break;
        case "--steps-csv": csv = args[++i]; break;
        case "--log": log = true; if (i + 1 < args.Length && !args[i + 1].StartsWith("--") && Directory.Exists(args[i + 1])) logDir = args[++i]; break;
        case "--out": outDir = args[++i]; break;
        default: inputs.Add(args[i]); break;
    }
}
if (inputs.Count == 0)
{
    Console.Error.WriteLine("usage: FodCli [--provider auto|cpu|directml] [--gpu-adapter name|index] [--thr t] [--no-tta] [--split-flips] [--threads n] [--warmup] [--repeat n] [--steps] [--steps-csv file] [--log [dir]] [--out dir] file.dcm|folder ...");
    return 2;
}

foreach (var a in FodGpu.ListAdapters()) Console.WriteLine($"adapter {a.Index}: {a.Name}, {a.DedicatedVideoMemory / (1024 * 1024)} MB{(a.IsSoftware ? " (software)" : "")}");
var settings = FodSettings.Load(FodSettings.DefaultPath);
if (noTta) settings.Tta = false;
if (splitFlips) settings.TtaBatched = false;
if (threads > 0) settings.CpuThreads = threads;
if (gpu != null) settings.GpuAdapter = gpu;
using var det = new FodDetector(settings, provider);
Console.WriteLine($"models: {string.Join(", ", settings.Models)} | {det.ProviderDescription} | threshold {thr ?? settings.Threshold} | merge {settings.MergeMm} mm | TTA {settings.Tta}{(settings.Tta ? (settings.TtaBatched ? " (batched)" : " (one call per flip)") : "")} | loaded in {det.LoadTime.TotalSeconds:F2} s");
if (det.ProviderNote != null) Console.WriteLine(det.ProviderNote);
if (warmup) Console.WriteLine($"warm-up: {det.WarmUp().TotalSeconds:F2} s on {det.Provider}");
if (log) FodLog.Append(FodLog.StartRecord(det), logDir);

var files = inputs.SelectMany<string, string>(p => Directory.Exists(p)
    ? Directory.GetFiles(p).Where(f => FodPicture.IsDicomPath(f)).OrderBy(f => f)
    : new[] { p }).ToList();
var times = new List<double>();
for (int run = 1; run <= repeat; run++)
foreach (var f in files)
{
    var r = det.DetectFile(f, thr);
    times.Add(r.Elapsed.TotalSeconds);
    Console.WriteLine($"{Path.GetFileName(f)}: {(r.Detections.Count > 0 ? "FOD" : "clean")}  n={r.Detections.Count}  top score {(r.Detections.Count > 0 ? r.Detections[0].Score : 0):F2}  part {r.Part ?? "?"}  {r.Elapsed.TotalSeconds:F2} s on {r.Provider}{(r.Cold ? " (cold)" : "")}");
    foreach (var w in r.Warnings) Console.WriteLine("  warning: " + w);
    if (steps && r.Timing != null)
        Console.WriteLine("  " + string.Join("  ", r.Timing.Steps.Select(s => $"{s.Step} {s.Ms:F0}")));
    if (csv != null && r.Timing != null)
    {
        bool head = !File.Exists(csv);
        using var w = new StreamWriter(csv, append: true);
        if (head) w.WriteLine("run,file,provider,adapter,cold,tta_batched,step,ms");
        foreach (var (s, ms) in r.Timing.Steps.Append(("total", r.Elapsed.TotalMilliseconds)))
            w.WriteLine(string.Join(",", run, Path.GetFileName(f), r.Provider, "\"" + (r.Adapter ?? "") + "\"", r.Cold, r.TtaBatched, s,
                                    ms.ToString("F2", CultureInfo.InvariantCulture)));
    }
    if (log) FodLog.Append(FodLog.DetectionRecord(r), logDir);
    if (outDir != null)
    {
        Directory.CreateDirectory(outDir);
        var json = new
        {
            file = f, fod = r.Detections.Count > 0, n = r.Detections.Count,
            detections = r.Detections.Select(d => new { x = d.X, y = d.Y, score = d.Score, r = d.R })
        };
        File.WriteAllText(Path.Combine(outDir, Path.GetFileNameWithoutExtension(f) + "_fod.json"),
            JsonSerializer.Serialize(json, new JsonSerializerOptions { WriteIndented = true }));
    }
}
if (times.Count > 1) Console.WriteLine($"{times.Count} runs, mean {times.Average():F2} s per picture (first {times[0]:F2} s, mean without the first {times.Skip(1).Average():F2} s)");
return 0;
