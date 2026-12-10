using System.Numerics;

namespace MyUserApp.Fod
{
    /// <summary>
    /// The network input of NDEX, re-implemented: train_cnn.normalise and the half-size step of predict_fod.py.
    /// </summary>
    internal static class FodPreprocessing
    {
        /// <summary>
        /// cv2.resize(img, (w // 2, h // 2), interpolation=INTER_AREA). For even sizes this is the mean of each
        /// 2 x 2 block (OpenCV's fast area path); for odd sizes the last row / column is dropped, which differs
        /// from OpenCV's general area path only on that border line.
        /// </summary>
        public static float[] HalfSizeArea(float[] img, int width, int height, out int w2, out int h2)
        {
            w2 = width / 2; h2 = height / 2;
            var dst = new float[w2 * h2];
            int ow = w2;
            Parallel.For(0, h2, y =>
            {
                int r0 = 2 * y * width, r1 = r0 + width, o = y * ow;
                for (int x = 0; x < ow; x++)
                {
                    int c = 2 * x;
                    dst[o + x] = (img[r0 + c] + img[r0 + c + 1] + img[r1 + c] + img[r1 + c + 1]) * 0.25f;
                }
            });
            return dst;
        }

        /// <summary>
        /// train_cnn.normalise: L = -log1p(max(img, 0)); ch0 = clip((L - blur60(L)) / 0.5, -4, 4);
        /// ch1 = clip((L - blur12(L)) / 0.3, -4, 4). Returns [2, h, w] row-major.
        /// </summary>
        public static float[] Normalise(float[] img2, int w, int h, FodTiming? timing = null)
        {
            int n = w * h;
            long t = FodTiming.Now;
            var L = new float[n];
            Parallel.For(0, h, y =>
            {
                int o = y * w;
                for (int x = 0; x < w; x++) L[o + x] = (float)-Math.Log(1.0 + Math.Max(img2[o + x], 0f));
            });
            timing?.Since("log1p", t); t = FodTiming.Now;
            var b60 = GaussianBlur(L, w, h, 60);
            timing?.Since("blur_sigma60", t); t = FodTiming.Now;
            var b12 = GaussianBlur(L, w, h, 12);
            timing?.Since("blur_sigma12", t); t = FodTiming.Now;
            var x2 = new float[2 * n];
            Parallel.For(0, h, y =>
            {
                int o = y * w;
                for (int x = 0; x < w; x++)
                {
                    int i = o + x;
                    x2[i] = Math.Clamp((L[i] - b60[i]) / 0.5f, -4f, 4f);
                    x2[n + i] = Math.Clamp((L[i] - b12[i]) / 0.3f, -4f, 4f);
                }
            });
            timing?.Since("channels_clip", t);
            return x2;
        }

        /// <summary>
        /// cv2.getGaussianKernel for a float image: ksize = round(sigma * 8 + 1) | 1 taps,
        /// exp(-(i - (ksize-1)/2)^2 / (2 sigma^2)) normalised to sum 1 (computed in double, stored as float).
        /// </summary>
        public static float[] GaussianKernel(double sigma)
        {
            int ksize = ((int)Math.Round(sigma * 8 + 1, MidpointRounding.AwayFromZero)) | 1;
            var k = new double[ksize];
            double s2 = -0.5 / (sigma * sigma), sum = 0;
            for (int i = 0; i < ksize; i++) { double x = i - (ksize - 1) * 0.5; k[i] = Math.Exp(s2 * x * x); sum += k[i]; }
            var kf = new float[ksize];
            for (int i = 0; i < ksize; i++) kf[i] = (float)(k[i] / sum);
            return kf;
        }

        /// <summary>BORDER_REFLECT_101 index (OpenCV's default border; numpy 'reflect').</summary>
        public static int Reflect101(int i, int n)
        {
            if (n == 1) return 0;
            while (i < 0 || i >= n)
            {
                if (i < 0) i = -i;
                if (i >= n) i = 2 * n - 2 - i;
            }
            return i;
        }

        /// <summary>cv2.GaussianBlur(src, (0, 0), sigma) on a float image: separable, BORDER_REFLECT_101.</summary>
        public static float[] GaussianBlur(float[] src, int w, int h, double sigma)
        {
            var k = GaussianKernel(sigma);
            int ks = k.Length, r = ks / 2;
            int vw = Vector<float>.Count;
            var tmp = new float[w * h];
            // horizontal pass
            Parallel.For(0, h, () => new float[w + 2 * r], (y, _, pad) =>
            {
                int o = y * w;
                for (int i = 0; i < w + 2 * r; i++) pad[i] = src[o + Reflect101(i - r, w)];
                var dst = tmp.AsSpan(o, w);
                dst.Clear();
                for (int t = 0; t < ks; t++)
                {
                    var kv = new Vector<float>(k[t]);
                    float kt = k[t];
                    var srow = pad.AsSpan(t, w);
                    int x = 0;
                    for (; x <= w - vw; x += vw)
                        (new Vector<float>(dst.Slice(x)) + kv * new Vector<float>(srow.Slice(x))).CopyTo(dst.Slice(x));
                    for (; x < w; x++) dst[x] += kt * srow[x];
                }
                return pad;
            }, _ => { });
            // vertical pass
            var dstImg = new float[w * h];
            Parallel.For(0, h, y =>
            {
                var dst = dstImg.AsSpan(y * w, w);
                for (int t = 0; t < ks; t++)
                {
                    int sy = Reflect101(y + t - r, h);
                    var kv = new Vector<float>(k[t]);
                    float kt = k[t];
                    var srow = tmp.AsSpan(sy * w, w);
                    int x = 0;
                    for (; x <= w - vw; x += vw)
                        (new Vector<float>(dst.Slice(x)) + kv * new Vector<float>(srow.Slice(x))).CopyTo(dst.Slice(x));
                    for (; x < w; x++) dst[x] += kt * srow[x];
                }
            });
            return dstImg;
        }
    }
}
