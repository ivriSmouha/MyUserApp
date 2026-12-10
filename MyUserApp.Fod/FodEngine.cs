using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace MyUserApp.Fod
{
    /// <summary>
    /// The NDEX FOD detector in process: ONNX Runtime with DirectML (any DirectX 12 GPU) or the CPU, fp32, no
    /// Python. Re-implements scripts/predict_fod.py predict_file (read_picture, half size, train_cnn.predict_heatmap
    /// of every model, mean, peaks, radius, merge) with the settings of deploy.json (Models/Fod/fod_deploy.json).
    /// Load once and reuse; one detection at a time per instance.
    /// </summary>
    internal sealed class FodEngine : IDisposable
    {
        public const int Tile = 768, Overlap = 96;      // train_cnn.predict_heatmap defaults
        static readonly string[] FlipNames = { "orig", "hflip", "vflip" };

        private readonly List<InferenceSession> _sessions = new();
        private readonly List<string> _modelNames;
        private readonly string _want;
        private readonly object _switch = new();

        public FodSettings Settings { get; }
        /// <summary>"DirectML" or "CPU": where the networks run.</summary>
        public string Provider { get; private set; } = "CPU";
        public bool UsesGpu => Provider == "DirectML";
        /// <summary>The GPU DirectML runs on (null on the CPU).</summary>
        public FodGpuAdapter? Adapter { get; private set; }
        /// <summary>Why DirectML or the asked-for adapter was not used, or null.</summary>
        public string? ProviderNote { get; private set; }
        /// <summary>Time to create the sessions (load the models).</summary>
        public TimeSpan LoadTime { get; private set; }
        /// <summary>Time of <see cref="WarmUp"/>, once it ran.</summary>
        public TimeSpan? WarmUpTime { get; private set; }
        /// <summary>False until the first network run (warm-up or detection).</summary>
        public bool IsWarm { get; private set; }

        /// <summary>"DirectML on NVIDIA RTX A5000 (adapter 0, 24564 MB)" or "CPU".</summary>
        public string ProviderDescription => UsesGpu && Adapter != null ? $"DirectML on {Adapter}" : "CPU";

        /// <param name="provider">Overrides settings.ExecutionProvider: "auto", "cpu" or "directml".</param>
        public FodEngine(FodSettings settings, string? provider = null)
        {
            Settings = settings;
            foreach (var p in settings.ModelPaths)
                if (!File.Exists(p)) throw new FileNotFoundException($"FOD model not found: {p}", p);
            var wrong = settings.ModelsWithWrongChecksum();
            if (wrong.Count > 0)
                throw new InvalidDataException($"FOD model file differs from the validated one (checksum): {string.Join(", ", wrong)}");
            _modelNames = settings.Models.Select(m => Path.GetFileNameWithoutExtension(m)).ToList();
            _want = (provider ?? settings.ExecutionProvider ?? "auto").Trim().ToLowerInvariant();
            var sw = Stopwatch.StartNew();
            if (_want != "cpu")
            {
                try
                {
                    var adapter = FodGpu.Pick(FodGpu.ListAdapters(), settings.GpuAdapter, out string? note);
                    using (var so = DirectMlOptions(adapter.Index))      // R4-L5: options freed once the sessions exist
                        foreach (var p in settings.ModelPaths) _sessions.Add(new InferenceSession(p, so));
                    Provider = "DirectML";
                    Adapter = adapter;
                    ProviderNote = note;
                    LoadTime = sw.Elapsed;
                    return;
                }
                catch (Exception ex) when (_want == "auto")
                {
                    DisposeSessions();
                    ProviderNote = "DirectML (GPU) could not start, using the CPU: " + ex.Message;
                }
            }
            LoadCpu();
            LoadTime = sw.Elapsed;
        }

        void LoadCpu()
        {
            _sessions.AddRange(NewCpuSessions());
            Provider = "CPU";
            Adapter = null;
        }

        List<InferenceSession> NewCpuSessions()
        {
            var list = new List<InferenceSession>();
            try
            {
                using var so = CpuOptions();
                foreach (var p in Settings.ModelPaths) list.Add(new InferenceSession(p, so));
                return list;
            }
            catch
            {
                foreach (var s in list) s.Dispose();
                throw;
            }
        }

        SessionOptions CpuOptions()
        {
            // R4-M8: no memory arena on the CPU. The arena keeps the peak of every tile's buffers for the life of the
            // process (about 9 GB after one detection); without it memory goes back after each run. Same results.
            var so = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, EnableCpuMemArena = false };
            if (Settings.CpuThreads > 0) so.IntraOpNumThreads = Settings.CpuThreads;
            return so;
        }

        static SessionOptions DirectMlOptions(int deviceId)
        {
            // DirectML's documented requirements: no memory pattern, sequential execution. The graphs are fp32 and
            // stay fp32 (no fp16 conversion).
            var so = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                EnableMemoryPattern = false,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL
            };
            so.AppendExecutionProvider_DML(deviceId);
            return so;
        }

        /// <summary>Gives up the GPU after a DirectML failure ("auto" only) and reloads the models on the CPU.</summary>
        void SwitchToCpu(string reason, List<InferenceSession>? cpuSessions = null)
        {
            lock (_switch)
            {
                DisposeSessions();
                var sw = Stopwatch.StartNew();
                if (cpuSessions != null)
                {
                    _sessions.AddRange(cpuSessions);
                    Provider = "CPU";
                    Adapter = null;
                }
                else LoadCpu();
                LoadTime += sw.Elapsed;
                ProviderNote = reason;
                SwitchCount++;
            }
        }

        /// <summary>How many times the engine gave up the GPU (0 or 1); lets the caller tell the user once.</summary>
        public int SwitchCount { get; private set; }

        /// <summary>Smallest picture side (full-size pixels) the detector takes: half a tile after halving (R4-M9).</summary>
        public const int MinSide = Tile / 2;

        public static FodEngine LoadDefault() => new(FodSettings.Load(FodSettings.DefaultPath));

        int Flips => Settings.Tta ? 3 : 1;
        bool Batched => Settings.TtaBatched || Flips == 1;

        /// <summary>
        /// One network run of every model on a tile of the size the pictures use, so DirectML compiles its shaders
        /// now and not on the first detection. Does nothing on the CPU (nothing to compile). If DirectML fails here
        /// with provider "auto", the detector moves to the CPU. Call off the UI thread.
        /// </summary>
        public TimeSpan WarmUp()
        {
            var sw = Stopwatch.StartNew();
            if (UsesGpu)
            {
                try { RunWarmUp(); }
                catch (OnnxRuntimeException ex) when (_want == "auto")
                {
                    SwitchToCpu("DirectML (GPU) failed on its first run, using the CPU: " + ex.Message);
                }
            }
            WarmUpTime = sw.Elapsed;
            IsWarm = true;
            return sw.Elapsed;
        }

        void RunWarmUp()
        {
            int batch = Batched ? Flips : 1;
            var x = new DenseTensor<float>(new[] { batch, 2, Tile, Tile });
            foreach (var s in _sessions)
            {
                using var r = s.Run(new[] { NamedOnnxValue.CreateFromTensor(s.InputMetadata.Keys.First(), x) });
            }
        }

        /// <summary>Runs the detector on a DICOM file.</summary>
        /// <param name="timing">Filled with the time of every step; a new one is made if null.</param>
        public FodResult DetectFile(string path, double? threshold = null, bool keepHeat = false, CancellationToken ct = default,
                                    FodTiming? timing = null)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            timing ??= new FodTiming();
            if (!FodPicture.IsDicomPath(path))
                throw new NotSupportedException("FOD detection works on the original DICOM (.dcm) X-ray pictures only.");
            var pic = FodPicture.Read(path, timing);
            return Detect(pic, path, threshold, keepHeat, ct, timing, sw);
        }

        /// <summary>Runs the detector on a DICOM dataset already open (only read). name: file name for the part and the log.</summary>
        public FodResult DetectDataset(FellowOakDicom.DicomDataset ds, string name, CancellationToken ct = default,
                                       FodTiming? timing = null, double? threshold = null, bool keepHeat = false)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            timing ??= new FodTiming();
            var pic = FodPicture.Read(ds, timing);
            return Detect(pic, name, threshold, keepHeat, ct, timing, sw);
        }

        FodResult Detect(FodPicture.Picture pic, string path, double? threshold, bool keepHeat, CancellationToken ct,
                         FodTiming timing, System.Diagnostics.Stopwatch sw)
        {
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

            var r = Detect(pic.Pixels, pic.Width, pic.Height, threshold, keepHeat, ct, timing);
            return new FodResult
            {
                File = path, Width = pic.Width, Height = pic.Height, Detections = r.Detections, Part = partInfo.Part,
                Warnings = warnings, Threshold = r.Threshold, Elapsed = sw.Elapsed,
                Heat = r.Heat, HeatWidth = r.HeatWidth, HeatHeight = r.HeatHeight,
                Timing = timing, Provider = r.Provider, Adapter = r.Adapter, Cold = r.Cold,
                TtaFlips = r.TtaFlips, TtaBatched = r.TtaBatched, BitsStored = pic.BitsStored, ConvertedFromLog = pic.ConvertedFromLog
            };
        }

        /// <summary>Runs the detector on a full-size picture already on the dose scale (row-major, width x height).</summary>
        public FodResult Detect(float[] dose, int width, int height, double? threshold = null, bool keepHeat = false,
                                CancellationToken ct = default, FodTiming? timing = null)
        {
            var sw = Stopwatch.StartNew();
            timing ??= new FodTiming();
            bool cold = !IsWarm;
            // R4-M9: a picture the networks can't take is the picture's problem, not the GPU's
            if (width < MinSide || height < MinSide)
                throw new FodInputException($"The picture is too small for FOD detection ({width} x {height} pixels; at least {MinSide} x {MinSide} are needed).");
            long t = FodTiming.Now;
            var img2 = FodPreprocessing.HalfSizeArea(dose, width, height, out int w2, out int h2);
            timing.Since("half_size", t);
            var x = FodPreprocessing.Normalise(img2, w2, h2, timing);
            ct.ThrowIfCancellationRequested();
            float[] heat;
            try
            {
                heat = Heatmap(x, w2, h2, ct, timing);
            }
            catch (OnnxRuntimeException ex) when (UsesGpu && _want == "auto")
            {
                // R4-M9: try the picture on separate CPU sessions first; the GPU is given up only when the CPU succeeds
                // (then the GPU itself is the problem). If the CPU fails too, the picture is the problem: the GPU stays.
                var cpu = NewCpuSessions();
                try
                {
                    heat = Heatmap(cpu, x, w2, h2, ct, timing);
                }
                catch (Exception cpuEx)
                {
                    foreach (var c in cpu) c.Dispose();
                    if (cpuEx is OperationCanceledException) throw;
                    throw new FodInputException("The detector could not process this picture (" + cpuEx.Message + ").", ex);
                }
                SwitchToCpu("DirectML (GPU) failed, using the CPU: " + ex.Message, cpu);
            }
            IsWarm = true;
            double thr = threshold ?? Settings.Threshold;
            var dets = FodPeaks.Detect(heat, w2, h2, thr, Settings.MergeMm / Settings.PixelMm, timing);
            return new FodResult
            {
                File = "", Width = width, Height = height, Detections = dets, Threshold = thr, Elapsed = sw.Elapsed,
                Heat = keepHeat ? heat : null, HeatWidth = w2, HeatHeight = h2,
                Timing = timing, Provider = Provider, Adapter = Adapter?.Name, Cold = cold,
                TtaFlips = Flips, TtaBatched = Batched
            };
        }

        /// <summary>
        /// train_cnn.predict_heatmap for every model, then their mean. x is the [2, h, w] network input.
        /// </summary>
        public float[] Heatmap(float[] x, int w, int h, CancellationToken ct = default, FodTiming? timing = null) =>
            Heatmap(_sessions, x, w, h, ct, timing);

        float[] Heatmap(IReadOnlyList<InferenceSession> sessions, float[] x, int w, int h, CancellationToken ct, FodTiming? timing)
        {
            timing ??= new FodTiming();
            var perModel = sessions.Select((s, i) => HeatmapOne(s, _modelNames[i], x, w, h, ct, timing)).ToList();
            if (perModel.Count == 1) return perModel[0];
            long t = FodTiming.Now;
            var mean = new float[w * h];
            // np.mean(stack, axis=0) in float32
            for (int i = 0; i < mean.Length; i++)
            {
                float s = 0;
                foreach (var m in perModel) s += m[i];
                mean[i] = s / perModel.Count;
            }
            timing.Since("average_models", t);
            return mean;
        }

        /// <summary>
        /// One model over the picture in 768 px tiles with 96 px overlap, each tile run as itself, flipped
        /// horizontally and flipped vertically, flipped back and averaged. Steps timed: "tensor_copy" (tiles into
        /// the input tensors), "infer:&lt;model&gt;" (the network calls; with tta_batched false
        /// "infer:&lt;model&gt;:orig|hflip|vflip"), "flip_back_accumulate" (outputs back into the heat map).
        /// </summary>
        private float[] HeatmapOne(InferenceSession sess, string model, float[] x, int W, int H, CancellationToken ct, FodTiming timing)
        {
            int n = W * H;
            var outp = new float[n];
            var cnt = new float[n];
            int step = Tile - Overlap;
            int flips = Flips;
            bool batched = Batched;
            string inputName = sess.InputMetadata.Keys.First();
            string inferStep = "infer:" + model;
            for (int y0s = 0; y0s < Math.Max(H - Tile, 0) + step; y0s += step)
            {
                for (int x0s = 0; x0s < Math.Max(W - Tile, 0) + step; x0s += step)
                {
                    ct.ThrowIfCancellationRequested();
                    long t = FodTiming.Now;
                    int y0 = Math.Min(y0s, Math.Max(H - Tile, 0)), x0 = Math.Min(x0s, Math.Max(W - Tile, 0));
                    int ph = Math.Min(Tile, H - y0), pw = Math.Min(Tile, W - x0);
                    int qh = ph + (16 - ph % 16) % 16, qw = pw + (16 - pw % 16) % 16;   // padded to multiples of 16 (reflect)
                    // the flipped tiles: 0 = as is, 1 = horizontal flip, 2 = vertical flip
                    var input = new DenseTensor<float>(new[] { flips, 2, qh, qw });
                    int plane = qh * qw;
                    FillTile(x, n, W, x0, y0, pw, ph, qw, qh, flips, input.Buffer);
                    timing.Since("tensor_copy", t);

                    IDisposable? results = null;
                    try
                    {
                        // the output [flips, 1, qh, qw]: flip f's heat at f * plane
                        ReadOnlyMemory<float> ob;
                        if (batched)
                        {
                            t = FodTiming.Now;
                            var res = sess.Run(new[] { NamedOnnxValue.CreateFromTensor(inputName, input) });
                            results = res;
                            var o = res.First().AsTensor<float>();
                            ob = o is DenseTensor<float> dt ? dt.Buffer : o.ToArray();
                            timing.Since(inferStep, t);
                        }
                        else
                        {
                            var all = new float[flips * plane];
                            for (int f = 0; f < flips; f++)
                            {
                                t = FodTiming.Now;
                                var one = new DenseTensor<float>(input.Buffer.Slice(f * 2 * plane, 2 * plane), new[] { 1, 2, qh, qw });
                                using var res = sess.Run(new[] { NamedOnnxValue.CreateFromTensor(inputName, one) });
                                var o = res.First().AsTensor<float>();
                                if (o is DenseTensor<float> dt) dt.Buffer.Span.CopyTo(all.AsSpan(f * plane, plane));
                                else o.ToArray().CopyTo(all, f * plane);
                                timing.Since($"{inferStep}:{FlipNames[f]}", t);
                            }
                            ob = all;
                        }

                        t = FodTiming.Now;
                        AccumulateTile(ob, outp, cnt, W, x0, y0, pw, ph, qw, qh, flips);
                        timing.Since("flip_back_accumulate", t);
                    }
                    finally { results?.Dispose(); }
                }
            }
            long tn = FodTiming.Now;
            Parallel.For(0, H, y =>
            {
                for (int i = y * W, e = i + W; i < e; i++) outp[i] /= Math.Max(cnt[i], 1f);
            });
            timing.Since("flip_back_accumulate", tn);
            return outp;
        }

        /// <summary>
        /// The input tensor of one tile, [flips, 2, qh, qw]: the tile of both channels, reflect-padded (OpenCV
        /// BORDER_REFLECT_101) to qh x qw; flips 1 and 2 are its horizontal and vertical mirror images. One task per
        /// (channel, row); every element is written exactly once, so the result does not depend on the threads.
        /// </summary>
        static void FillTile(float[] x, int n, int W, int x0, int y0, int pw, int ph, int qw, int qh, int flips, Memory<float> buffer)
        {
            int plane = qh * qw;
            Parallel.For(0, 2 * qh, cy =>
            {
                int c = cy / qh, yy = cy % qh;
                var buf = buffer.Span;
                int sy = y0 + FodPreprocessing.Reflect101(yy, ph);
                var src = x.AsSpan(c * n + sy * W + x0, pw);
                var row = buf.Slice(c * plane + yy * qw, qw);
                src.CopyTo(row);
                for (int xx = pw; xx < qw; xx++) row[xx] = src[FodPreprocessing.Reflect101(xx, pw)];
                if (flips > 1)
                {
                    var h = buf.Slice((2 + c) * plane + yy * qw, qw);          // horizontal flip: the row reversed
                    row.CopyTo(h);
                    h.Reverse();
                    row.CopyTo(buf.Slice((4 + c) * plane + (qh - 1 - yy) * qw, qw));   // vertical flip: rows reversed
                }
            });
        }

        /// <summary>
        /// Adds one tile's output to the heat map: per pixel acc = h + flip_back(h_h) + flip_back(h_v) (in that
        /// order, as train_cnn.predict_heatmap), outp += acc / flips, cnt += 1, cropped to the tile. One task per
        /// row; tiles run one after another and a row of a tile touches its own pixels only, so every pixel gets
        /// the same additions in the same order as with one thread (bit-identical).
        /// </summary>
        static void AccumulateTile(ReadOnlyMemory<float> output, float[] outp, float[] cnt, int W, int x0, int y0,
                                   int pw, int ph, int qw, int qh, int flips)
        {
            int plane = qh * qw;
            Parallel.For(0, ph, yy =>
            {
                var ob = output.Span;
                int o0 = yy * qw, o1 = plane + yy * qw, o2 = 2 * plane + (qh - 1 - yy) * qw;
                int i0 = (y0 + yy) * W + x0;
                for (int xx = 0; xx < pw; xx++)
                {
                    float acc = 0f;
                    acc += ob[o0 + xx];
                    if (flips > 1)
                    {
                        acc += ob[o1 + (qw - 1 - xx)];
                        acc += ob[o2 + xx];
                    }
                    int i = i0 + xx;
                    outp[i] += acc / flips;
                    cnt[i] += 1f;
                }
            });
        }

        void DisposeSessions()
        {
            foreach (var s in _sessions) s.Dispose();
            _sessions.Clear();
        }

        public void Dispose() => DisposeSessions();
    }
}
