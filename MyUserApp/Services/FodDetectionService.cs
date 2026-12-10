using System.Diagnostics;
using System.IO;
using FellowOakDicom;
using MyUserApp.DicomAnnotations;
using MyUserApp.Fod;
using MyUserApp.Models;

namespace MyUserApp.Services
{
    /// <summary>
    /// A detection for the editor: the AI circles to draw, how long it took, where it ran, the picture size, and what
    /// the inspector should know (warnings; why the GPU is not used; whether it was given up during this run).
    /// </summary>
    public sealed record EditorDetection(List<AnnotationModel> Annotations, double Seconds, string Device, int Width, int Height,
                                         IReadOnlyList<string> Warnings, string? ProviderNote, bool SwitchedToCpu);

    /// <summary>
    /// The app's AI service: hands the DICOM picture to the FOD detector (<see cref="FodDetector"/>), off the UI
    /// thread, and turns the circles it returns into the editor's AI circles (relative coordinates, editable like
    /// hand-drawn ones). The detector loads, warms up, falls back to the CPU and logs by itself.
    /// </summary>
    public sealed class FodDetectionService : IAnnotationService
    {
        public static FodDetectionService Instance { get; } = new FodDetectionService();

        private FodDetectionService() { }

        /// <summary>Why the detector can't be used (one sentence for the user), or null (R4-L1).</summary>
        public string? Problem => FodDetector.Problem;

        /// <summary>
        /// G-24: which detector made the circles (model checksums and threshold from fod_deploy.json), kept with the
        /// report's AI notes so a later reader knows the version.
        /// </summary>
        public static string DetectorVersion => _version ??= ReadVersion();
        private static string? _version;

        private static string Short(string? sha) => string.IsNullOrEmpty(sha) ? "?" : sha.Substring(0, Math.Min(8, sha.Length));

        private static string ReadVersion()
        {
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "Models", "Fod", "fod_deploy.json");
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                var models = root.TryGetProperty("model_sha256", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.Object
                    ? string.Join(", ", m.EnumerateObject().OrderBy(p => p.Name).Select(p => p.Name + " " + Short(p.Value.GetString())))
                    : "";
                string thr = root.TryGetProperty("thr", out var t) ? t.ToString() : "?";
                return $"models {(models.Length > 0 ? models : "unknown")}; threshold {thr}";
            }
            catch (Exception) { return "unknown"; }
        }

        /// <summary>"GPU", "CPU", or "" before the models are loaded.</summary>
        public string Device => FodDetector.Device;

        /// <summary>Starts loading the detector in the background (call when the app starts).</summary>
        public Task WarmUpAsync() => FodDetector.WarmUpInBackground();

        /// <summary>
        /// Detects FOD in a DICOM picture. <paramref name="loaded"/>: the picture as the editor already opened it, if
        /// it has it; otherwise the file is opened here.
        /// </summary>
        public Task<EditorDetection> DetectForEditorAsync(string imagePath, DicomFile? loaded = null, CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var dicom = loaded ?? DicomFile.Open(imagePath);
                var detection = FodDetector.Detect(dicom, ct);
                int width = dicom.Dataset.GetSingleValue<ushort>(DicomTag.Columns);
                int height = dicom.Dataset.GetSingleValue<ushort>(DicomTag.Rows);
                return new EditorDetection(ToAnnotations(detection, width, height), sw.Elapsed.TotalSeconds, detection.Device, width, height,
                                           detection.Warnings, detection.ProviderNote, detection.SwitchedToCpu);
            }, ct);
        }

        public async Task<List<AnnotationModel>> GetAnnotationsAsync(string imagePath) =>
            (await DetectForEditorAsync(imagePath)).Annotations;

        /// <summary>The detector's circles (image pixels, y from the top) as the editor's AI circles (relative).</summary>
        public static List<AnnotationModel> ToAnnotations(IEnumerable<FodCircle> circles, int width, int height)
        {
            return circles.Select(c =>
            {
                var (cx, cy, r) = CircleGeometry.ToRelative(c.X, c.Y, c.R, width, height);
                return new AnnotationModel { Author = AuthorType.AI, CenterX = cx, CenterY = cy, Radius = r, Score = Math.Round(c.Score, 3) };
            }).ToList();
        }

        /// <summary>
        /// The app's circles of one picture -> ellipses in image pixels for the DICOM annotation layer (the save
        /// feature, <see cref="DicomAnnotationLayer"/>). Colours: inspector green (as the inspectors' own circles in
        /// the original files), verifier yellow, AI red.
        /// </summary>
        public static List<ImageEllipse> ToEllipses(IEnumerable<AnnotationModel> annotations, int width, int height)
        {
            return annotations.Select(a => CircleGeometry.ToImageEllipse(a.CenterX, a.CenterY, a.Radius, width, height, ColorOf(a.Author))
                                             with { AdjustedBy = a.Author == AuthorType.AI ? a.AdjustedBy : null }).ToList();
        }

        public static string ColorOf(AuthorType author) => author switch
        {
            AuthorType.Inspector => "0 255 0",
            AuthorType.Verifier => "255 255 0",
            AuthorType.AI => "255 0 0",
            _ => "255 255 255"
        };
    }
}
