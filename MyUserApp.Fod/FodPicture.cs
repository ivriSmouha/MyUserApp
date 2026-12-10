using FellowOakDicom;
using FellowOakDicom.Imaging;

namespace MyUserApp.Fod
{
    /// <summary>
    /// Reads a DICOM picture on the pixel scale the detector was trained on (NDEX fod/pixels.py read_picture):
    /// the stored values as they are (no rescale, no MONOCHROME1 inversion, like fod/dcm.py), and 12-bit pictures
    /// (DICOM exports of F-15I .idx files, values = log of the dose) converted with dose = exp((value + 1000) / 480).
    /// </summary>
    internal static class FodPicture
    {
        public const float LogA = 480f;       // fod/pixels.py LOG_A: values per factor e of dose
        public const float LogC0 = -1000f;    // fod/pixels.py LOG_C0

        public sealed record Picture(float[] Pixels, int Width, int Height, bool ConvertedFromLog, int BitsStored);

        /// <param name="timing">Gets "read_decode" (file, decoding, pixels to float) and "f15i_convert" (12-bit only).</param>
        public static Picture Read(string path, FodTiming? timing = null)
        {
            long t0 = FodTiming.Now;
            var file = DicomFile.Open(path, FileReadOption.ReadAll);
            return Read(file.Dataset, timing, t0);
        }

        public static Picture Read(DicomDataset ds, FodTiming? timing = null) => Read(ds, timing, FodTiming.Now);

        static Picture Read(DicomDataset ds, FodTiming? timing, long t0)
        {
            if (ds.InternalTransferSyntax.IsEncapsulated)
                ds = new FellowOakDicom.Imaging.Codec.DicomTranscoder(ds.InternalTransferSyntax, DicomTransferSyntax.ExplicitVRLittleEndian)
                    .Transcode(ds);      // needs a transcoder: the app registers fo-dicom.Codecs (App.ConfigureDicom, R4-L3)
            int rows = ds.GetSingleValue<ushort>(DicomTag.Rows);
            int cols = ds.GetSingleValue<ushort>(DicomTag.Columns);
            int bitsAlloc = ds.GetSingleValue<ushort>(DicomTag.BitsAllocated);
            int bitsStored = ds.GetSingleValueOrDefault<ushort>(DicomTag.BitsStored, (ushort)bitsAlloc);
            int signed = ds.GetSingleValueOrDefault<ushort>(DicomTag.PixelRepresentation, (ushort)0);
            int spp = ds.GetSingleValueOrDefault<ushort>(DicomTag.SamplesPerPixel, (ushort)1);
            if (spp != 1) throw new NotSupportedException("Only single-channel (grey) X-ray pictures can be analysed.");

            var pd = DicomPixelData.Create(ds);
            byte[] raw = pd.GetFrame(0).Data;
            int n = rows * cols;
            var px = new float[n];
            if (bitsAlloc == 16)
            {
                if (raw.Length < 2 * n) throw new InvalidDataException("Pixel data is shorter than rows x columns.");
                if (signed == 1) for (int i = 0; i < n; i++) px[i] = (short)(raw[2 * i] | (raw[2 * i + 1] << 8));
                else for (int i = 0; i < n; i++) px[i] = (ushort)(raw[2 * i] | (raw[2 * i + 1] << 8));
            }
            else if (bitsAlloc == 8)
            {
                if (signed == 1) for (int i = 0; i < n; i++) px[i] = (sbyte)raw[i];
                else for (int i = 0; i < n; i++) px[i] = raw[i];
            }
            else throw new NotSupportedException($"{bitsAlloc}-bit pixels are not supported (8 or 16 only).");

            timing?.Since("read_decode", t0);
            bool log = bitsStored == 12;            // fod/pixels.py is_log_dicom
            long t1 = FodTiming.Now;
            if (log)
                Parallel.For(0, rows, y =>
                {
                    int o = y * cols;
                    for (int x = 0; x < cols; x++) px[o + x] = MathF.Exp((px[o + x] - LogC0) / LogA);
                });
            if (log) timing?.Since("f15i_convert", t1);
            return new Picture(px, cols, rows, log, bitsStored);
        }

        public static bool IsDicomPath(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".dcm" || ext == ".dicom";
        }
    }
}
