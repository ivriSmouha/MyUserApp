using FellowOakDicom;
using FellowOakDicom.Imaging;
using MyUserApp.Models;
using SkiaSharp;
using System.IO;
using System.Runtime.InteropServices;

namespace MyUserApp.Services
{
    /// <summary>
    /// Turns a report picture into pixels the same way everywhere (editor, thumbnails, every export), and draws the circles
    /// on it (D2: this was copied three times, and the DICOM branch of the copies could not work, R4-H3).
    /// </summary>
    public static class PictureRenderer
    {
        /// <summary>True for the DICOM file extensions the app accepts (the app's one copy of this test; the detector has the same rule).</summary>
        public static bool IsDicom(string path)
        {
            string ext = Path.GetExtension(path ?? "").ToLowerInvariant();
            return ext == ".dcm" || ext == ".dicom";
        }

        /// <summary>
        /// Loads a picture as the editor shows it. DICOM: rendered by fo-dicom with the file's own window/level.
        /// Other formats: decoded by Skia. Throws <see cref="PictureException"/> with a reason a user can read.
        /// </summary>
        public static SKBitmap Load(string path) => Load(path, out _);

        /// <summary>As <see cref="Load(string)"/>; also returns the opened DICOM file (null for other formats).</summary>
        public static SKBitmap Load(string path, out DicomFile dicom) => Load(path, out dicom, 0);

        /// <summary>
        /// Photos larger than this (longest side) are scaled down for the editor only (R2-M8); exports and the detector
        /// always use the full picture, and DICOM is never scaled (its detail is what is inspected).
        /// </summary>
        public const int EditorMaxPhotoSide = 6000;

        /// <param name="maxPhotoSide">0: full size. Otherwise photos (not DICOM) are scaled so the longest side fits.</param>
        public static SKBitmap Load(string path, out DicomFile dicom, int maxPhotoSide)
        {
            dicom = null;
            if (!AppPaths.IsSafeToOpen(path)) throw new PictureException("the app does not open network or unusual paths from a report file");
            if (!File.Exists(path)) throw new PictureException("the file is missing");
            if (IsDicom(path))
            {
                try { dicom = DicomFile.Open(path, FileReadOption.ReadAll); }
                catch (Exception ex) { throw new PictureException("it is not a readable DICOM file (" + ex.Message + ")", ex); }
                return RenderDicom(dicom.Dataset);
            }
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (Exception ex) { throw new PictureException("the file could not be read (" + ex.Message + ")", ex); }
            SKBitmap bmp = null;
            SKEncodedOrigin origin = SKEncodedOrigin.TopLeft;
            try
            {
                using var data = SKData.CreateCopy(bytes);
                using var codec = SKCodec.Create(data);
                if (codec != null)
                {
                    origin = codec.EncodedOrigin;
                    // R3-L3: colours converted from the photo's own profile (Adobe RGB, Display P3, ...) to sRGB, which is
                    // what the screen and the exported JPEG assume
                    var info = codec.Info.WithColorSpace(SKColorSpace.CreateSrgb());
                    if (info.ColorType == SKColorType.Unknown || info.ColorType == SKColorType.Gray8) info = info.WithColorType(SKImageInfo.PlatformColorType);
                    bmp = SKBitmap.Decode(codec, info.WithAlphaType(SKAlphaType.Premul));
                }
            }
            catch (ArgumentException) { }       // Skia throws for bytes no codec recognises
            if (bmp == null) throw new PictureException("the picture is damaged or in a format the app can't read");
            bmp = Upright(bmp, origin);          // R2-M7: shown the way the camera held it
            if (maxPhotoSide > 0 && Math.Max(bmp.Width, bmp.Height) > maxPhotoSide)
            {
                double f = (double)maxPhotoSide / Math.Max(bmp.Width, bmp.Height);
                var small = bmp.Resize(new SKImageInfo(Math.Max(1, (int)(bmp.Width * f)), Math.Max(1, (int)(bmp.Height * f))), SKFilterQuality.Medium);
                if (small != null) { bmp.Dispose(); bmp = small; }
            }
            return bmp;
        }

