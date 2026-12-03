namespace MyUserApp.Fod.Tests
{
    /// <summary>
    /// Where the optional real-data tests find their files. X-ray pictures are never committed; point these
    /// environment variables at local copies (see tools/README.md):
    ///   FOD_SAMPLES    folder with FOD DICOMs (copies, never the originals)
    ///   FOD_REFERENCE  output folder of tools/ndex_reference.py for those DICOMs
    ///   NDEX_ROOT      NDEX checkout (read-only), for reading files back with fod/annotations.py
    ///   FOD_PYTHON     Python with numpy (default: python)
    /// </summary>
    public static class TestData
    {
        public static string? Samples => Dir("FOD_SAMPLES");
        public static string? Reference => Dir("FOD_REFERENCE");
        public static string? Ndex => Dir("NDEX_ROOT");
        public static string Python => Environment.GetEnvironmentVariable("FOD_PYTHON") is { Length: > 0 } p ? p : "python";

        static string? Dir(string name)
        {
            var v = Environment.GetEnvironmentVariable(name);
            return !string.IsNullOrWhiteSpace(v) && Directory.Exists(v) ? v : null;
        }

        static readonly Lazy<FodDetector> _detector = new(() =>
            new FodDetector(FodSettings.Load(Path.Combine(AppContext.BaseDirectory, "Models", "Fod", "fod_deploy.json")),
                Environment.GetEnvironmentVariable("FOD_PROVIDER") is { Length: > 0 } p ? p : "cpu"));
        public static FodDetector Detector => _detector.Value;

        public static string TempDir()
        {
            var d = Path.Combine(Path.GetTempPath(), "MyUserApp.Fod.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(d);
            return d;
        }
    }
}
