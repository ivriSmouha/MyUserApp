using MyUserApp.Models;
using MyUserApp.Services;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace MyUserApp.Tests
{
    /// <summary>R2-M7 (EXIF orientation, with the automatic move of earlier circles) and R2-M8 (memory of large pictures).</summary>
    public class PictureTests
    {
        readonly ITestOutputHelper _out;
        public PictureTests(ITestOutputHelper o) { _out = o; Seams.Reset(); }

        /// <summary>A 200 x 100 JPEG, left half red, right half blue, with an EXIF orientation tag.</summary>
        static string SidewaysPhoto(string dir, ushort orientation)
        {
            using var bmp = new SKBitmap(200, 100);
            using (var c = new SKCanvas(bmp))
            {
                c.Clear(SKColors.Blue);
                using var p = new SKPaint { Color = SKColors.Red };
                c.DrawRect(0, 0, 100, 100, p);
            }
            byte[] jpg = bmp.Encode(SKEncodedImageFormat.Jpeg, 95).ToArray();
            // APP1 "Exif": little-endian TIFF, one IFD entry 0x0112 (Orientation) SHORT 1 = orientation
            var tiff = new List<byte> { (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0,
                                        (byte)orientation, 0, 0, 0, 0, 0, 0, 0 };
            var app1 = new List<byte> { (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0 };
            app1.AddRange(tiff);
            int len = app1.Count + 2;
            var bytes = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1, (byte)(len >> 8), (byte)len };
            bytes.AddRange(app1);
            bytes.AddRange(jpg.Skip(2));
            string path = Path.Combine(dir, $"L7-o{orientation}.jpg");
            File.WriteAllBytes(path, bytes.ToArray());
            return path;
        }

        [Fact]
        public void R2M7_SidewaysPhoto_IsShownAndExportedUpright()
        {
            var path = SidewaysPhoto(Img.NewDir("exif"), 6);             // 6 = turn 90° clockwise to view
            Assert.Equal(SKEncodedOrigin.RightTop, PictureRenderer.ReadOrigin(path));
            using var bmp = PictureRenderer.Load(path);
            Assert.Equal((100, 200), (bmp.Width, bmp.Height));
            Assert.True(Img.Near(bmp.GetPixel(50, 30), SKColors.Red));     // the left half is now on top
            Assert.True(Img.Near(bmp.GetPixel(50, 170), SKColors.Blue));
            var thumb = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(ThumbnailLoader.Load(path));
            Assert.True(thumb.PixelHeight > thumb.PixelWidth);              // the thumbnail too
        }

        [Theory]
        [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(8)]
        public void R2M7_EarlierCircles_MoveWithThePhoto_Once(ushort orientation)
        {
            var path = SidewaysPhoto(Img.NewDir("exifm"), orientation);
            // a circle drawn by an earlier version on the raw photo, around the point (30, 20) px, radius 10 px
            var r = TestData.Report("F-15", TestData.Uniq("T"), "L", "a", "b", path);
            var circle = new AnnotationModel { CenterX = 30 / 200.0, CenterY = 20 / 100.0, Radius = 10 / 200.0, Author = AuthorType.AI,
                                               AiOriginal = new AiPosition(30 / 200.0, 20 / 100.0, 10 / 200.0) };
            r.AnnotationsByImage[path] = new() { circle };
            // where that raw pixel is on the upright photo: turn a marker with the same code the loader uses
            using var raw = new SKBitmap(200, 100);
            using (var c = new SKCanvas(raw)) { c.Clear(SKColors.Black); c.DrawPoint(30, 20, SKColors.White); }
            using var up = PictureRenderer.Upright(raw.Copy(), PictureRenderer.ReadOrigin(path));
            var white = Enumerable.Range(0, up.Width * up.Height).Select(i => (X: i % up.Width, Y: i / up.Width))
                                  .First(p => up.GetPixel(p.X, p.Y).Red > 128);

            ReportService.TurnCirclesUpright(r);
            _out.WriteLine($"o{orientation}: marker at {white}, circle at ({circle.CenterX * up.Width:0.0}, {circle.CenterY * up.Height:0.0}) r {circle.Radius * up.Width:0.0}");
            Assert.InRange(circle.CenterX * up.Width, white.X - 1, white.X + 1.5);
            Assert.InRange(circle.CenterY * up.Height, white.Y - 1, white.Y + 1.5);
            Assert.Equal(10, circle.Radius * up.Width, 3);                // same size in pixels
            Assert.Equal(circle.CenterX, circle.AiOriginal.CenterX, 6);
            Assert.Equal(1, r.PictureOrientation);
            var once = (circle.CenterX, circle.CenterY, circle.Radius);
            ReportService.TurnCirclesUpright(r);                          // never twice
            Assert.Equal(once, (circle.CenterX, circle.CenterY, circle.Radius));
        }

        [Fact]
        public void R2M7_NewReports_AreMarkedUpright_SoTheirCirclesNeverMove()
        {
            var r = TestData.Report("F-15", TestData.Uniq("T"), "L", "a", "b");
            Assert.Equal(0, r.PictureOrientation);
            ReportService.Instance.AddReport(r);
            Assert.Equal(1, r.PictureOrientation);
            ReportService.Instance.DeleteReport(r);
        }

        [SkippableFact]
        public void R2M8_GreyDicom_IsHeldAt8Bits_FullSize()
        {
            Skip.IfNot(TestData.HaveSamples, "FOD_SAMPLES not set");
            using var bmp = PictureRenderer.Load(Path.Combine(TestData.Samples, TestData.PlainSample));
            _out.WriteLine($"{bmp.Width} x {bmp.Height} {bmp.ColorType}: {bmp.ByteCount / 1e6:0.0} MB");
            Assert.Equal(SKColorType.Gray8, bmp.ColorType);
            Assert.True(bmp.Width >= 3000);                                 // not scaled: the detail is what is inspected
            Assert.InRange(bmp.ByteCount, bmp.Width * bmp.Height, bmp.Width * bmp.Height + bmp.Height * 4);
        }

        [Fact]
        public void R2M8_HugePhoto_IsScaledForTheEditorOnly()
        {
            var path = Img.Make(Img.NewDir("huge"), "L7.jpg", 7000, 300, SKColors.Gray);
            using (var editor = PictureRenderer.Load(path, out _, PictureRenderer.EditorMaxPhotoSide))
                Assert.Equal(PictureRenderer.EditorMaxPhotoSide, editor.Width);
            using var full = PictureRenderer.Load(path);                    // exports
            Assert.Equal(7000, full.Width);
        }
    }
}
