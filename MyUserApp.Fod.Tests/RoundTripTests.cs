using System.Diagnostics;
using System.Text.Json;
using FellowOakDicom;
using MyUserApp.DicomAnnotations;
using Xunit;
using Xunit.Abstractions;

namespace MyUserApp.Fod.Tests
{
    /// <summary>
    /// Save -> read back on real FOD DICOMs (copies in FOD_SAMPLES): the written file keeps every element and the
    /// pixel data byte for byte, and NDEX's own reader (fod/annotations.py, imported read-only) finds the circles.
    /// </summary>
    public class RoundTripTests
    {
        private readonly ITestOutputHelper _out;
        public RoundTripTests(ITestOutputHelper output) => _out = output;

        public static IEnumerable<object[]> Samples()
        {
            var d = TestData.Samples;
            if (d == null) { yield return new object[] { "" }; yield break; }
            foreach (var f in Directory.GetFiles(d, "*.dcm").OrderBy(f => f)) yield return new object[] { Path.GetFileName(f) };
        }

        [SkippableTheory]
        [MemberData(nameof(Samples))]
        public void SaveAndReadBack(string name)
        {
            Skip.If(TestData.Samples == null || name == "", "Set FOD_SAMPLES to run the round-trip test on real files.");
            string src = Path.Combine(TestData.Samples!, name);
            string dst = Path.Combine(TestData.TempDir(), name);
            var srcDs = DicomFile.Open(src, FileReadOption.ReadAll).Dataset;
            var before = DicomAnnotationLayer.ReadEllipses(srcDs);
            int rows = srcDs.GetSingleValue<ushort>(DicomTag.Rows), cols = srcDs.GetSingleValue<ushort>(DicomTag.Columns);

            // what the app writes for an AI alarm, an inspector circle and one at the picture corner
            var add = new List<ImageEllipse>
            {
                new(1486, 1336, 283.44, 283.44, 0, "255 0 0"),
                new(1200.25, 2500.75, 150, 150, 0, "0 255 0"),
                new(0, rows - 1, 20, 20, 0, "255 255 0"),
            };
            byte[] srcBytes = File.ReadAllBytes(src);
            DicomAnnotationLayer.WriteAnnotatedCopy(src, dst, add);
            Assert.Equal(srcBytes, File.ReadAllBytes(src));

            var dstDs = DicomFile.Open(dst, FileReadOption.ReadAll).Dataset;
            // 1. every element but (0033,1070) unchanged, pixel data byte for byte
            var tag1070 = new DicomTag(0x0033, 0x1070);
            int compared = 0;
            foreach (var el in srcDs)
            {
                if (el.Tag.Group == tag1070.Group && el.Tag.Element == tag1070.Element) continue;
                Assert.True(dstDs.Contains(el.Tag), $"{el.Tag} lost");
                var a = srcDs.GetDicomItem<DicomItem>(el.Tag);
                var b = dstDs.GetDicomItem<DicomItem>(el.Tag);
                Assert.Equal(a.ValueRepresentation, b.ValueRepresentation);
                if (a is DicomElement ea && b is DicomElement eb)
                    Assert.True(ea.Buffer.Data.AsSpan().SequenceEqual(eb.Buffer.Data), $"{el.Tag} changed");
                compared++;
            }
            Assert.Equal(srcDs.Count(), dstDs.Count());
            var p0 = FodPicture.Read(srcDs).Pixels; var p1 = FodPicture.Read(dstDs).Pixels;
            Assert.Equal(p0, p1);

            // 2. our reader: old circles first, then ours
            var after = DicomAnnotationLayer.ReadEllipses(dstDs);
            Assert.Equal(before.Count + add.Count, after.Count);
            for (int i = 0; i < add.Count; i++)
            {
                var e = after[before.Count + i];
                Assert.Equal(add[i].Cx, e.Cx, 2); Assert.Equal(add[i].Cy, e.Cy, 2); Assert.Equal(add[i].Rx, e.Rx, 2);
            }
            _out.WriteLine($"{name}: {compared} elements identical, {before.Count} existing + {add.Count} new circles");

            // 3. NDEX's reader (read-only import of fod/annotations.py)
            if (TestData.Ndex == null) { _out.WriteLine("NDEX_ROOT not set: NDEX read-back skipped"); return; }
            var (ndex, pixelsSame, headerSame) = ReadWithNdex(dst, src);
            Assert.True(pixelsSame, "NDEX fod/dcm.py reads different pixels from the saved file");
            Assert.True(headerSame, "NDEX fod/dcm.py reads a different header from the saved file");
            Assert.Equal(after.Count, ndex.Count);
            for (int i = 0; i < after.Count; i++)
            {
                Assert.Equal(after[i].Cx, ndex[i].cx, 6);
                Assert.Equal(after[i].Cy, ndex[i].cy, 6);
                Assert.Equal(after[i].Rx, ndex[i].rx, 6);
                Assert.Equal(after[i].Ry, ndex[i].ry, 6);
            }
            for (int i = 0; i < add.Count; i++)
            {
                var n = ndex[before.Count + i];
                Assert.True(Math.Abs(add[i].Cx - n.cx) <= 0.005 && Math.Abs(add[i].Cy - n.cy) <= 0.005 && Math.Abs(add[i].Rx - n.rx) <= 0.005,
                            $"NDEX reads ({n.cx}, {n.cy}, r {n.rx}) for ({add[i].Cx}, {add[i].Cy}, r {add[i].Rx})");
                Assert.Equal(add[i].Color, n.color);
            }
            _out.WriteLine($"  NDEX fod/annotations.py reads the same {ndex.Count} circles (y flipped back to the top); NDEX fod/dcm.py reads the same pixels and header");
        }

