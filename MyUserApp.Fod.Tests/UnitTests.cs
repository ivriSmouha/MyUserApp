using FellowOakDicom;
using MyUserApp.DicomAnnotations;
using FellowOakDicom.IO.Buffer;
using Xunit;

namespace MyUserApp.Fod.Tests
{
    public class PartNameTests
    {
        [Theory]
        [InlineData("L7.dcm", "7L")]
        [InlineData("R11A.dcm", "11AR")]
        [InlineData("L17H", "17HL")]
        [InlineData("r22h.dcm", "22HR")]
        [InlineData("15R_982_BF.dcm", "15R")]
        [InlineData("11AL_212_btf.dcm", "11AL")]
        [InlineData("7L.dcm", "7L")]
        [InlineData("I14L_267_2019.dcm", "18L")]
        [InlineData("I7R_241.dcm", "11AR")]
        [InlineData("I3L_212.dcm", "9L")]
        public void MapsToNdexPart(string name, string part) => Assert.Equal(part, FodPartNames.FromFileName(name).Part);

        [Theory]
        [InlineData("20250119_092937.dcm")]
        [InlineData("I21L_241.dcm")]
        [InlineData("picture.dcm")]
        public void UnknownPart(string name) => Assert.Null(FodPartNames.FromFileName(name).Part);

        [Fact]
        public void ValidatedPartsComeFromDeployJson()
        {
            var s = TestData.Detector.Settings;
            Assert.True(s.IsValidated("7L"));
            Assert.True(s.IsValidated("11AR"));
            Assert.False(s.IsValidated("23L"));
            Assert.Equal(48, s.ValidatedParts.Count);
            Assert.Equal(0.175, s.Threshold);
            Assert.Equal(6, s.MergeMm);
        }
    }

    public class PreprocessingTests
    {
        [Fact]
        public void KernelSizesLikeOpenCv()
        {
            Assert.Equal(481, FodPreprocessing.GaussianKernel(60).Length);
            Assert.Equal(97, FodPreprocessing.GaussianKernel(12).Length);
            Assert.Equal(1.0, FodPreprocessing.GaussianKernel(12).Sum(v => (double)v), 5);
        }

        [Theory]
        [InlineData(-1, 5, 1)]
        [InlineData(-2, 5, 2)]
        [InlineData(5, 5, 3)]
        [InlineData(6, 5, 2)]
        [InlineData(2, 5, 2)]
        public void Reflect101(int i, int n, int want) => Assert.Equal(want, FodPreprocessing.Reflect101(i, n));

        [Fact]
        public void HalfSizeIsBlockMean()
        {
            var img = new float[] { 1, 3, 5, 7, 2, 4, 6, 8 };     // 4 x 2
            var h = FodPreprocessing.HalfSizeArea(img, 4, 2, out int w2, out int h2);
            Assert.Equal((2, 1), (w2, h2));
            Assert.Equal(new[] { 2.5f, 6.5f }, h);
        }

        [Fact]
        public void PeaksMergeAndRadius()
        {
            int w = 200, h = 200;
            var heat = new float[w * h];
            void Blob(int cx, int cy, float a, double s)
            {
                for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
                    heat[y * w + x] = Math.Max(heat[y * w + x], (float)(a * Math.Exp(-((x - cx) * (x - cx) + (y - cy) * (y - cy)) / (2 * s * s))));
            }
            Blob(50, 50, 0.9f, 3); Blob(65, 50, 0.5f, 3); Blob(150, 150, 0.3f, 3);
            var dets = FodPeaks.Detect(heat, w, h, 0.175, 60);
            // (65,50) lies 30 full-size px from the best alarm (< 60 = 6 mm): merged
            Assert.Equal(2, dets.Count);
            Assert.Equal((100.0, 100.0, 0.9), (dets[0].X, dets[0].Y, dets[0].Score));
            Assert.Equal((300.0, 300.0, 0.3), (dets[1].X, dets[1].Y, dets[1].Score));
            Assert.True(dets[0].R >= 20);
        }
    }

