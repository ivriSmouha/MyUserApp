using System.Collections;
using FellowOakDicom;
using Microsoft.ML.OnnxRuntime;

namespace MyUserApp.Fod
{
    /// <summary>
    /// One FOD location found by the detector, in full-size image pixels of the DICOM picture: x = column,
    /// y = row counted from the TOP, both from the centre of the top-left pixel.
    /// </summary>
    /// <param name="X">Centre column.</param>
    /// <param name="Y">Centre row (from the top).</param>
    /// <param name="R">Radius of the circle to draw around the object, in pixels (1.8 x the detector's object
    /// radius, as NDEX's overlay draws it; setting display_radius_factor in Models/Fod/fod_deploy.json).</param>
    public sealed record FodCircle(double X, double Y, double R)
    {
        /// <summary>The detector's score for this alarm (heat-map peak, 0-1; higher = more certain).</summary>
        public double Score { get; init; }
    }

    /// <summary>
    /// The result of one detection: the circles (best first; the object is the list of them, so code that treats
    /// the result as a list keeps working) and what the inspector should know about how they were found.
    /// </summary>
    public sealed class FodDetection : IReadOnlyList<FodCircle>
    {
        public FodDetection(IReadOnlyList<FodCircle> circles, IReadOnlyList<string> warnings, string device, string? providerNote,
                            bool switchedToCpu, double seconds)
        {
            Circles = circles;
            Warnings = warnings;
            Device = device;
            ProviderNote = providerNote;
            SwitchedToCpu = switchedToCpu;
            Seconds = seconds;
        }

        public IReadOnlyList<FodCircle> Circles { get; }
        /// <summary>Why this result may be less reliable: part not validated, 12-bit picture converted, unusual size.</summary>
        public IReadOnlyList<string> Warnings { get; }
        /// <summary>"GPU" or "CPU": where this detection ran.</summary>
        public string Device { get; }
        /// <summary>Why the GPU (or the GPU asked for in the settings) is not used, or null.</summary>
        public string? ProviderNote { get; }
        /// <summary>True only for the detection during which the detector gave up the GPU (tell the user once).</summary>
        public bool SwitchedToCpu { get; }
        /// <summary>Time of the whole call, waiting for the models included.</summary>
        public double Seconds { get; }

        public int Count => Circles.Count;
        public FodCircle this[int index] => Circles[index];
        public IEnumerator<FodCircle> GetEnumerator() => Circles.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>
    /// The detector is not installed correctly (settings or model file missing, damaged or not the validated one).
    /// <see cref="UserMessage"/> says so in one sentence; the technical cause is <see cref="Exception.InnerException"/>.
    /// </summary>
    public sealed class FodSetupException : Exception
    {
        public FodSetupException(string userMessage, Exception inner) : base(userMessage + " " + inner.Message, inner)
        {
            UserMessage = userMessage;
        }

        public string UserMessage { get; }
    }

    /// <summary>The detector can't handle this picture (for example far too small); the detector itself is fine.</summary>
    public sealed class FodInputException : Exception
    {
        public FodInputException(string message, Exception? inner = null) : base(message, inner) { }
    }

    /// <summary>
    /// FOD detection: give it the DICOM X-ray picture, get the FOD locations back as circles.
    /// <para>
    /// Inside (not part of the contract): the NDEX U-Nets run with ONNX Runtime on the GPU (DirectML) or the
    /// CPU, with automatic fallback to the CPU; models and settings come from &lt;exe folder&gt;/Models/Fod/; every
    /// start-up and detection is logged with its step times to %LOCALAPPDATA%\MyUserApp\logs. The models are
    /// loaded on the first call (or by <see cref="WarmUpInBackground"/>) and kept. Thread-safe; one detection
    /// at a time.
    /// </para>
    /// </summary>
    public static class FodDetector
    {
        // one detection at a time; a waiting caller can give up (R4-M4)
        private static readonly SemaphoreSlim Gate = new(1, 1);
        private static readonly object WarmUpLock = new();
        private static FodEngine? _engine;
        private static Task? _warmUp;
        private static int _switchesReported;

        /// <summary>
        /// Finds the FOD in a DICOM picture (the dataset the caller already has open; it is only read).
        /// Blocks for about 2 s on a GPU, 1.5 min on a CPU: call it off the UI thread.
        /// </summary>
        /// <returns>The circles, best first (empty when there is nothing to report), with the warnings and device.</returns>
        /// <exception cref="NotSupportedException">Not a single-channel 8/16-bit picture.</exception>
        /// <exception cref="FodInputException">The detector can't take this picture (too small).</exception>
        /// <exception cref="FodSetupException">The models or their settings are missing, damaged or not the validated ones.</exception>
        /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
        public static FodDetection Detect(DicomFile dicom, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(dicom);
            return Run((engine, timing) => engine.DetectDataset(dicom.Dataset, dicom.File?.Name ?? "", ct, timing), ct);
        }

