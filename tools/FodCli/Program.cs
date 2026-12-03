// FodCli: run the in-app FOD detector on DICOM files and print predict_fod.py-style JSON plus timing.
//   dotnet run --project tools/FodCli -c Release -- [--provider auto|cpu|directml] [--thr 0.175] [--no-tta] [--threads N]
//                                                  [--out DIR] file.dcm|folder ...
using System.Diagnostics;
using System.Text.Json;
using MyUserApp.Fod;

string? provider = null, outDir = null; double? thr = null; bool noTta = false; int threads = 0;
var inputs = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--provider": provider = args[++i]; break;
        case "--thr": thr = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--no-tta": noTta = true; break;
        case "--threads": threads = int.Parse(args[++i]); break;
        case "--out": outDir = args[++i]; break;
        default: inputs.Add(args[i]); break;
    }
}
if (inputs.Count == 0) { Console.Error.WriteLine("usage: FodCli [--provider auto|cpu|directml] [--thr t] [--no-tta] [--threads n] [--out dir] file.dcm|folder ..."); return 2; }

var settings = FodSettings.Load(FodSettings.DefaultPath);
if (noTta) settings.Tta = false;
if (threads > 0) settings.CpuThreads = threads;
var load = Stopwatch.StartNew();
using var det = new FodDetector(settings, provider);
Console.WriteLine($"models: {string.Join(", ", settings.Models)} | provider {det.Provider} | threshold {thr ?? settings.Threshold} | merge {settings.MergeMm} mm | TTA {settings.Tta} | loaded in {load.Elapsed.TotalSeconds:F1} s");
if (det.ProviderNote != null) Console.WriteLine(det.ProviderNote);

var files = inputs.SelectMany<string, string>(p => Directory.Exists(p)
    ? Directory.GetFiles(p).Where(f => FodPicture.IsDicomPath(f)).OrderBy(f => f)
    : new[] { p }).ToList();
var times = new List<double>();
foreach (var f in files)
{
    var r = det.DetectFile(f, thr);
    times.Add(r.Elapsed.TotalSeconds);
    Console.WriteLine($"{Path.GetFileName(f)}: {(r.Detections.Count > 0 ? "FOD" : "clean")}  n={r.Detections.Count}  top score {(r.Detections.Count > 0 ? r.Detections[0].Score : 0):F2}  part {r.Part ?? "?"}  {r.Elapsed.TotalSeconds:F1} s");
    foreach (var w in r.Warnings) Console.WriteLine("  warning: " + w);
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
if (times.Count > 1) Console.WriteLine($"{files.Count} files, mean {times.Average():F1} s per picture (first {times[0]:F1} s)");
return 0;