    /// <summary>The annotation layer on a synthetic DICOM (no X-ray files needed).</summary>
    public class AnnotationLayerTests
    {
        // the real (0033,1070) value of a FOD DICOM (7L, two inspector circles), byte for byte
        const string RealLayer = "<?xml version='1.0' encoding='ISO-8859-1'?><AnnotationLayer version=\"1.0\"><EllipseAnnotation><Color>0 255 0</Color><Linestyle>0</Linestyle><Thickness>2.00</Thickness><Rotation>-0.00</Rotation><Lock>0</Lock><Radii>-145.94 -98.43</Radii><Style>1</Style><AlphaChannel>1.00</AlphaChannel><Point>1486.78 2976.95</Point></EllipseAnnotation><EllipseAnnotation><Color>0 255 0</Color><Linestyle>0</Linestyle><Thickness>2.00</Thickness><Rotation>-0.00</Rotation><Lock>0</Lock><Radii>-84.85 -61.09</Radii><Style>1</Style><AlphaChannel>1.00</AlphaChannel><Point>1541.09 4188.61</Point></EllipseAnnotation></AnnotationLayer> ";

        internal static DicomDataset Synthetic(int rows, int cols, string? layer, bool withCreator = true)
        {
            var ds = new DicomDataset(DicomTransferSyntax.ExplicitVRLittleEndian)
            {
                { DicomTag.SOPClassUID, DicomUID.ComputedRadiographyImageStorage },
                { DicomTag.SOPInstanceUID, DicomUIDGenerator.GenerateDerivedFromUUID() },
                { DicomTag.Rows, (ushort)rows }, { DicomTag.Columns, (ushort)cols },
                { DicomTag.BitsAllocated, (ushort)16 }, { DicomTag.BitsStored, (ushort)16 }, { DicomTag.HighBit, (ushort)15 },
                { DicomTag.PixelRepresentation, (ushort)0 }, { DicomTag.SamplesPerPixel, (ushort)1 },
                { DicomTag.PhotometricInterpretation, "MONOCHROME1" },
            };
            var px = new byte[rows * cols * 2];
            new Random(1).NextBytes(px);
            ds.Add(new DicomOtherWord(DicomTag.PixelData, new MemoryByteBuffer(px)));
            if (withCreator) ds.Add(new DicomLongString(new DicomTag(0x0033, 0x0010), "CSH_NDT"));
            if (layer != null) ds.Add(new DicomOtherByte(new DicomTag(0x0033, 0x1070), new MemoryByteBuffer(System.Text.Encoding.Latin1.GetBytes(layer))));
            return ds;
        }

        [Fact]
        public void ElementLayoutMatchesTheVendorFiles()
        {
            // the first real element, rebuilt from its values (rows 4318, centre y from the top 1340.05)
            string xml = DicomAnnotationLayer.EllipseXml(new ImageEllipse(1486.78, 4318 - 1 - 2976.95, -145.94, -98.43, -0.0), 4318);
            int s = RealLayer.IndexOf("<EllipseAnnotation>"), e = RealLayer.IndexOf("</EllipseAnnotation>") + "</EllipseAnnotation>".Length;
            Assert.Equal(RealLayer.Substring(s, e - s), xml);
        }

        [Fact]
        public void ReadsTheRealLayerLikeNdex()
        {
            var ell = DicomAnnotationLayer.ParseEllipses(RealLayer, 4318);
            Assert.Equal(2, ell.Count);
            // NDEX fod/annotations.py: cx 1486.78, cy 1340.05, rx 145.94, ry 98.43
            Assert.Equal(1486.78, ell[0].Cx, 6);
            Assert.Equal(1340.05, ell[0].Cy, 6);
            Assert.Equal(145.94, ell[0].Rx, 6);
            Assert.Equal(98.43, ell[0].Ry, 6);
            Assert.Equal(128.39, ell[1].Cy, 6);
        }

