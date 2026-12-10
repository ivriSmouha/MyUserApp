namespace MyUserApp.Fod
{
    /// <summary>
    /// One alarm of the FOD detector, in full-size image pixels (0.1 mm per pixel; x = column, y = row,
    /// origin top-left), exactly as NDEX scripts/predict_fod.py writes it.
    /// </summary>
    /// <param name="X">Column of the peak.</param>
    /// <param name="Y">Row of the peak.</param>
    /// <param name="R">Approximate object radius (NDEX: max(2.4 x half-maximum radius, 20)). An inspector-style
    /// circle is about 1.5-2 times larger; <see cref="FodSettings.DisplayRadiusFactor"/> is what the app draws.</param>
    /// <param name="Score">Heat-map peak value (rounded to 3 decimals, as NDEX does).</param>
    public sealed record FodDetection(double X, double Y, double R, double Score);

    /// <summary>The result of one detection run on one picture.</summary>
    public sealed class FodResult
    {
        public required string File { get; init; }
        public required int Width { get; init; }
        public required int Height { get; init; }
        /// <summary>Alarms at the configured threshold, best first.</summary>
        public required IReadOnlyList<FodDetection> Detections { get; init; }
        /// <summary>NDEX part id derived from the file name (e.g. 7L, 11AR), or null.</summary>
        public string? Part { get; init; }
        /// <summary>Messages for the user: part not validated, 12-bit picture converted, ...</summary>
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
        public double Threshold { get; init; }
        /// <summary>Detector time (reading the file to the merged alarms).</summary>
        public TimeSpan Elapsed { get; init; }
        /// <summary>Time of every step in ms; the caller may add its own (mapping to annotations, total).</summary>
        public FodTiming? Timing { get; init; }
        /// <summary>"DirectML" or "CPU": where the networks ran for this picture.</summary>
        public string Provider { get; init; } = "CPU";
        /// <summary>The GPU's name when <see cref="Provider"/> is DirectML.</summary>
        public string? Adapter { get; init; }
        /// <summary>True for the first run after loading without a warm-up (DirectML compiles its shaders then).</summary>
        public bool Cold { get; init; }
        public int TtaFlips { get; init; } = 1;
        public bool TtaBatched { get; init; } = true;
        public int BitsStored { get; init; }
        public bool ConvertedFromLog { get; init; }
        /// <summary>The averaged heat map at half size (row-major), kept only when asked for.</summary>
        public float[]? Heat { get; init; }
        public int HeatWidth { get; init; }
        public int HeatHeight { get; init; }
    }
}
