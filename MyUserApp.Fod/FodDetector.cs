using FellowOakDicom;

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
    public sealed record FodCircle(double X, double Y, double R);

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
        private static readonly object Gate = new();
        private static FodEngine? _engine;
        private static Task? _warmUp;

        /// <summary>
        /// Finds the FOD in a DICOM picture (the dataset the caller already has open; it is only read).
        /// Blocks for about 2 s on a GPU, 1.5 min on a CPU: call it off the UI thread.
        /// </summary>
        /// <returns>The circles, best first; empty when there is nothing to report.</returns>
        /// <exception cref="NotSupportedException">Not a single-channel 8/16-bit picture.</exception>
        /// <exception cref="FileNotFoundException">The models or their settings are missing next to the program.</exception>
        public static IReadOnlyList<FodCircle> Detect(DicomFile dicom, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(dicom);
            return Run(dicom.File?.Name ?? "", (engine, timing) => engine.DetectDataset(dicom.Dataset, dicom.File?.Name ?? "", ct, timing));
        }

        /// <summary>Finds the FOD in a DICOM file (.dcm). See <see cref="Detect(DicomFile, CancellationToken)"/>.</summary>
        public static IReadOnlyList<FodCircle> Detect(string dicomPath, CancellationToken ct = default) =>
            Run(dicomPath, (engine, timing) => engine.DetectFile(dicomPath, ct: ct, timing: timing));

        /// <summary>
        /// Loads the models and, on a GPU, runs them once (DirectML compiles its shaders on the first run), in the
        /// background, so the first detection is not slower. Call once when the app starts. Never throws; a
        /// detection asked for meanwhile waits for it.
        /// </summary>
        public static Task WarmUpInBackground()
        {
            lock (Gate)
            {
                return _warmUp ??= Task.Run(() =>
                {
                    lock (Gate)
                    {
                        try
                        {
                            var engine = Engine(out _);
                            engine.WarmUp();
                            FodLog.Append(FodLog.StartRecord(engine));
                        }
                        catch (Exception ex)
                        {
                            FodLog.Append(FodLog.StartFailedRecord(ex.Message));
                        }
                    }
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

        // ---- internals ----

        /// <summary>The engine, loaded from the default settings on first use (caller holds Gate).</summary>
        static FodEngine Engine(out bool loadedNow)
        {
            loadedNow = false;
            if (_engine != null) return _engine;
            string settings = FodSettings.DefaultPath;
            if (!File.Exists(settings))
                throw new FileNotFoundException($"FOD detector settings not found: {settings}", settings);
            _engine = new FodEngine(FodSettings.Load(settings));
            loadedNow = true;
            return _engine;
        }

        static IReadOnlyList<FodCircle> Run(string name, Func<FodEngine, FodTiming, FodResult> detect)
        {
            lock (Gate)
            {
                long t0 = FodTiming.Now;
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
                return circles;
            }
        }

        /// <summary>The alarms (best first) as the circles to draw: radius = factor x object radius.</summary>
        internal static IReadOnlyList<FodCircle> ToCircles(FodResult result, double displayRadiusFactor) =>
            result.Detections.Select(d => new FodCircle(d.X, d.Y, displayRadiusFactor * d.R)).ToList();
    }
}
