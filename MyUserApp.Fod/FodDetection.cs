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
        public TimeSpan Elapsed { get; init; }
        /// <summary>The averaged heat map at half size (row-major), kept only when asked for.</summary>
        public float[]? Heat { get; init; }
        public int HeatWidth { get; init; }
        public int HeatHeight { get; init; }
    }
}