        /// <summary>The EXIF orientation of a photo (TopLeft when it has none, or for DICOM). Reads the header only.</summary>
        public static SKEncodedOrigin ReadOrigin(string path)
        {
            if (IsDicom(path) || !AppPaths.LocalFileExists(path)) return SKEncodedOrigin.TopLeft;
            try
            {
                using var stream = new SKFileStream(path);
                using var codec = SKCodec.Create(stream);
                return codec?.EncodedOrigin ?? SKEncodedOrigin.TopLeft;
            }
            catch (Exception) { return SKEncodedOrigin.TopLeft; }
        }

        /// <summary>True when the origin swaps width and height (a photo taken sideways).</summary>
        public static bool SwapsSides(SKEncodedOrigin o) =>
            o is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

        /// <summary>Turns a decoded photo upright according to its EXIF orientation (R2-M7). Disposes the input when it makes a new bitmap.</summary>
        public static SKBitmap Upright(SKBitmap raw, SKEncodedOrigin origin)
        {
            if (origin == SKEncodedOrigin.TopLeft) return raw;
            int w = raw.Width, h = raw.Height;
            bool swap = SwapsSides(origin);
            var result = new SKBitmap(new SKImageInfo(swap ? h : w, swap ? w : h, raw.ColorType, raw.AlphaType));
            using (var canvas = new SKCanvas(result))
            {
                SKMatrix m = origin switch
                {
                    SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
                    SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
                    SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
                    SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),        // (x,y) → (y,x)
                    SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),      // (x,y) → (h-y, x)
                    SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),  // (x,y) → (h-y, w-x)
                    SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),    // (x,y) → (y, w-x)
                    _ => SKMatrix.Identity
                };
                canvas.SetMatrix(m);
                canvas.DrawBitmap(raw, 0, 0);
            }
            raw.Dispose();
            return result;
        }

        /// <summary>
        /// A circle placed on the raw (not turned) photo, moved to the same spot on the upright photo (R2-M7 migration of
        /// circles drawn before the app honoured EXIF orientation). Relative coordinates; radius is a fraction of the width.
        /// </summary>
        public static (double X, double Y, double R) ToUpright(double x, double y, double r, SKEncodedOrigin o, int rawWidth, int rawHeight)
        {
            double rUp = SwapsSides(o) ? r * rawWidth / rawHeight : r;      // same radius in pixels, new width
            return o switch
            {
                SKEncodedOrigin.TopRight => (1 - x, y, r),
                SKEncodedOrigin.BottomRight => (1 - x, 1 - y, r),
                SKEncodedOrigin.BottomLeft => (x, 1 - y, r),
                SKEncodedOrigin.LeftTop => (y, x, rUp),
                SKEncodedOrigin.RightTop => (1 - y, x, rUp),
                SKEncodedOrigin.RightBottom => (1 - y, 1 - x, rUp),
                SKEncodedOrigin.LeftBottom => (y, 1 - x, rUp),
                _ => (x, y, r)
            };
        }

        /// <summary>The raw (before turning) size of a photo, from its header.</summary>
        public static (int W, int H) RawSize(string path)
        {
            using var stream = new SKFileStream(path);
            using var codec = SKCodec.Create(stream);
            return codec == null ? (0, 0) : (codec.Info.Width, codec.Info.Height);
        }

        /// <summary>Renders a DICOM picture to a 32-bit bitmap (what the editor shows).</summary>
        public static SKBitmap RenderDicom(DicomDataset dataset)
        {
            IImage image;
            byte[] pixels;
            try
            {
                image = new DicomImage(dataset).RenderImage();
                pixels = image.AsBytes();
            }
            catch (Exception ex) { throw new PictureException("the DICOM picture could not be decoded (" + ex.Message + ")", ex); }
            string pi = dataset.GetSingleValueOrDefault(DicomTag.PhotometricInterpretation, "");
            if (pi.StartsWith("MONOCHROME", StringComparison.OrdinalIgnoreCase) && pixels.Length >= image.Width * image.Height * 4)
            {
                // R2-M8: a grey X-ray is kept as 8-bit grey: full detail, a quarter of the memory (15 MB instead of 61 MB)
                var grey = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Gray8, SKAlphaType.Opaque));
                var g = new byte[image.Width * image.Height];
                for (int i = 0, j = 0; i < g.Length; i++, j += 4) g[i] = pixels[j];
                IntPtr dst = grey.GetPixels();
                for (int y = 0; y < image.Height; y++)
                    Marshal.Copy(g, y * image.Width, dst + y * grey.RowBytes, image.Width);
                return grey;
            }
            var bitmap = new SKBitmap(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            int n = Math.Min(pixels.Length, bitmap.ByteCount);
            Marshal.Copy(pixels, 0, bitmap.GetPixels(), n);
            return bitmap;
        }

        /// <summary>The colour of a circle in exports and saved files: by author only (selection is screen state, M3).</summary>
        public static SKColor ColorOf(AuthorType author) => author switch
        {
            AuthorType.Inspector => SKColors.DodgerBlue,
            AuthorType.Verifier => SKColors.Yellow,
            AuthorType.AI => SKColors.Red,
            _ => SKColors.White
        };

        /// <summary>Brightness/contrast as a colour filter (null for no change).</summary>
        public static SKColorFilter CreateColorFilter(float brightness, float contrast)
        {
            if (brightness == 0f && contrast == 1f) return null;
            float b = brightness;
            var brightnessMatrix = new float[] { 1, 0, 0, 0, b, 0, 1, 0, 0, b, 0, 0, 1, 0, b, 0, 0, 0, 1, 0 };
            float c = contrast;
            float t = (1f - c) / 2f;
            var contrastMatrix = new float[] { c, 0, 0, 0, t, 0, c, 0, 0, t, 0, 0, c, 0, t, 0, 0, 0, 1, 0 };
            using var bf = SKColorFilter.CreateColorMatrix(brightnessMatrix);
            using var cf = SKColorFilter.CreateColorMatrix(contrastMatrix);
            return SKColorFilter.CreateCompose(bf, cf);
        }

        /// <summary>The picture with its adjustments and circles, as an encoded JPEG (quality 95).</summary>
        public static SKData ComposeJpeg(SKBitmap picture, IEnumerable<AnnotationModel> circles, ImageAdjustmentModel adjustments)
        {
            using var surface = SKSurface.Create(new SKImageInfo(picture.Width, picture.Height));
            if (surface == null) throw new PictureException($"not enough memory for a {picture.Width} x {picture.Height} picture");
            var canvas = surface.Canvas;
            using (var filter = CreateColorFilter(adjustments?.Brightness ?? 0f, adjustments?.Contrast ?? 1f))
            using (var bitmapPaint = new SKPaint { ColorFilter = filter })
                canvas.DrawBitmap(picture, 0, 0, bitmapPaint);
            using (var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 4 })
            {
                foreach (var a in circles ?? Enumerable.Empty<AnnotationModel>())
                {
                    paint.Color = ColorOf(a.Author);
                    float r = (float)(a.Radius * picture.Width);
                    canvas.DrawOval((float)(a.CenterX * picture.Width), (float)(a.CenterY * picture.Height), r, r, paint);
                }
            }
            using var image = surface.Snapshot();
            return image.Encode(SKEncodedImageFormat.Jpeg, 95) ?? throw new PictureException("the JPEG could not be encoded");
        }

        /// <summary>
        /// Writes bytes to a file atomically: a temp file in the same folder, then a move over the target (a file that is
        /// half written, or a smaller file over a bigger one, can't happen; R4-L4, R2-M1, R3-M1).
        /// </summary>
        public static void WriteFileAtomic(string path, ReadOnlySpan<byte> bytes)
        {
            string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes);
                    fs.Flush(flushToDisk: true);
                }
                File.Move(tmp, path, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
            }
        }
    }

    /// <summary>File helpers for messages.</summary>
    public static class FileState
    {
        /// <summary>True when another program holds the file open (so it can't be replaced now).</summary>
        public static bool IsInUse(string path)
        {
            if (!File.Exists(path)) return false;
            try { using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } return false; }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return false; }    // read-only: a different reason
        }
    }

    /// <summary>A picture could not be loaded or exported; the message says why in plain words.</summary>
    public sealed class PictureException : Exception
    {
        public PictureException(string message, Exception inner = null) : base(message, inner) { }
    }
}
