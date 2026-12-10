using FellowOakDicom;
using Xunit;
using Xunit.Abstractions;

namespace MyUserApp.Fod.Tests
{
    /// <summary>QA round 4: R4-H2, R4-M7, R4-M9, R4-L1, R4-L5 (the detector side).</summary>
    [Collection(DetectorCollection.Name)]     // share FodDetector and FodLog.FolderOverride: never in parallel
    public class RobustnessTests
    {
        readonly ITestOutputHelper _out;
        public RobustnessTests(ITestOutputHelper o) { _out = o; }

        static string ShippedSettings => Path.Combine(AppContext.BaseDirectory, "Models", "Fod", "fod_deploy.json");

        /// <summary>A settings file in a temp folder: the shipped one with some values replaced.</summary>
        static string SettingsWith(Func<string, string> change, bool withModels = false)
        {
            string dir = TestData.TempDir();
            string json = change(File.ReadAllText(ShippedSettings));
            File.WriteAllText(Path.Combine(dir, "fod_deploy.json"), json);
            if (withModels)
                foreach (var m in new[] { "hp_all.onnx", "hps1_all.onnx" })
                    File.WriteAllBytes(Path.Combine(dir, m), new byte[] { 1, 2, 3 });     // not the validated models
            return Path.Combine(dir, "fod_deploy.json");
        }

        [Fact]
        public void R4M7_ShippedSettings_AreValid_AndTheModelsMatchTheirChecksums()
        {
            var s = FodSettings.Load(ShippedSettings);
            Assert.Empty(s.Problems());
            Assert.Equal(s.Models.Count, s.ModelSha256.Count);
            Assert.Empty(s.ModelsWithWrongChecksum());
        }

        [Theory]
        [InlineData("\"thr\": 0.175", "\"thr\": 0", "thr")]
        [InlineData("\"thr\": 0.175", "\"thr\": 1.5", "thr")]
        [InlineData("\"display_radius_factor\": 1.8", "\"display_radius_factor\": 0", "display_radius_factor")]
        [InlineData("\"merge_mm\": 6", "\"merge_mm\": -1", "merge_mm")]
        [InlineData("\"execution_provider\": \"auto\"", "\"execution_provider\": \"gpu\"", "execution_provider")]
        public void R4M7_SettingsOutOfRange_AreRefused(string from, string to, string named)
        {
            string path = SettingsWith(j => { Assert.Contains(from, j); return j.Replace(from, to); });
            var ex = Assert.Throws<InvalidDataException>(() => FodSettings.Load(path));
            _out.WriteLine(ex.Message);
            Assert.Contains(named, ex.Message);
            Assert.Contains("not validated with", FodDetector.Describe(ex));
        }

        [Theory]
        [InlineData("")]
        [InlineData("{\"models\": [\"hp_all.onnx\"], \"thr\": ")]
        public void R4L1_DamagedSettings_GiveOneSentence(string content)
        {
            string path = SettingsWith(_ => content);
            var ex = Assert.Throws<InvalidDataException>(() => FodSettings.Load(path));
            string msg = FodDetector.Describe(ex);
            _out.WriteLine(ex.Message + " -> " + msg);
            Assert.Contains("settings file is damaged", msg);
            Assert.Contains("Manual inspection is not affected", msg);
        }

        [Fact]
        public void R4M7_AnotherModelFile_IsRefusedByChecksum()
        {
            var s = FodSettings.Load(SettingsWith(j => j, withModels: true));
            var ex = Assert.Throws<InvalidDataException>(() => new FodEngine(s, "cpu"));
            _out.WriteLine(ex.Message);
            Assert.Contains("checksum", ex.Message);
            Assert.Contains("not the validated one", FodDetector.Describe(ex));
        }

        [Fact]
        public void R4L1_MissingModel_GivesOneSentence()
        {
            var s = FodSettings.Load(SettingsWith(j => j));      // no model files next to it
            var ex = Assert.Throws<FileNotFoundException>(() => new FodEngine(s, "cpu"));
            Assert.Contains("a model file is missing", FodDetector.Describe(ex));
        }

        [Fact]
        public void R4M9_TinyPicture_IsRefusedPlainly_AndTheEngineKeepsItsDevice()
        {
            using var engine = new FodEngine(FodSettings.Load(ShippedSettings),
                Environment.GetEnvironmentVariable("FOD_PROVIDER") is { Length: > 0 } p ? p : "auto");
            string before = engine.Provider;
            var ex = Assert.Throws<FodInputException>(() => engine.Detect(new float[100 * 120], 100, 120));
            _out.WriteLine($"{before}: {ex.Message}");
            Assert.Contains("too small", ex.Message);
            Assert.Equal(before, engine.Provider);
            Assert.Equal(0, engine.SwitchCount);
            Assert.Null(engine.ProviderNote is { } n && n.Contains("failed") ? n : null);
            // a picture just at the minimum still runs
            var ok = engine.Detect(new float[FodEngine.MinSide * FodEngine.MinSide], FodEngine.MinSide, FodEngine.MinSide);
            Assert.Equal(before, ok.Provider);
        }

        [SkippableFact]
        public void R4H2_PublicResult_CarriesWarningsDeviceAndScores()
        {
            Skip.If(TestData.Samples == null, "FOD_SAMPLES not set");
            string src = Directory.GetFiles(TestData.Samples!, "*.dcm").OrderBy(f => f).First();
            // a name the part can't be read from: the result must say so
            string copy = Path.Combine(TestData.TempDir(), "unknown_part.dcm");
            File.Copy(src, copy);
            FodLog.FolderOverride = TestData.TempDir();
            try
            {
                var d = FodDetector.Detect(DicomFile.Open(copy));
                _out.WriteLine($"{d.Count} circles on the {d.Device} in {d.Seconds:0.0} s; warnings: {string.Join(" | ", d.Warnings)}; note: {d.ProviderNote}");
                Assert.Contains(d.Device, new[] { "GPU", "CPU" });
                Assert.Contains(d.Warnings, w => w.Contains("Part not recognised"));
                Assert.True(d.Seconds > 0);
                Assert.All(d, c => Assert.InRange(c.Score, 0.0001, 1.0));
                Assert.Equal(d.Select(c => c.Score).OrderByDescending(x => x), d.Select(c => c.Score));
                IReadOnlyList<FodCircle> asList = d;                 // still usable as the plain list it was
                Assert.Equal(d.Count, asList.Count);
            }
            finally { FodLog.FolderOverride = null; }
        }

        [SkippableFact]
        public void R4M4_Cancel_StopsADetection_AndTheNextOneWorks()
        {
            Skip.If(TestData.Samples == null, "FOD_SAMPLES not set");
            string src = Directory.GetFiles(TestData.Samples!, "*.dcm").OrderBy(f => f).First();
            FodLog.FolderOverride = TestData.TempDir();
            try
            {
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                Assert.ThrowsAny<OperationCanceledException>(() => FodDetector.Detect(src, cts.Token));
                using var later = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
                Assert.ThrowsAny<OperationCanceledException>(() => FodDetector.Detect(src, later.Token));
                Assert.NotEmpty(FodDetector.Detect(src));
            }
            finally { FodLog.FolderOverride = null; }
        }
    }

    /// <summary>Test classes that use the static FodDetector or FodLog.FolderOverride run one after another.</summary>
    [CollectionDefinition(Name)]
    public class DetectorCollection { public const string Name = "FodDetector statics"; }
}