        sealed record NdexEllipse(double cx, double cy, double rx, double ry, double rotation, string color);

        /// <summary>
        /// NDEX's own readers on the saved file: the circles (fod/annotations.py), and the pixels and every header value
        /// (fod/dcm.py, the reader predict_fod.py uses; it stops at undefined-length sequences) against the source.
        /// </summary>
        static (List<NdexEllipse> Ellipses, bool PixelsSame, bool HeaderSame) ReadWithNdex(string dcm, string source)
        {
            string code = string.Join(Environment.NewLine,
                "import sys, json",
                "sys.dont_write_bytecode = True; sys.path.insert(0, sys.argv[1])",
                "import numpy as np",
                "from fod.annotations import read_annotations",
                "from fod.dcm import read_dicom",
                "a = [dict(cx=e['cx'], cy=e['cy'], rx=e['rx'], ry=e['ry'], rotation=e['rotation'], color=e['color']) for e in read_annotations(sys.argv[2])]",
                "i1, m1 = read_dicom(sys.argv[2]); i0, m0 = read_dicom(sys.argv[3])",
                // the writer's identity in the file meta (Implementation Class UID / Version Name) changes, by DICOM rule
                "skip = {'pixel_offset', (2, 0x12), (2, 0x13)}",
                "same_hdr = {k: v for k, v in m0.items() if k not in skip} == {k: v for k, v in m1.items() if k not in skip}",
                "print(json.dumps(dict(ellipses=a, pixels=bool(np.array_equal(i0, i1)), header=bool(same_hdr))))");
            var psi = new ProcessStartInfo(TestData.Python) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add("-B"); psi.ArgumentList.Add("-W"); psi.ArgumentList.Add("ignore"); psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(code);
            psi.ArgumentList.Add(TestData.Ndex!); psi.ArgumentList.Add(dcm); psi.ArgumentList.Add(source);
            using var p = Process.Start(psi)!;
            string stdout = p.StandardOutput.ReadToEnd(), stderr = p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, "NDEX reader failed: " + stderr);
            var r = JsonSerializer.Deserialize<NdexResult>(stdout.Trim().Split(Environment.NewLine).Last().Trim())!;
            return (r.ellipses, r.pixels, r.header);
        }

        sealed record NdexResult(List<NdexEllipse> ellipses, bool pixels, bool header);
    }
}
