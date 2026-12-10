using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace MyUserApp.Fod.Tests
{
    public class TimingTests
    {
        [Fact]
        public void StepsAddUpInFirstRunOrder()
        {
            var t = new FodTiming();
            t.Add("b", 1); t.Add("a", 2); t.Add("b", 3);
            Assert.Equal(new[] { ("b", 4.0), ("a", 2.0) }, t.Steps);
            Assert.Equal(0, t["missing"]);
            long start = FodTiming.Now;
            Thread.Sleep(20);
            t.Since("sleep", start);
            Assert.InRange(t["sleep"], 15, 2000);
        }
    }

    public class GpuPickTests
    {
        static readonly List<FodGpuAdapter> Adapters = new()
        {
            new(0, "Intel(R) UHD Graphics 770", 128L << 20, false, 0x8086),
            new(1, "NVIDIA RTX A5000", 24L << 30, false, 0x10DE),
            new(2, "Microsoft Basic Render Driver", 0, true, 0x1414),
        };

        [Theory]
        [InlineData("", 1)]
        [InlineData("auto", 1)]
        [InlineData("0", 0)]
        [InlineData("1", 1)]
        [InlineData("a5000", 1)]
        [InlineData("Intel", 0)]
        public void PicksAsConfigured(string setting, int expected)
        {
            Assert.Equal(expected, FodGpu.Pick(Adapters, setting, out var note).Index);
            Assert.Null(note);
        }

        [Theory]
        [InlineData("2")]          // the software adapter is never used
        [InlineData("7")]
        [InlineData("Radeon")]
        public void UnknownSettingFallsBackToTheBiggestGpuWithANote(string setting)
        {
            Assert.Equal(1, FodGpu.Pick(Adapters, setting, out var note).Index);
            Assert.NotNull(note);
        }

        [Fact]
        public void NoHardwareAdapterThrows() =>
            Assert.Throws<InvalidOperationException>(() => FodGpu.Pick(new[] { Adapters[2] }, "", out _));

        [Fact]
        public void ListsThisMachinesAdapters()
        {
            var list = FodGpu.ListAdapters();          // never throws on Windows; empty elsewhere
            if (OperatingSystem.IsWindows()) Assert.NotEmpty(list);
            Assert.Equal(list.Select(a => a.Index), Enumerable.Range(0, list.Count));
        }

        [Fact]
        public void SettingsReadTheNewKeys()
        {
            var s = JsonSerializer.Deserialize<FodSettings>("{\"models\":[\"a.onnx\"],\"gpu_adapter\":\"A5000\",\"tta_batched\":false}")!;
            Assert.Equal("A5000", s.GpuAdapter);
            Assert.False(s.TtaBatched);
            var d = JsonSerializer.Deserialize<FodSettings>("{\"models\":[\"a.onnx\"]}")!;
            Assert.Equal("", d.GpuAdapter);
            Assert.True(d.TtaBatched);
        }
    }

    public class LogTests
    {
        private readonly ITestOutputHelper _out;
        public LogTests(ITestOutputHelper output) => _out = output;

        [Fact]
        public void OneJsonLinePerDetection()
        {
            var timing = new FodTiming();
            timing.Add("read_decode", 12.345); timing.Add("total", 99.99);
            var r = new FodResult
            {
                File = @"C:\x\L7.dcm", Width = 3520, Height = 4318, Part = "7L", Threshold = 0.175,
                Detections = new[] { new FodDetection(1, 2, 20, 0.9), new FodDetection(3, 4, 20, 0.5) },
                Warnings = new[] { "w1" }, Timing = timing, Provider = "DirectML", Adapter = "NVIDIA RTX A5000",
                TtaFlips = 3, BitsStored = 16
            };
            string dir = TestData.TempDir();
            string? file = FodLog.Append(FodLog.DetectionRecord(r), dir);
            FodLog.Append(FodLog.DetectionRecord(r), dir);
            Assert.NotNull(file);
            Assert.StartsWith(dir, file);
            var lines = File.ReadAllLines(file!);
            Assert.Equal(2, lines.Length);
            _out.WriteLine(lines[0]);
            using var j = JsonDocument.Parse(lines[0]);
            var root = j.RootElement;
            Assert.Equal("detect", root.GetProperty("event").GetString());
            Assert.Equal("L7.dcm", root.GetProperty("file").GetString());
            Assert.Equal("DirectML", root.GetProperty("provider").GetString());
            Assert.Equal("NVIDIA RTX A5000", root.GetProperty("adapter").GetString());
            Assert.Equal(2, root.GetProperty("detections").GetInt32());
            Assert.Equal(0.9, root.GetProperty("top_score").GetDouble());
            Assert.Equal(12.3, root.GetProperty("ms").GetProperty("read_decode").GetDouble());
            Assert.Equal(new[] { "read_decode", "total" }, root.GetProperty("ms").EnumerateObject().Select(p => p.Name));
        }

        [Fact]
        public void DefaultFolderIsUnderLocalAppData() =>
            Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), FodLog.DefaultFolder);
    }
}
