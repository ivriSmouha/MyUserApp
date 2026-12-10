using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyUserApp.Fod
{
    /// <summary>
    /// Detector settings: a copy of the values of NDEX deploy.json (written by tools/export_onnx.py into
    /// Models/Fod/fod_deploy.json next to the .onnx files).
    /// </summary>
    internal sealed class FodSettings
    {
        /// <summary>ONNX files (relative to the settings file) whose heat maps are averaged.</summary>
        [JsonPropertyName("models")] public List<string> Models { get; set; } = new();
        /// <summary>Score threshold on the heat-map peaks (NDEX: 0.175).</summary>
        [JsonPropertyName("thr")] public double Threshold { get; set; } = 0.175;
        /// <summary>Alarms closer than this many mm to a better one are dropped (NDEX: 6).</summary>
        [JsonPropertyName("merge_mm")] public double MergeMm { get; set; } = 6;
        /// <summary>Full-size pixel pitch in mm (0.1).</summary>
        [JsonPropertyName("pixel_mm")] public double PixelMm { get; set; } = 0.1;
        /// <summary>Flip test-time augmentation (original, horizontal, vertical), as NDEX does by default.</summary>
        [JsonPropertyName("tta")] public bool Tta { get; set; } = true;
        /// <summary>
        /// "auto" (default): DirectML on a DirectX 12 GPU if there is one, else the CPU; "cpu"; "directml".
        /// </summary>
        [JsonPropertyName("execution_provider")] public string ExecutionProvider { get; set; } = "auto";
        /// <summary>
        /// GPU for DirectML: "" (default) = the hardware adapter with the most video memory; a number = that DXGI
        /// adapter index; text = the first adapter whose name contains it (e.g. "A5000"). See <see cref="FodGpu.Pick"/>.
        /// </summary>
        [JsonPropertyName("gpu_adapter")] public string GpuAdapter { get; set; } = "";
        /// <summary>
        /// Run the flipped tiles as one batch of 3 per network call (default, faster). false = one call per flip,
        /// so the log shows each flip's time; same results.
        /// </summary>
        [JsonPropertyName("tta_batched")] public bool TtaBatched { get; set; } = true;
        /// <summary>CPU threads for ONNX Runtime (0 = its default: one per physical core).</summary>
        [JsonPropertyName("cpu_threads")] public int CpuThreads { get; set; } = 0;
        /// <summary>Drawn circle radius = factor x detection radius (NDEX's overlay draws 1.8 x r).</summary>
        [JsonPropertyName("display_radius_factor")] public double DisplayRadiusFactor { get; set; } = 1.8;
        /// <summary>Per-part overrides of NDEX deploy.json (currently empty there).</summary>
        [JsonPropertyName("parts")] public Dictionary<string, JsonElement> Parts { get; set; } = new();
        /// <summary>Parts covered by NDEX's leave-aircraft-out test; other parts get a warning.</summary>
        [JsonPropertyName("validated_parts")] public List<string> ValidatedParts { get; set; } = new();

        /// <summary>Folder of the settings file; model paths are relative to it.</summary>
        [JsonIgnore] public string BaseDirectory { get; set; } = "";

        public static FodSettings Load(string path)
        {
            var s = JsonSerializer.Deserialize<FodSettings>(File.ReadAllText(path))
                    ?? throw new InvalidDataException($"Empty settings file: {path}");
            s.BaseDirectory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
            if (s.Models.Count == 0) throw new InvalidDataException($"No models listed in {path}");
            return s;
        }

        /// <summary>The default location next to the executable: &lt;exe folder&gt;/Models/Fod/fod_deploy.json.</summary>
        public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "Models", "Fod", "fod_deploy.json");

        public IEnumerable<string> ModelPaths => Models.Select(m => Path.Combine(BaseDirectory, m));

        public bool IsValidated(string? part) => part != null && (ValidatedParts.Contains(part) || Parts.ContainsKey(part));
    }
}
