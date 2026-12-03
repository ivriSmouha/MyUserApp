using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace MyUserApp.Fod
{
    /// <summary>
    /// The NDEX FOD detector in process: ONNX Runtime (DirectML GPU or CPU), no Python. Re-implements
    /// scripts/predict_fod.py predict_file (read_picture, half size, train_cnn.predict_heatmap of every model,
    /// mean, peaks, radius, merge) with the settings of deploy.json (Models/Fod/fod_deploy.json).
    /// Thread-safe; load once and reuse (loading the models takes about a second).
    /// </summary>
    public sealed class FodDetector : IDisposable
    {
        public const int Tile = 768, Overlap = 96;      // train_cnn.predict_heatmap defaults

        private readonly List<InferenceSession> _sessions = new();
        public FodSettings Settings { get; }
        /// <summary>"DirectML" or "CPU": where the networks run.</summary>
        public string Provider { get; private set; } = "CPU";
        /// <summary>Why DirectML was not used, when it was asked for (or "auto") and failed.</summary>
        public string? ProviderNote { get; private set; }

        /// <param name="provider">Overrides settings.ExecutionProvider: "auto", "cpu" or "directml".</param>
        public FodDetector(FodSettings settings, string? provider = null)
        {
            Settings = settings;
            foreach (var p in settings.ModelPaths)
                if (!File.Exists(p)) throw new FileNotFoundException($"FOD model not found: {p}", p);
            string want = (provider ?? settings.ExecutionProvider ?? "auto").Trim().ToLowerInvariant();
            if (want != "cpu")
            {
                try
                {
                    foreach (var p in settings.ModelPaths) _sessions.Add(new InferenceSession(p, DirectMlOptions()));
                    Provider = "DirectML";
                    return;
                }
                catch (Exception ex) when (want == "auto")
                {
                    foreach (var s in _sessions) s.Dispose();
                    _sessions.Clear();
                    ProviderNote = "DirectML (GPU) not available, using the CPU: " + ex.Message;
                }
            }
            foreach (var p in settings.ModelPaths) _sessions.Add(new InferenceSession(p, CpuOptions()));
            Provider = "CPU";
        }

        SessionOptions CpuOptions()
        {
            var so = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
            if (Settings.CpuThreads > 0) so.IntraOpNumThreads = Settings.CpuThreads;
            return so;
        }

        static SessionOptions DirectMlOptions()
        {
            // DirectML needs sequential execution and no memory pattern
            var so = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                EnableMemoryPattern = false,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL
            };
            so.AppendExecutionProvider_DML(0);
            return so;
        }

        public static FodDetector LoadDefault() => new(FodSettings.Load(FodSettings.DefaultPath));

        /// <summary>Runs the detector on a DICOM file.</summary>
        public FodResult DetectFile(string path, double? threshold = null, bool keepHeat = false, CancellationToken ct = default)
        {
            var sw = Stopwatch.StartNew();
            if (!FodPicture.IsDicomPath(path))
                throw new NotSupportedException("FOD detection works on the original DICOM (.dcm) X-ray pictures only.");
            var pic = FodPicture.Read(path);
            var warnings = new List<string>();
            if (pic.ConvertedFromLog)
                warnings.Add("12-bit (F-15I) picture: converted from log to dose scale as NDEX does.");
            var partInfo = FodPartNames.FromFileName(path);
            if (partInfo.Note != null) warnings.Add(partInfo.Note);
            if (partInfo.Part == null)
                warnings.Add("Part not recognised from the file name; the shared models were used.");
            else if (!Settings.IsValidated(partInfo.Part))
                warnings.Add($"Part {partInfo.Part} has not been validated for the detector; check the results by eye.");
            if (Math.Abs(pic.Width - 3520) > 400 || Math.Abs(pic.Height - 4318) > 400)
                warnings.Add($"Picture size {pic.Width} x {pic.Height} differs from the CR pictures the detector was trained on (3520 x 4318 at 0.1 mm).");

            var r = Detect(pic.Pixels, pic.Width, pic.Height, threshold, keepHeat, ct);
            return new FodResult
            {
                File = path, Width = pic.Width, Height = pic.Height, Detections = r.Detections, Part = partInfo.Part,
                Warnings = warnings, Threshold = r.Threshold, Elapsed = sw.Elapsed,
                Heat = r.Heat, HeatWidth = r.HeatWidth, HeatHeight = r.HeatHeight
            };
        }

        /// <summary>Runs the detector on a full-size picture already on the dose scale (row-major, width x height).</summary>
        public FodResult Detect(float[] dose, int width, int height, double? threshold = null, bool keepHeat = false, CancellationToken ct = default)
        {
            var sw = Stopwatch.StartNew();
            var img2 = FodPreprocessing.HalfSizeArea(dose, width, height, out int w2, out int h2);
            var x = FodPreprocessing.Normalise(img2, w2, h2);
            ct.ThrowIfCancellationRequested();
            var heat = Heatmap(x, w2, h2, ct);
            double thr = threshold ?? Settings.Threshold;
            var dets = FodPeaks.Detect(heat, w2, h2, thr, Settings.MergeMm / Settings.PixelMm);
            return new FodResult
            {
                File = "", Width = width, Height = height, Detections = dets, Threshold = thr, Elapsed = sw.Elapsed,
                Heat = keepHeat ? heat : null, HeatWidth = w2, HeatHeight = h2
            };
        }

        /// <summary>
        /// train_cnn.predict_heatmap for every model, then their mean. x is the [2, h, w] network input.
        /// </summary>
        public float[] Heatmap(float[] x, int w, int h, CancellationToken ct = default)
        {
            var perModel = _sessions.Select(s => HeatmapOne(s, x, w, h, ct)).ToList();
            if (perModel.Count == 1) return perModel[0];
            var mean = new float[w * h];
            // np.mean(stack, axis=0) in float32
            for (int i = 0; i < mean.Length; i++)
            {
                float s = 0;
                foreach (var m in perModel) s += m[i];
                mean[i] = s / perModel.Count;
            }
            return mean;
        }

        private float[] HeatmapOne(InferenceSession sess, float[] x, int W, int H, CancellationToken ct)
        {
            int n = W * H;
            var outp = new float[n];
            var cnt = new float[n];
            int step = Tile - Overlap;
            int flips = Settings.Tta ? 3 : 1;
            string inputName = sess.InputMetadata.Keys.First();
            for (int y0s = 0; y0s < Math.Max(H - Tile, 0) + step; y0s += step)
            {
                for (int x0s = 0; x0s < Math.Max(W - Tile, 0) + step; x0s += step)
                {
                    ct.ThrowIfCancellationRequested();
                    int y0 = Math.Min(y0s, Math.Max(H - Tile, 0)), x0 = Math.Min(x0s, Math.Max(W - Tile, 0));
                    int ph = Math.Min(Tile, H - y0), pw = Math.Min(Tile, W - x0);
                    int qh = ph + (16 - ph % 16) % 16, qw = pw + (16 - pw % 16) % 16;   // padded to multiples of 16 (reflect)
                    // batch of the flipped tiles: 0 = as is, 1 = horizontal flip, 2 = vertical flip
                    var input = new DenseTensor<float>(new[] { flips, 2, qh, qw });
                    var buf = input.Buffer.Span;
                    int plane = qh * qw;
                    for (int c = 0; c < 2; c++)
                        for (int yy = 0; yy < qh; yy++)
                        {
                            int sy = y0 + FodPreprocessing.Reflect101(yy, ph);
                            int srow = c * n + sy * W + x0;
                            for (int xx = 0; xx < qw; xx++)
                            {
                                float v = x[srow + FodPreprocessing.Reflect101(xx, pw)];
                                buf[c * plane + yy * qw + xx] = v;
                                if (flips > 1)
                                {
                                    buf[(2 + c) * plane + yy * qw + (qw - 1 - xx)] = v;
                                    buf[(4 + c) * plane + (qh - 1 - yy) * qw + xx] = v;
                                }
                            }
                        }
                    using var results = sess.Run(new[] { NamedOnnxValue.CreateFromTensor(inputName, input) });
                    var o = results.First().AsTensor<float>();
                    ReadOnlySpan<float> ob = o is DenseTensor<float> dt ? dt.Buffer.Span : o.ToArray();
                    // acc = h + flip_back(h_h) + flip_back(h_v), then / len(flips), cropped to the tile
                    for (int yy = 0; yy < ph; yy++)
                        for (int xx = 0; xx < pw; xx++)
                        {
                            float acc = 0f;
                            acc += ob[yy * qw + xx];
                            if (flips > 1)
                            {
                                acc += ob[plane + yy * qw + (qw - 1 - xx)];
                                acc += ob[2 * plane + (qh - 1 - yy) * qw + xx];
                            }
                            int i = (y0 + yy) * W + x0 + xx;
                            outp[i] += acc / flips;
                            cnt[i] += 1f;
                        }
                }
            }
            for (int i = 0; i < n; i++) outp[i] /= Math.Max(cnt[i], 1f);
            return outp;
        }

        public void Dispose()
        {
            foreach (var s in _sessions) s.Dispose();
            _sessions.Clear();
        }
    }
}
