namespace MyUserApp.Fod
{
    /// <summary>
    /// Peaks of the heat map, their radius and the merging of close alarms: NDEX train_cnn.peaks_to_detections
    /// (with_radius=True), the radius / rounding lines of predict_fod.predict_file and predict_fod.merge_close.
    /// </summary>
    public static class FodPeaks
    {
        public const int Scale = 2;       // train_cnn.S: the heat map is at half size

        /// <summary>
        /// Local maxima (heat == maximum_filter(heat, 2 * nms + 1) and heat &gt; thr), best first, at most maxPeaks,
        /// with the equivalent radius of the half-maximum region connected to the peak inside a 96 px window.
        /// Returns (x, y, score, halfMaxRadius) in full-size pixels; score not yet rounded.
        /// </summary>
        public static List<(double X, double Y, float Score, double R)> Peaks(float[] heat, int w, int h, double thr, int nms = 12, int maxPeaks = 2000)
        {
            var mx = MaxFilter(heat, w, h, nms);
            var cand = new List<(int X, int Y, float S)>();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    float v = heat[i];
                    if (v == mx[i] && v > thr) cand.Add((x, y, v));
                }
            // np.argsort(-sc): best first (ties keep row-major order, as a stable sort would)
            var order = cand.Select((c, i) => (c, i)).OrderByDescending(t => t.c.S).ThenBy(t => t.i).Take(maxPeaks);
            var res = new List<(double, double, float, double)>();
            foreach (var (c, _) in order)
            {
                int count = HalfMaxArea(heat, w, h, c.X, c.Y, c.S);
                double r = Math.Sqrt(count / Math.PI) * Scale;
                res.Add((c.X * Scale, c.Y * Scale, c.S, r));
            }
            return res;
        }

        /// <summary>The detections of predict_fod.predict_file from the averaged heat map.</summary>
        /// <param name="timing">Gets "peaks_nms" (maximum filter, peaks, radius, scores) and "merge".</param>
        public static List<FodDetection> Detect(float[] heat, int w, int h, double thr, double mergeDistPx, FodTiming? timing = null)
        {
            long t = FodTiming.Now;
            var dets = Peaks(heat, w, h, thr)
                .Select(p => new FodDetection(p.X, p.Y, Math.Max(2.4 * p.R, 20.0), RoundPy((double)p.Score, 3)))
                .ToList();
            timing?.Since("peaks_nms", t); t = FodTiming.Now;
            var merged = MergeClose(dets, mergeDistPx);
            timing?.Since("merge", t);
            return merged;
        }

        /// <summary>predict_fod.merge_close: keep an alarm only if it is at least dist from every better one kept.</summary>
        public static List<FodDetection> MergeClose(List<FodDetection> dets, double dist)
        {
            if (dist <= 0) return dets;
            var kept = new List<FodDetection>();
            foreach (var d in dets.OrderByDescending(d => d.Score))      // stable, like Python's sorted
                if (kept.All(k => (d.X - k.X) * (d.X - k.X) + (d.Y - k.Y) * (d.Y - k.Y) >= dist * dist)) kept.Add(d);
            return kept;
        }

        /// <summary>
        /// Python's round(x, n) on a float: rounds the exact binary value (.NET's "F" format is exact since
        /// .NET Core 3.0). Exact ties, which need a dyadic value such as 0.0625, are the only possible difference.
        /// </summary>
        public static double RoundPy(double v, int digits) =>
            double.Parse(v.ToString("F" + digits, System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// scipy.ndimage.maximum_filter(heat, size=2r+1) (mode 'reflect'; for a maximum this equals the maximum
        /// over the part of the window inside the image). Separable: rows, then columns.
        /// </summary>
        public static float[] MaxFilter(float[] a, int w, int h, int r)
        {
            var t = new float[w * h];
            Parallel.For(0, h, y =>
            {
                int o = y * w;
                for (int x = 0; x < w; x++)
                {
                    int x0 = Math.Max(x - r, 0), x1 = Math.Min(x + r, w - 1);
                    float m = a[o + x0];
                    for (int k = x0 + 1; k <= x1; k++) if (a[o + k] > m) m = a[o + k];
                    t[o + x] = m;
                }
            });
            var res = new float[w * h];
            Parallel.For(0, h, y =>
            {
                int y0 = Math.Max(y - r, 0), y1 = Math.Min(y + r, h - 1);
                for (int x = 0; x < w; x++)
                {
                    float m = t[y0 * w + x];
                    for (int k = y0 + 1; k <= y1; k++) { float v = t[k * w + x]; if (v > m) m = v; }
                    res[y * w + x] = m;
                }
            });
            return res;
        }

        /// <summary>
        /// Size of the 4-connected region of heat &gt; 0.5 * score that holds the peak, inside
        /// heat[max(y-48,0) : y+48, max(x-48,0) : x+48] (ndimage.label's default structure).
        /// </summary>
        public static int HalfMaxArea(float[] heat, int w, int h, int px, int py, float score, int win = 48)
        {
            int y0 = Math.Max(py - win, 0), x0 = Math.Max(px - win, 0);
            int y1 = Math.Min(py + win, h), x1 = Math.Min(px + win, w);      // exclusive
            int sw = x1 - x0, sh = y1 - y0;
            float lim = 0.5f * score;
            var seen = new bool[sw * sh];
            var stack = new Stack<int>();
            int start = (py - y0) * sw + (px - x0);
            if (!(heat[py * w + px] > lim)) return 0;
            stack.Push(start); seen[start] = true;
            int count = 0;
            while (stack.Count > 0)
            {
                int i = stack.Pop(); count++;
                int sx = i % sw, sy = i / sw;
                void Try(int nx, int ny)
                {
                    if (nx < 0 || ny < 0 || nx >= sw || ny >= sh) return;
                    int j = ny * sw + nx;
                    if (seen[j] || !(heat[(ny + y0) * w + nx + x0] > lim)) return;
                    seen[j] = true; stack.Push(j);
                }
                Try(sx - 1, sy); Try(sx + 1, sy); Try(sx, sy - 1); Try(sx, sy + 1);
            }
            return count;
        }
    }
}
