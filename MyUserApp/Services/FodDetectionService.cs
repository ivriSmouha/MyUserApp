using MyUserApp.Fod;
using System.IO;
using MyUserApp.Models;

namespace MyUserApp.Services
{
    /// <summary>A detection for the editor: the detector's result and the circles to draw.</summary>
    public sealed record EditorDetection(FodResult Result, List<AnnotationModel> Annotations, string? LogFile);

    /// <summary>
    /// The real AI service: the NDEX FOD detector (two U-Nets, ONNX Runtime, DirectML GPU or CPU) running inside
    /// the app. Models and settings are read from &lt;exe folder&gt;/Models/Fod/ (fod_deploy.json, *.onnx). They are
    /// loaded and warmed up in the background when the app starts (<see cref="WarmUpAsync"/>), else on first use,
    /// and kept for the session. Detection runs on a worker thread, one run at a time. Every start-up and detection
    /// writes a line to the log (<see cref="FodLog"/>, %LOCALAPPDATA%\MyUserApp\logs).
    /// </summary>
    public sealed class FodDetectionService : IAnnotationService
    {
        public static FodDetectionService Instance { get; } = new FodDetectionService();

        private readonly object _lock = new();
        private FodDetector? _detector;
        private readonly SemaphoreSlim _oneAtATime = new(1, 1);
        private Task? _warmUp;

        private FodDetectionService() { }

        /// <summary>True while the background start-up (model load, GPU warm-up) runs.</summary>
        public bool IsWarmingUp => _warmUp is { IsCompleted: false };

        /// <summary>The start-up error, if loading the detector failed in the background.</summary>
        public string? WarmUpError { get; private set; }

        /// <summary>Loads the models if needed (about 1-2 s) and returns the detector.</summary>
        public FodDetector GetDetector() => GetDetector(out _);

        FodDetector GetDetector(out bool loadedNow)
        {
            lock (_lock)
            {
                loadedNow = false;
                if (_detector != null) return _detector;
                string settings = FodSettings.DefaultPath;
                if (!File.Exists(settings))
                    throw new FileNotFoundException($"FOD detector settings not found: {settings}", settings);
                _detector = new FodDetector(FodSettings.Load(settings));
                loadedNow = true;
                return _detector;
            }
        }

        /// <summary>
        /// Loads the models and runs the GPU once in the background (DirectML compiles its shaders on the first run,
        /// a few seconds), so the first Detect click is fast. Never throws; never blocks the caller. A detection
        /// started meanwhile waits for it.
        /// </summary>
        public Task WarmUpAsync()
        {
            lock (_lock)
            {
                return _warmUp ??= Task.Run(async () =>
                {
                    await _oneAtATime.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        var det = GetDetector();
                        det.WarmUp();
                        FodLog.Append(FodLog.StartRecord(det));
                    }
                    catch (Exception ex)
                    {
                        WarmUpError = ex.Message;
                        FodLog.Append(FodLog.StartFailedRecord(ex.Message));
                    }
                    finally
                    {
                        _oneAtATime.Release();
                    }
                });
            }
        }

        /// <summary>Runs the detector on a DICOM picture without blocking the caller.</summary>
        public async Task<FodResult> DetectAsync(string imagePath, CancellationToken ct = default) =>
            (await DetectForEditorAsync(imagePath, ct)).Result;

        /// <summary>
        /// Detection plus the editor's circles, timed step by step ("annotations" and "total" added to the
        /// detector's steps) and logged as one line.
        /// </summary>
        public async Task<EditorDetection> DetectForEditorAsync(string imagePath, CancellationToken ct = default)
        {
            await _oneAtATime.WaitAsync(ct);
            try
            {
                return await Task.Run(() =>
                {
                    long t0 = FodTiming.Now;
                    var timing = new FodTiming();
                    var det = GetDetector(out bool loadedNow);
                    if (loadedNow)
                    {
                        timing.Add("load_models", det.LoadTime.TotalMilliseconds);
                        FodLog.Append(FodLog.StartRecord(det));
                    }
                    var result = det.DetectFile(imagePath, ct: ct, timing: timing);
                    long t = FodTiming.Now;
                    var annotations = ToAnnotations(result, det.Settings.DisplayRadiusFactor);
                    timing.Since("annotations", t);
                    timing.Since("total", t0);
                    string? log = FodLog.Append(FodLog.DetectionRecord(result));
                    return new EditorDetection(result, annotations, log);
                }, ct);
            }
            finally
            {
                _oneAtATime.Release();
            }
        }

        public async Task<List<AnnotationModel>> GetAnnotationsAsync(string imagePath) =>
            (await DetectForEditorAsync(imagePath)).Annotations;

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
