using MyUserApp.Fod;
using System.IO;
using MyUserApp.Models;

namespace MyUserApp.Services
{
    /// <summary>
    /// The real AI service: the NDEX FOD detector (two U-Nets, ONNX Runtime) running inside the app.
    /// Models and settings are read from &lt;exe folder&gt;/Models/Fod/ (fod_deploy.json, *.onnx), loaded on first use
    /// and kept for the session. Detection runs on a worker thread; one run at a time.
    /// </summary>
    public sealed class FodDetectionService : IAnnotationService
    {
        public static FodDetectionService Instance { get; } = new FodDetectionService();

        private readonly object _lock = new();
        private FodDetector? _detector;
        private readonly SemaphoreSlim _oneAtATime = new(1, 1);

        private FodDetectionService() { }

        /// <summary>Loads the models if needed (about 1-2 s) and returns the detector.</summary>
        public FodDetector GetDetector()
        {
            lock (_lock)
            {
                if (_detector != null) return _detector;
                string settings = FodSettings.DefaultPath;
                if (!File.Exists(settings))
                    throw new FileNotFoundException($"FOD detector settings not found: {settings}", settings);
                _detector = new FodDetector(FodSettings.Load(settings));
                return _detector;
            }
        }

        /// <summary>Runs the detector on a DICOM picture without blocking the caller.</summary>
        public async Task<FodResult> DetectAsync(string imagePath, CancellationToken ct = default)
        {
            await _oneAtATime.WaitAsync(ct);
            try
            {
                return await Task.Run(() => GetDetector().DetectFile(imagePath, ct: ct), ct);
            }
            finally
            {
                _oneAtATime.Release();
            }
        }

        public async Task<List<AnnotationModel>> GetAnnotationsAsync(string imagePath)
        {
            var result = await DetectAsync(imagePath);
            return ToAnnotations(result, GetDetector().Settings.DisplayRadiusFactor);
        }

        /// <summary>
        /// Detections (full-size pixel indices, x = column) -> the app's relative circles: centre at the pixel's
        /// centre over the picture size, radius relative to the picture width (as the editor draws it).
        /// </summary>
        public static List<AnnotationModel> ToAnnotations(FodResult result, double displayRadiusFactor)
        {
            return result.Detections.Select(d =>
            {
                var (cx, cy, r) = FodCircles.ToRelative(d, result.Width, result.Height, displayRadiusFactor);
                return new AnnotationModel { Author = AuthorType.AI, CenterX = cx, CenterY = cy, Radius = r, Score = d.Score };
            }).ToList();
        }

        /// <summary>
        /// The app's circles of one picture -> ellipses in image pixels for the DICOM annotation layer
        /// (inverse of <see cref="ToAnnotations"/>). Colours: inspector green (as the inspectors' own circles in the
        /// original files), verifier yellow, AI red.
        /// </summary>
        public static List<ImageEllipse> ToEllipses(IEnumerable<AnnotationModel> annotations, int width, int height)
        {
            return annotations.Select(a => FodCircles.ToImageEllipse(a.CenterX, a.CenterY, a.Radius, width, height, ColorOf(a.Author))).ToList();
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
