using ClosedXML.Excel;
using FellowOakDicom;
using MyUserApp.DicomAnnotations;
using MyUserApp.Models;
using MyUserApp.Services;
using MyUserApp.ViewModels;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;
using static MyUserApp.Tests.EditorHelpers;
using static MyUserApp.Tests.TestData;

namespace MyUserApp.Tests
{
    /// <summary>
    /// R4-M3 / M2 (grab area), M1 (drawn radius), M11 (zoom out), M5 (not reviewed) and R4-M6 (circles stored in a DICOM).
    /// The geometry tests are the QA round-4 sandbox tests (EditorTests.cs), now expected to pass.
    /// </summary>
    public class EditorGeometryTests
    {
        readonly ITestOutputHelper _out;
        public EditorGeometryTests(ITestOutputHelper o) { _out = o; Seams.Reset(); }

        [Fact]
        public void R4M3_SelectionReach_IsTheSameAboveAndBesideTheCircle()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("hit"), "L7.jpg", W, H, SKColors.Gray);
                var vm = await OpenEditor(ReportWith(img, Circle(AuthorType.Inspector, 0.5, 0.5, 100)), User("inspector1"), AuthorType.Inspector, 600, 600);
                double Reach(double dirX, double dirY)
                {
                    double lo = 0, hi = 0.5;
                    for (int i = 0; i < 40; i++)
                    {
                        double mid = (lo + hi) / 2;
                        var p = new SKPoint((float)(0.5 + dirX * mid), (float)(0.5 + dirY * mid * W / H));
                        if (Priv.Call(vm, "CheckForAnnotationHit", p) != null) lo = mid; else hi = mid;
                    }
                    return lo * W;
                }
                double horiz = Reach(1, 0), vert = Reach(0, 1);
                float zoom = Priv.Get<float>(vm, "_zoomScale");
                _out.WriteLine($"reach {horiz:0.0} px sideways, {vert:0.0} px below; band {5 / zoom:0.0} px");
                Assert.InRange(vert / horiz, 0.98, 1.02);
                Assert.InRange(horiz, 100, 100 + 5 / zoom + 1);          // still grabbable a few screen pixels outside the line
            });
        }

        [Fact]
        public void R4M3_PressJustBelowACircle_DrawsANewCircle_NotResizeTheOldOne()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("below"), "L7.jpg", W, H, SKColors.Gray);
                var vm = await OpenEditor(ReportWith(img, Circle(AuthorType.Inspector, 0.5, 0.5, 100)), User("inspector1"), AuthorType.Inspector, 600, 600);
                double ry = 0.5 + 115.0 / H;
                Drag(vm, ImageToScreen(vm, 0.5, ry), ImageToScreen(vm, 0.5, ry + 60.0 / H));
                Assert.Equal(2, vm.CurrentAnnotations.Count);
                Assert.Equal(100, vm.CurrentAnnotations[0].Radius * W, 1);
            });
        }

        [Fact]
        public void R4M3_RimStillResizes_FromInsideAndJustOutsideTheLine_CentreMoves()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("rim"), "L7.jpg", W, H, SKColors.Gray);
                var vm = await OpenEditor(ReportWith(img, Circle(AuthorType.Inspector, 0.5, 0.5, 100)), User("inspector1"), AuthorType.Inspector, 600, 600);
                var c = vm.CurrentAnnotations[0];
                Drag(vm, ImageToScreen(vm, 0.5, 0.5 + 99.0 / H), ImageToScreen(vm, 0.5, 0.5 + 150.0 / H));
                Assert.InRange(c.Radius * W, 148, 152);
                float zoom = Priv.Get<float>(vm, "_zoomScale");
                double outside = 150 + 3 / zoom;                         // 3 screen px outside the line
                Drag(vm, ImageToScreen(vm, 0.5 + outside / W, 0.5), ImageToScreen(vm, 0.5 + 200.0 / W, 0.5));
                Assert.InRange(c.Radius * W, 198, 202);
                Drag(vm, ImageToScreen(vm, 0.5, 0.5), ImageToScreen(vm, 0.6, 0.5));
                Assert.Equal(0.6, c.CenterX, 2);
                Assert.InRange(c.Radius * W, 198, 202);
            });
        }

        [Fact]
        public void M1_DrawnCircle_PassesThroughThePointer_InEveryDirection()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("m1"), "L7.jpg", W, H, SKColors.Gray);
                var vm = await OpenEditor(ReportWith(img), User("inspector1"), AuthorType.Inspector, 600, 600);
                Drag(vm, ImageToScreen(vm, 0.3, 0.3), ImageToScreen(vm, 0.3, 0.3 + 100.0 / H));       // down
                Drag(vm, ImageToScreen(vm, 0.7, 0.7), ImageToScreen(vm, 0.7 + 100.0 / W, 0.7));       // right
                Assert.InRange(vm.CurrentAnnotations[0].Radius * W, 98, 102);
                Assert.InRange(vm.CurrentAnnotations[1].Radius * W, 98, 102);
            });
        }

        [Fact]
        public void M11_ZoomOut_NeverEnlarges_EvenWhenThePictureFitsBelow10Percent()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("m11"), "L7.jpg", 3520, 4318, SKColors.Gray);
                var vm = await OpenEditor(ReportWith(img), User("inspector1"), AuthorType.Inspector, 300, 300);
                float fit = Priv.Get<float>(vm, "_zoomScale");
                Assert.True(fit < 0.1f, $"fit {fit}");
                vm.Zoom(0.8f, 150, 150);
                float after = Priv.Get<float>(vm, "_zoomScale");
                Assert.True(after < fit, $"zoom out went from {fit} to {after}");
                for (int i = 0; i < 20; i++) vm.Zoom(0.8f, 150, 150);
                Assert.InRange(Priv.Get<float>(vm, "_zoomScale"), fit * 0.5f - 1e-4f, fit);
                vm.Zoom(1.25f, 150, 150);
                Assert.True(Priv.Get<float>(vm, "_zoomScale") > fit * 0.5f);
            });
        }

        [Fact]
        public void M5_NewPicture_IsNotReviewed_ToggleMarksIt_ExcelLeavesItEmpty()
        {
            var item = new ImageItemModel(@"C:\x\L7.jpg", null);
            Assert.Equal(ImageItemModel.NotReviewed, item.Status);
            item.ToggleStatusCommand.Execute(null);
            Assert.Equal(ImageItemModel.Serviceable, item.Status);
            item.ToggleStatusCommand.Execute(null);
            Assert.Equal(ImageItemModel.Unserviceable, item.Status);
            item.ToggleStatusCommand.Execute(null);
            Assert.Equal(ImageItemModel.Serviceable, item.Status);

            var r = Report("F-15", "4X-1", "L", "a", "b", @"C:\x\L7.dcm", @"C:\x\L8.dcm");
            r.ImageStatuses[@"C:\x\L7.dcm"] = ImageItemModel.NotReviewed;
            r.ImageStatuses[@"C:\x\L8.dcm"] = ImageItemModel.Serviceable;
            using var wb = new XLWorkbook(ExcelReportService.TemplatePath);
            Assert.Empty(ExcelReportService.FillStatuses(wb.Worksheet(1), r));
            Assert.Equal("", wb.Worksheet(1).Cell("I13").GetString());
            Assert.Equal(ImageItemModel.Serviceable, wb.Worksheet(1).Cell("I14").GetString());
        }

        [Fact]
        public void M5_Save_SaysHowManyPicturesAreNotReviewed_WithoutAsking()
        {
            Sta.Run(async () =>
            {
                var dir = Img.NewDir("m5");
                var a = Img.Make(dir, "L7.jpg", 200, 240, SKColors.Gray);
                var b = Img.Make(dir, "L8.jpg", 200, 240, SKColors.Gray);
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", a, b);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector);
                vm.ImageThumbnails[0].ToggleStatusCommand.Execute(null);
                await vm.SaveAsync();
                var box = Assert.Single(Seams.Boxes, x => x.Caption == "Save Complete");
                Assert.Equal(System.Windows.MessageBoxButton.OK, box.Button);
                Assert.Contains("1 picture(s) are still", box.Text);
                ReportService.Instance.DeleteReport(r);
            }, 120000);
        }

        // ------------------------------------------------------------------ R4-M6

        [SkippableFact]
        public void R4M6_EditorShowsTheCirclesStoredInTheDicom_ReadOnly()
        {
            Skip.IfNot(HaveSamples, "FOD_SAMPLES not set");
            Sta.Run(async () =>
            {
                var p = CopySample(CirclesSample, "L7.dcm");
                int inFile = DicomAnnotationLayer.ReadEllipses(DicomFile.Open(p).Dataset).Count;
                Assert.True(inFile > 0);
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", p);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector);
                _out.WriteLine($"stored {inFile}, shown {vm.FileCircleCount}, report circles {vm.CurrentAnnotations.Count}");
                Assert.Equal(inFile, vm.FileCircleCount);
                Assert.Empty(vm.CurrentAnnotations);                   // not the report's circles: not edited, not saved into it
                var e = DicomAnnotationLayer.ReadEllipses(DicomFile.Open(p).Dataset)[0];
                var bmp = Priv.Get<SKBitmap>(vm, "_currentBitmap");
                var hit = Priv.Call(vm, "CheckForAnnotationHit", new SKPoint((float)(e.Cx / bmp.Width), (float)(e.Cy / bmp.Height)));
                Assert.Null(hit);                                       // can't be grabbed
                vm.Dispose();
            }, 120000);
        }

        [SkippableFact]
        public void R4M6_SavingAnAlreadySavedDicom_DoesNotDuplicateTheCircles_StoredBytesKept()
        {
            Skip.IfNot(HaveSamples, "FOD_SAMPLES not set");
            var src = CopySample(CirclesSample, "L7.dcm");
            var once = Path.Combine(Img.NewDir("dup1"), "L7.dcm");
            var twice = Path.Combine(Img.NewDir("dup2"), "L7.dcm");
            var stored = DicomAnnotationLayer.ReadEllipses(DicomFile.Open(src).Dataset);
            var circles = new[] { new ImageEllipse(1000, 1000, 50, 50, 0, "255 0 0") };
            DicomAnnotationLayer.WriteAnnotatedCopy(src, once, circles);
            DicomAnnotationLayer.WriteAnnotatedCopy(once, twice, circles.Select(c => c with { Cx = c.Cx + 0.004 }));
            var after = DicomAnnotationLayer.ReadEllipses(DicomFile.Open(twice).Dataset);
            Assert.Equal(stored.Count + 1, after.Count);
            string srcXml = DicomAnnotationLayer.ReadXml(DicomFile.Open(src).Dataset);
            string twiceXml = DicomAnnotationLayer.ReadXml(DicomFile.Open(twice).Dataset);
            string storedBody = srcXml.Substring(0, srcXml.LastIndexOf("</AnnotationLayer>"));
            Assert.StartsWith(storedBody, twiceXml);                  // the stored elements byte-for-byte, then ours once
            // a circle drawn on top of a stored one is not written again either
            var three = Path.Combine(Img.NewDir("dup3"), "L7.dcm");
            DicomAnnotationLayer.WriteAnnotatedCopy(src, three, new[] { stored[0] with { Color = "255 0 0" } });
            Assert.Equal(stored.Count, DicomAnnotationLayer.ReadEllipses(DicomFile.Open(three).Dataset).Count);
        }
    }
}