        [Fact]
        public void AddsCirclesAndKeepsTheExistingOnes()
        {
            var ds = Synthetic(4318, 3520, RealLayer);
            var px = ds.GetValues<byte>(DicomTag.PixelData).ToArray();
            var warn = DicomAnnotationLayer.AddEllipses(ds, new[]
            {
                new ImageEllipse(1486.0, 1336.0, 283.44, 283.44, 0, "255 0 0"),
                new ImageEllipse(10.5, 0.0, 36, 36, 0, "255 0 0"),
            });
            Assert.Null(warn);
            var ell = DicomAnnotationLayer.ReadEllipses(ds);
            Assert.Equal(4, ell.Count);
            Assert.Equal(1340.05, ell[1 - 1].Cy, 6);                  // inspector circle kept
            Assert.Equal((1486.0, 1336.0, 283.44), (ell[2].Cx, ell[2].Cy, ell[2].Rx));
            Assert.Equal((10.5, 0.0), (ell[3].Cx, ell[3].Cy));
            string xml = DicomAnnotationLayer.ReadXml(ds)!;
            Assert.StartsWith(RealLayer.TrimEnd().Replace("</AnnotationLayer>", ""), xml);
            Assert.Contains("<Point>1486.00 2981.00</Point>", xml);      // y from the bottom: 4318 - 1 - 1336
            Assert.Contains("<Point>10.50 4317.00</Point>", xml);
            Assert.Contains("<Radii>283.44 283.44</Radii>", xml);
            Assert.Equal(0, ds.GetValues<byte>(new DicomTag(0x0033, 0x1070, "CSH_NDT")).Length % 2);
            Assert.Equal(px, ds.GetValues<byte>(DicomTag.PixelData).ToArray());
            Assert.Equal("CSH_NDT", ds.GetString(new DicomTag(0x0033, 0x0010)));
        }

        [Fact]
        public void CreatesTheLayerWhenTheFileHasNone()
        {
            var ds = Synthetic(100, 80, null, withCreator: false);
            Assert.Null(DicomAnnotationLayer.AddEllipses(ds, new[] { new ImageEllipse(40, 30, 5, 5) }));
            Assert.Equal("CSH_NDT", ds.GetString(new DicomTag(0x0033, 0x0010)));
            string xml = DicomAnnotationLayer.ReadXml(ds)!;
            Assert.StartsWith(DicomAnnotationLayer.Header + "<AnnotationLayer version=\"1.0\"><EllipseAnnotation>", xml);
            Assert.EndsWith("</EllipseAnnotation></AnnotationLayer>", xml);
            Assert.Contains("<Point>40.00 69.00</Point>", xml);
        }

        [Fact]
        public void EmptyLayerOfTheVendorFiles()
        {
            var ds = Synthetic(100, 80, DicomAnnotationLayer.EmptyLayer);
            DicomAnnotationLayer.AddEllipses(ds, new[] { new ImageEllipse(1, 2, 3, 3) });
            Assert.Equal(DicomAnnotationLayer.Header + "<AnnotationLayer version=\"1.0\">" +
                         DicomAnnotationLayer.EllipseXml(new ImageEllipse(1, 2, 3, 3), 100) + "</AnnotationLayer>",
                         DicomAnnotationLayer.ReadXml(ds));
        }

        [Fact]
        public void FileRoundTrip()
        {
            string dir = TestData.TempDir();
            string src = Path.Combine(dir, "L7.dcm"), dst = Path.Combine(dir, "L7_out.dcm");
            new DicomFile(Synthetic(300, 200, DicomAnnotationLayer.EmptyLayer)).Save(src);
            byte[] before = File.ReadAllBytes(src);
            DicomAnnotationLayer.WriteAnnotatedCopy(src, dst, (w, h) => new[] { new ImageEllipse(w / 2.0, h / 4.0, 12.5, 12.5, 0, "255 0 0") });
            Assert.Equal(before, File.ReadAllBytes(src));                // the source is never touched
            var back = DicomFile.Open(dst).Dataset;
            var e = Assert.Single(DicomAnnotationLayer.ReadEllipses(back));
            Assert.Equal((100.0, 75.0, 12.5, "255 0 0"), (e.Cx, e.Cy, e.Rx, e.Color));
            Assert.Throws<ArgumentException>(() => DicomAnnotationLayer.WriteAnnotatedCopy(src, src, Array.Empty<ImageEllipse>()));
        }
    }
}