        /// <summary>Finds the FOD in a DICOM file (.dcm). See <see cref="Detect(DicomFile, CancellationToken)"/>.</summary>
        public static FodDetection Detect(string dicomPath, CancellationToken ct = default) =>
            Run((engine, timing) => engine.DetectFile(dicomPath, ct: ct, timing: timing), ct);

        /// <summary>
        /// Loads the models and, on a GPU, runs them once (DirectML compiles its shaders on the first run), in the
        /// background, so the first detection is not slower. Call once when the app starts. Never throws; a
        /// detection asked for meanwhile waits for it. A setup fault found here is kept in <see cref="Problem"/>.
        /// </summary>
        public static Task WarmUpInBackground()
        {
            lock (WarmUpLock)
            {
                return _warmUp ??= Task.Run(() =>
                {
                    Gate.Wait();
                    try
                    {
                        var engine = Engine(out _);
                        engine.WarmUp();
                        FodLog.Append(FodLog.StartRecord(engine));
                    }
                    catch (Exception ex)
                    {
                        FodLog.Append(FodLog.StartFailedRecord(ex.InnerException?.Message ?? ex.Message));
                    }
                    finally { Gate.Release(); }
                });
            }
        }

        /// <summary>"GPU" or "CPU": where the last detection ran (or will run); "" before the models are loaded.</summary>
        public static string Device
        {
            get
            {
                var e = _engine;
                return e == null ? "" : e.UsesGpu ? "GPU" : "CPU";
            }
        }

        /// <summary>
        /// Why the detector can't be used (a sentence for the user), or null when it loaded or has not been tried.
        /// Set by a failed warm-up or detection; cleared when the models load.
        /// </summary>
        public static string? Problem { get; private set; }

        /// <summary>True for the file extensions read as DICOM (.dcm, .dicom): the one copy of this rule, used by the app too.</summary>
        public static bool IsDicomPath(string path) => FodPicture.IsDicomPath(path ?? "");

        // ---- internals ----

        /// <summary>The engine, loaded from the default settings on first use (caller holds Gate).</summary>
        static FodEngine Engine(out bool loadedNow)
        {
            loadedNow = false;
            if (_engine != null) return _engine;
            try
            {
                _engine = new FodEngine(LoadSettings(FodSettings.DefaultPath));
            }
            catch (FodSetupException ex)
            {
                Problem = ex.UserMessage;
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OnnxRuntimeException)
            {
                var setup = new FodSetupException(Describe(ex), ex);
                Problem = setup.UserMessage;
                throw setup;
            }
            Problem = null;
            loadedNow = true;
            return _engine;
        }

        static FodSettings LoadSettings(string path)
        {
            if (!File.Exists(path))
                throw new FodSetupException(Sentence("its settings file is missing"),
                                            new FileNotFoundException($"FOD detector settings not found: {path}", path));
            return FodSettings.Load(path);
        }

        /// <summary>One sentence for the user about a setup fault (R4-L1); the technical text goes to the log.</summary>
        internal static string Describe(Exception ex) => Sentence(ex switch
        {
            FileNotFoundException => "a model file is missing",
            InvalidDataException d when d.Message.Contains("checksum") => "a model file is not the validated one",
            InvalidDataException d when d.Message.Contains("damaged") || d.Message.Contains("Empty") => "its settings file is damaged",
            InvalidDataException => "its settings have values it was not validated with",
            OnnxRuntimeException => "a model file is damaged or can't be read",
            UnauthorizedAccessException => "its files can't be read (permissions)",
            _ => "its files can't be read"
        });

        static string Sentence(string what) =>
            $"The FOD detector is not installed correctly ({what}). Manual inspection is not affected. Contact support.";

        static FodDetection Run(Func<FodEngine, FodTiming, FodResult> detect, CancellationToken ct)
        {
            long t0 = FodTiming.Now;
            Gate.Wait(ct);
            try
            {
                var timing = new FodTiming();
                var engine = Engine(out bool loadedNow);
                if (loadedNow)
                {
                    timing.Add("load_models", engine.LoadTime.TotalMilliseconds);
                    FodLog.Append(FodLog.StartRecord(engine));
                }
                var result = detect(engine, timing);
                long t = FodTiming.Now;
                var circles = ToCircles(result, engine.Settings.DisplayRadiusFactor);
                timing.Since("annotations", t);
                timing.Since("total", t0);
                FodLog.Append(FodLog.DetectionRecord(result));
                bool switched = engine.SwitchCount > _switchesReported;
                _switchesReported = engine.SwitchCount;
                return new FodDetection(circles, result.Warnings, engine.UsesGpu ? "GPU" : "CPU", engine.ProviderNote, switched,
                                        (FodTiming.Now - t0) / (double)System.Diagnostics.Stopwatch.Frequency);
            }
            finally { Gate.Release(); }
        }

        /// <summary>The alarms (best first) as the circles to draw: radius = factor x object radius.</summary>
        internal static IReadOnlyList<FodCircle> ToCircles(FodResult result, double displayRadiusFactor) =>
            result.Detections.Select(d => new FodCircle(d.X, d.Y, displayRadiusFactor * d.R) { Score = d.Score }).ToList();
    }
}
