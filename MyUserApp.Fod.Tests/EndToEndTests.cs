using FellowOakDicom;
using MyUserApp.DicomAnnotations;
using Xunit;
using Xunit.Abstractions;

namespace MyUserApp.Fod.Tests
{
    /// <summary>
    /// The app's whole path on a real FOD DICOM with inspector circles: detect -> relative circles (what the editor
    /// draws) -> save .dcm -> read back: the AI circles sit on the detections, the inspector circles are kept, and the
    /// top alarms fall inside the inspector circles. Needs FOD_SAMPLES with 7L_test.dcm (or any file with circles).
    /// Runs on the GPU when DirectML is available (FOD_PROVIDER overrides).
    /// </summary>
    [Collection(DetectorCollection.Name)]     // share FodDetector and FodLog.FolderOverride: never in parallel
    public class EndToEndTests
    {
        private readonly ITestOutputHelper _out;
        public EndToEndTests(ITestOutputHelper output) => _out = output;

        static readonly Lazy<FodEngine> AutoDetector = new(() =>
            new FodEngine(FodSettings.Load(Path.Combine(AppContext.BaseDirectory, "Models", "Fod", "fod_deploy.json")),
                Environment.GetEnvironmentVariable("FOD_PROVIDER") is { Length: > 0 } p ? p : "auto"));

        [SkippableFact]
        public void DetectSaveReadBack()
        {
            Skip.If(TestData.Samples == null, "Set FOD_SAMPLES to run the end-to-end test.");
            string? src = Directory.GetFiles(TestData.Samples!, "*.dcm").OrderBy(f => f)
                .FirstOrDefault(f => DicomAnnotationLayer.ReadEllipses(DicomFile.Open(f).Dataset).Count > 0);
            Skip.If(src == null, "No sample with inspector circles.");

            var det = AutoDetector.Value;
            var r = det.DetectFile(src!);
            _out.WriteLine($"{Path.GetFileName(src)}: {r.Detections.Count} alarms in {r.Elapsed.TotalSeconds:F1} s on {det.ProviderDescription}, part {r.Part}; {string.Join("; ", r.Warnings)}");
            if (det.ProviderNote != null) _out.WriteLine(det.ProviderNote);
            Assert.NotEmpty(r.Detections);
            Assert.Equal(det.Provider, r.Provider);

            // every step timed, and the log line written
            Assert.NotNull(r.Timing);
            _out.WriteLine(string.Join("  ", r.Timing!.Steps.Select(s => $"{s.Step} {s.Ms:F0}")));
            foreach (var step in new[] { "read_decode", "half_size", "log1p", "blur_sigma60", "blur_sigma12", "channels_clip",
                                         "tensor_copy", "flip_back_accumulate", "average_models", "peaks_nms", "merge" })
                Assert.True(r.Timing.Contains(step), $"step {step} not timed");
            foreach (var m in det.Settings.Models)
                Assert.Contains(r.Timing.Steps, s => s.Step.StartsWith("infer:" + Path.GetFileNameWithoutExtension(m)));
            string? log = FodLog.Append(FodLog.DetectionRecord(r), TestData.TempDir());
            Assert.NotNull(log);
            _out.WriteLine(File.ReadAllText(log!).Trim());

            var inspector = DicomAnnotationLayer.ReadEllipses(DicomFile.Open(src!).Dataset);
            // the inspector's FOD are among the alarms (the reason the detector exists)
            foreach (var e in inspector)
            {
                var hit = r.Detections.FirstOrDefault(d => Math.Pow((d.X - e.Cx) / e.Rx, 2) + Math.Pow((d.Y - e.Cy) / e.Ry, 2) <= 1);
                Assert.True(hit != null, $"no alarm inside the inspector circle at ({e.Cx:F0}, {e.Cy:F0})");
                _out.WriteLine($"  inspector circle ({e.Cx:F0}, {e.Cy:F0}) <- alarm ({hit!.X}, {hit.Y}) score {hit.Score}");
            }

            // the public call, as the app makes it: the DICOM the editor has open (and the path overload)
            string logDir = TestData.TempDir();
            FodLog.FolderOverride = logDir;
            IReadOnlyList<FodCircle> circles;
            try
            {
                circles = FodDetector.Detect(DicomFile.Open(src!));
                Assert.Equal(circles, FodDetector.Detect(src!));
            }
            finally { FodLog.FolderOverride = null; }
            Assert.Contains(FodDetector.Device, new[] { "GPU", "CPU" });
            double f = det.Settings.DisplayRadiusFactor;
            Assert.Equal(r.Detections.Count, circles.Count);
            for (int i = 0; i < circles.Count; i++)
            {
                Assert.Equal(r.Detections[i].X, circles[i].X);
                Assert.Equal(r.Detections[i].Y, circles[i].Y);
                Assert.Equal(f * r.Detections[i].R, circles[i].R, 9);
            }
            // the call logged its detection with every step, the returned circles and the total included
            var logLines = File.ReadAllLines(Directory.GetFiles(logDir, "*.jsonl").Single())
                .Where(l => l.Contains("\"event\":\"detect\"")).ToList();
            Assert.Equal(2, logLines.Count);
            Assert.Contains("\"annotations\":", logLines[0]);
            Assert.Contains("\"total\":", logLines[0]);
            _out.WriteLine($"public API: {circles.Count} circles on the {FodDetector.Device}; log: {logLines[0]}");

            // what the editor holds (relative circles), then what the save writes
            var rel = circles.Select(c => CircleGeometry.ToRelative(c.X, c.Y, c.R, r.Width, r.Height)).ToList();
            var ellipses = rel.Select(c => CircleGeometry.ToImageEllipse(c.CenterX, c.CenterY, c.Radius, r.Width, r.Height, "255 0 0")).ToList();
            string dst = Path.Combine(TestData.TempDir(), Path.GetFileName(src!));
            DicomAnnotationLayer.WriteAnnotatedCopy(src!, dst, ellipses);

            var back = DicomAnnotationLayer.ReadEllipses(DicomFile.Open(dst).Dataset);
            Assert.Equal(inspector.Count + r.Detections.Count, back.Count);
            for (int i = 0; i < inspector.Count; i++) Assert.Equal(inspector[i], back[i]);
            for (int i = 0; i < r.Detections.Count; i++)
            {
                var d = r.Detections[i]; var e = back[inspector.Count + i];
                Assert.True(Math.Abs(e.Cx - d.X) <= 0.006 && Math.Abs(e.Cy - d.Y) <= 0.006, $"centre ({e.Cx}, {e.Cy}) for alarm ({d.X}, {d.Y})");
                Assert.True(Math.Abs(e.Rx - f * d.R) <= 0.006, $"radius {e.Rx} for {f} x {d.R}");
                Assert.Equal("255 0 0", e.Color);
            }
        }
    }
}
