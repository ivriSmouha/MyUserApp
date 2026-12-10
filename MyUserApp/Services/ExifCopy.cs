using System.IO;

namespace MyUserApp.Services
{
    /// <summary>
    /// R3-L3: an exported JPEG keeps the photo's EXIF block (capture time, camera), with the orientation set to "upright"
    /// because the exported pixels are already turned (R2-M7). Skia writes no EXIF itself.
    /// </summary>
    public static class ExifCopy
    {
        /// <summary>The JPEG bytes with the source photo's EXIF APP1 inserted after SOI; unchanged when the source has none.</summary>
        public static byte[] WithSourceExif(string sourcePath, ReadOnlySpan<byte> jpeg)
        {
            byte[] output = jpeg.ToArray();
            try
            {
                if (PictureRenderer.IsDicom(sourcePath) || !AppPaths.LocalFileExists(sourcePath)) return output;
                byte[] app1 = FindExifSegment(File.ReadAllBytes(sourcePath));
                if (app1 == null || output.Length < 2 || output[0] != 0xFF || output[1] != 0xD8) return output;
                SetOrientationUpright(app1);
                var result = new byte[output.Length + app1.Length];
                result[0] = 0xFF; result[1] = 0xD8;
                Buffer.BlockCopy(app1, 0, result, 2, app1.Length);
                Buffer.BlockCopy(output, 2, result, 2 + app1.Length, output.Length - 2);
                return result;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"EXIF of {sourcePath} not copied", ex);
                return output;
            }
        }

        /// <summary>The whole APP1 "Exif" segment (marker included) of a JPEG, or null.</summary>
        internal static byte[] FindExifSegment(byte[] src)
        {
            if (src.Length < 4 || src[0] != 0xFF || src[1] != 0xD8) return null;
            int i = 2;
            while (i + 4 <= src.Length && src[i] == 0xFF)
            {
                byte marker = src[i + 1];
                if (marker == 0xDA || marker == 0xD9) break;               // image data starts: no more headers
                int len = (src[i + 2] << 8) | src[i + 3];
                if (len < 2 || i + 2 + len > src.Length) break;
                if (marker == 0xE1 && len >= 8 && src[i + 4] == 'E' && src[i + 5] == 'x' && src[i + 6] == 'i' && src[i + 7] == 'f')
                    return src.AsSpan(i, 2 + len).ToArray();
                i += 2 + len;
            }
            return null;
        }

        /// <summary>Sets tag 0x0112 (Orientation) in IFD0 of an APP1 segment to 1, in place.</summary>
        internal static void SetOrientationUpright(byte[] app1)
        {
            int tiff = 10;                                                  // FF E1 len(2) "Exif\0\0"
            if (app1.Length < tiff + 8) return;
            bool le = app1[tiff] == 'I';
            int U16(int at) => le ? app1[at] | (app1[at + 1] << 8) : (app1[at] << 8) | app1[at + 1];
            int U32(int at) => le ? app1[at] | (app1[at + 1] << 8) | (app1[at + 2] << 16) | (app1[at + 3] << 24)
                                  : (app1[at] << 24) | (app1[at + 1] << 16) | (app1[at + 2] << 8) | app1[at + 3];
            int ifd = tiff + U32(tiff + 4);
            if (ifd + 2 > app1.Length) return;
            int n = U16(ifd);
            for (int k = 0; k < n; k++)
            {
                int e = ifd + 2 + 12 * k;
                if (e + 12 > app1.Length) return;
                if (U16(e) != 0x0112) continue;
                int v = e + 8;                                              // SHORT, count 1: value in the first 2 bytes
                if (le) { app1[v] = 1; app1[v + 1] = 0; } else { app1[v] = 0; app1[v + 1] = 1; }
                return;
            }
        }
    }
}
