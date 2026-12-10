using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MyUserApp.Fod
{
    /// <summary>
    /// The detector's log: one JSON object per line (JSON Lines), one line per detection and one per start-up
    /// (provider, adapter, load and warm-up times). Written under the user's local application data
    /// (%LOCALAPPDATA%\MyUserApp\logs\fod-YYYY-MM.jsonl), never next to the program, whose folder may be read-only.
    /// Writing the log never makes a detection fail.
    /// </summary>
    internal static class FodLog
    {
        private static readonly object Gate = new();
        private static readonly UTF8Encoding Utf8 = new(false);
        // readable lines: "+02:00", Hebrew file names and backslashes as they are (the file is UTF-8)
        private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>Tests point the log elsewhere so they do not write into the user's real log.</summary>
        internal static string? FolderOverride { get; set; }

        public static string DefaultFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyUserApp", "logs");

        public static string FileIn(string folder, DateTimeOffset t) => Path.Combine(folder, $"fod-{t:yyyy-MM}.jsonl");

        /// <summary>
        /// Appends one line. Returns the file written, or null when neither the folder nor the temp-folder
        /// fallback could be written.
        /// </summary>
        public static string? Append(JsonObject record, string? folder = null)
        {
            string line = record.ToJsonString(Json) + "\n";
            foreach (var dir in new[] { folder ?? FolderOverride ?? DefaultFolder, Path.Combine(Path.GetTempPath(), "MyUserApp", "logs") })
            {
                try
                {
                    Directory.CreateDirectory(dir);
                    string path = FileIn(dir, DateTimeOffset.Now);
                    lock (Gate) File.AppendAllText(path, line, Utf8);
                    return path;
                }
                catch (Exception) { /* try the next folder */ }
            }
            return null;
        }

        static double Ms(double v) => Math.Round(v, 1);
        static string Now() => DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture);

        /// <summary>The line of one detection: what ran where, the result, and the time of every step in ms.</summary>
        public static JsonObject DetectionRecord(FodResult r)
        {
            var ms = new JsonObject();
            if (r.Timing != null) foreach (var (step, v) in r.Timing.Steps) ms[step] = Ms(v);
            return new JsonObject
            {
                ["time"] = Now(),
                ["event"] = "detect",
                ["file"] = Path.GetFileName(r.File),
                ["path"] = r.File,
                ["part"] = r.Part,
                ["width"] = r.Width,
                ["height"] = r.Height,
                ["bits_stored"] = r.BitsStored,
                ["f15i_converted"] = r.ConvertedFromLog,
                ["provider"] = r.Provider,
                ["adapter"] = r.Adapter,
                ["cold"] = r.Cold,
                ["tta_flips"] = r.TtaFlips,
                ["tta_batched"] = r.TtaBatched,
                ["threshold"] = r.Threshold,
                ["detections"] = r.Detections.Count,
                ["top_score"] = r.Detections.Count > 0 ? r.Detections[0].Score : null,
                ["warnings"] = new JsonArray(r.Warnings.Select(w => (JsonNode?)JsonValue.Create(w)).ToArray()),
                ["ms"] = ms,
            };
        }

        /// <summary>The start-up line: provider and adapter actually used, model load and warm-up times.</summary>
        public static JsonObject StartRecord(FodEngine d, string? error = null)
        {
            return new JsonObject
            {
                ["time"] = Now(),
                ["event"] = "start",
                ["provider"] = d.Provider,
                ["adapter"] = d.Adapter?.Name,
                ["adapter_index"] = d.Adapter?.Index,
                ["adapter_vram_mb"] = d.Adapter == null ? null : d.Adapter.DedicatedVideoMemory / (1024 * 1024),
                ["cpu_threads"] = d.Provider == "CPU" ? (d.Settings.CpuThreads > 0 ? d.Settings.CpuThreads : null) : null,
                ["models"] = new JsonArray(d.Settings.Models.Select(m => (JsonNode?)JsonValue.Create(m)).ToArray()),
                ["load_ms"] = Ms(d.LoadTime.TotalMilliseconds),
                ["warmup_ms"] = d.WarmUpTime == null ? null : Ms(d.WarmUpTime.Value.TotalMilliseconds),
                ["note"] = d.ProviderNote,
                ["error"] = error,
            };
        }

        /// <summary>A start-up that failed before a detector existed (models missing, ...).</summary>
        public static JsonObject StartFailedRecord(string error) => new()
        {
            ["time"] = Now(),
            ["event"] = "start",
            ["error"] = error,
        };
    }
}
