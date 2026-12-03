using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace MyUserApp.Fod.Tests
{
    /// <summary>
    /// The C# detector against NDEX itself (tools/ndex_reference.py output) on the same DICOMs:
    /// same network input, same heat map, same alarms (peaks within 2 px, scores within 1e-3).
    /// Needs FOD_SAMPLES and FOD_REFERENCE.
    /// </summary>
    public class ParityTests
    {
        private readonly ITestOutputHelper _out;
        public ParityTests(ITestOutputHelper output) => _out = output;

        public const double PosTol = 2.0, ScoreTol = 1e-3;

        sealed record RefDet(double x, double y, double score, double r);
        sealed record RefFile(string file, double thr, double low_thr, int[] heat_shape, double seconds, string device,
                              RefDet[] detections, RefDet[] detections_low);

        public static IEnumerable<object[]> Cases()
        {
            var refDir = TestData.Reference;
            if (refDir == null) { yield return new object[] { "" }; yield break; }
            foreach (var j in Directory.GetFiles(refDir, "*.json").OrderBy(f => f))
                yield return new object[] { Path.GetFileNameWithoutExtension(j) };
        }

        [SkippableTheory]
        [MemberData(nameof(Cases))]
        public void SameAlarmsAsNdex(string name)
        {
            Skip.If(TestData.Samples == null || TestData.Reference == null || name == "",
                    "Set FOD_SAMPLES and FOD_REFERENCE to run the parity test.");
            string refJson = Path.Combine(TestData.Reference!, name + ".json");
            var rf = JsonSerializer.Deserialize<RefFile>(File.ReadAllText(refJson))!;
            string dcm = Path.Combine(TestData.Samples!, name + ".dcm");
            Skip.IfNot(File.Exists(dcm), $"{dcm} not found");

            var det = TestData.Detector;
            var pic = FodPicture.Read(dcm);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var img2 = FodPreprocessing.HalfSizeArea(pic.Pixels, pic.Width, pic.Height, out int w2, out int h2);
            var x = FodPreprocessing.Normalise(img2, w2, h2);
            double tPre = sw.Elapsed.TotalSeconds;
            var heat = det.Heatmap(x, w2, h2);
            double tAll = sw.Elapsed.TotalSeconds;
            Assert.Equal(rf.heat_shape[0], h2);
            Assert.Equal(rf.heat_shape[1], w2);

            // 1. network input (train_cnn.normalise)
            var refX = ReadFloats(Path.Combine(TestData.Reference!, name + ".input.bin"), 2 * w2 * h2);
            double dx = MaxAbs(x, refX, out double meanDx);
            // 2. averaged heat map
            var refHeat = ReadFloats(Path.Combine(TestData.Reference!, name + ".heat.bin"), w2 * h2);
            double dh = MaxAbs(heat, refHeat, out double meanDh);

            // 3. alarms at the deploy threshold and at the low threshold
            double merge = det.Settings.MergeMm / det.Settings.PixelMm;
            var got = FodPeaks.Detect(heat, w2, h2, rf.thr, merge);
            var gotLow = FodPeaks.Detect(heat, w2, h2, rf.low_thr, merge);
            var (m1, dPos1, dS1, dR1, un1) = Match(got, rf.detections);
            var (m2, dPos2, dS2, dR2, un2) = Match(gotLow, rf.detections_low);

            _out.WriteLine($"{name}: {pic.Width}x{pic.Height}; input max|d|={dx:E2} (mean {meanDx:E2}); heat max|d|={dh:E2} (mean {meanDh:E2})");
            _out.WriteLine($"  thr {rf.thr}: C# {got.Count} / NDEX {rf.detections.Length}, matched {m1}, max |dpos| {dPos1:F2} px, max |dscore| {dS1:E2}, max |dr| {dR1:F2}, unmatched {un1}");
            _out.WriteLine($"  thr {rf.low_thr}: C# {gotLow.Count} / NDEX {rf.detections_low.Length}, matched {m2}, max |dpos| {dPos2:F2} px, max |dscore| {dS2:E2}, max |dr| {dR2:F2}, unmatched {un2}");
            _out.WriteLine($"  CPU time: preprocessing {tPre:F1} s, total {tAll:F1} s (NDEX on {rf.device}: {rf.seconds} s)");

            Assert.True(dx < 1e-3, $"network input differs by {dx}");
            Assert.True(dh < 1e-3, $"heat map differs by {dh}");
            Assert.Equal(rf.detections.Length, got.Count);
            Assert.Equal(0, un1);
            Assert.True(dPos1 <= PosTol && dS1 <= ScoreTol + 1e-9, $"position {dPos1} px, score {dS1}");
            // at the low threshold, peaks within 1e-3 of it or of a merge decision may flip; allow 1 %
            Assert.True(un2 <= Math.Max(2, rf.detections_low.Length / 100), $"{un2} low-threshold alarms unmatched");
            Assert.True(dPos2 <= PosTol && dS2 <= ScoreTol + 1e-9, $"position {dPos2} px, score {dS2}");
        }

        /// <summary>Greedy one-to-one match within PosTol; returns matched count, worst differences, unmatched (both sides).</summary>
        static (int, double, double, double, int) Match(List<FodDetection> got, RefDet[] want)
        {
            var used = new bool[got.Count];
            int matched = 0; double dPos = 0, dS = 0, dR = 0;
            foreach (var w in want)
            {
                int best = -1; double bd = double.MaxValue;
                for (int i = 0; i < got.Count; i++)
                {
                    if (used[i]) continue;
                    double d = Math.Sqrt((got[i].X - w.x) * (got[i].X - w.x) + (got[i].Y - w.y) * (got[i].Y - w.y));
                    if (d <= PosTol && d < bd) { bd = d; best = i; }
                }
                if (best < 0) continue;
                used[best] = true; matched++;
                dPos = Math.Max(dPos, bd);
                dS = Math.Max(dS, Math.Abs(got[best].Score - w.score));
                dR = Math.Max(dR, Math.Abs(got[best].R - w.r));
            }
            return (matched, dPos, dS, dR, (want.Length - matched) + (got.Count - matched));
        }

        static float[] ReadFloats(string path, int n)
        {
            var b = File.ReadAllBytes(path);
            Assert.Equal(4 * n, b.Length);
            var f = new float[n];
            Buffer.BlockCopy(b, 0, f, 0, b.Length);
            return f;
        }

        static double MaxAbs(float[] a, float[] b, out double mean)
        {
            double m = 0, s = 0;
            for (int i = 0; i < a.Length; i++) { double d = Math.Abs(a[i] - b[i]); s += d; if (d > m) m = d; }
            mean = s / a.Length;
            return m;
        }
    }
}
