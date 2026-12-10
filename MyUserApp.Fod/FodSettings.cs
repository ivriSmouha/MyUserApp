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
        /// <summary>SHA-256 (hex) of each model file, by file name; a model whose checksum differs is refused (R4-M7).</summary>
        [JsonPropertyName("model_sha256")] public Dictionary<string, string> ModelSha256 { get; set; } = new();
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

        /// <summary>
        /// Reads and checks the settings. Throws <see cref="InvalidDataException"/> for a damaged file or a value the
        /// detector was not validated with (R4-M7): a wrong threshold or circle size gives nonsense alarms silently.
        /// </summary>
        public static FodSettings Load(string path)
        {
            FodSettings? s;
            try { s = JsonSerializer.Deserialize<FodSettings>(File.ReadAllText(path)); }
            catch (JsonException ex) { throw new InvalidDataException($"The settings file is damaged ({ex.Message}): {path}", ex); }
            if (s == null) throw new InvalidDataException($"Empty settings file: {path}");
            s.BaseDirectory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
            var problems = s.Problems();
            if (problems.Count > 0) throw new InvalidDataException($"Invalid detector settings in {path}: " + string.Join("; ", problems));
            return s;
        }

        static readonly string[] Providers = { "auto", "directml", "cpu" };

        /// <summary>Values out of the range the detector works in; empty when the settings are usable.</summary>
        public List<string> Problems()
        {
            var p = new List<string>();
            if (Models.Count == 0) p.Add("no models listed");
            if (!(Threshold > 0 && Threshold < 1)) p.Add($"thr {Threshold} must be between 0 and 1");
            if (!(MergeMm > 0)) p.Add($"merge_mm {MergeMm} must be above 0");
            if (!(PixelMm > 0)) p.Add($"pixel_mm {PixelMm} must be above 0");
            if (!(DisplayRadiusFactor > 0)) p.Add($"display_radius_factor {DisplayRadiusFactor} must be above 0");
            if (CpuThreads < 0) p.Add($"cpu_threads {CpuThreads} must be 0 or more");
            if (!Providers.Contains((ExecutionProvider ?? "auto").Trim().ToLowerInvariant()))
                p.Add($"execution_provider \"{ExecutionProvider}\" must be auto, directml or cpu");
            return p;
        }

        /// <summary>The models whose file checksum is not the one in <see cref="ModelSha256"/> (none listed: not checked).</summary>
        public List<string> ModelsWithWrongChecksum()
        {
            var wrong = new List<string>();
            foreach (var m in Models)
            {
                if (!ModelSha256.TryGetValue(m, out var want) || string.IsNullOrWhiteSpace(want)) continue;
                using var f = File.OpenRead(Path.Combine(BaseDirectory, m));
                string got = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f));
                if (!got.Equals(want.Trim(), StringComparison.OrdinalIgnoreCase)) wrong.Add(m);
            }
            return wrong;
        }

        /// <summary>The default location next to the executable: &lt;exe folder&gt;/Models/Fod/fod_deploy.json.</summary>
        public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "Models", "Fod", "fod_deploy.json");

        public IEnumerable<string> ModelPaths => Models.Select(m => Path.Combine(BaseDirectory, m));

        public bool IsValidated(string? part) => part != null && (ValidatedParts.Contains(part) || Parts.ContainsKey(part));
    }
}
