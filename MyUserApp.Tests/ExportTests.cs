using FellowOakDicom;
using MyUserApp.DicomAnnotations;
using MyUserApp.Models;
using MyUserApp.Services;
using MyUserApp.ViewModels;
using SkiaSharp;
using System.Windows;
using Xunit;
using Xunit.Abstractions;
using static MyUserApp.Tests.EditorHelpers;
using static MyUserApp.Tests.TestData;

namespace MyUserApp.Tests
{
    /// <summary>
    /// R4-H3, D2, R4-L4, H7, R4-L2, R2-M1, R3-M1, M8, M3, L8, R2-H1, R2-H2, R2-M2: every picture is exported, each to its
    /// own file, into the report's own folder, and the user is told exactly what was and wasn't written.
    /// </summary>
    public class ExportTests
    {
        readonly ITestOutputHelper _out;
        public ExportTests(ITestOutputHelper o) { _out = o; Seams.Reset(); RecycleBin.Override = p => { File.Delete(p); return null; }; }

        static string[] Files(string dir) => Directory.Exists(dir) ? Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(n => n).ToArray() : Array.Empty<string>();

        [SkippableFact]
        public void R4H3_SaveReport_WithDicomImage_ExportsAJpgToo()
        {
            Skip.IfNot(HaveSamples, "FOD_SAMPLES not set");
            Sta.Run(async () =>
            {
                var p = CopySample(PlainSample, "L7.dcm");
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", p);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                Assert.True(await vm.SaveAsync());
                var files = Files(ReportExporter.ReportFolder(r));
                _out.WriteLine(string.Join(", ", files) + " | " + Seams.Boxes.Last().Text.Replace("\n", " | "));
                Assert.Contains("L7.jpg", files);
                Assert.Contains("L7.dcm", files);
                using var jpg = SKBitmap.Decode(Path.Combine(ReportExporter.ReportFolder(r), "L7.jpg"));
                Assert.Equal(DicomFile.Open(p).Dataset.GetSingleValue<ushort>(DicomTag.Columns), jpg.Width);
                Assert.Contains("1 of 1 picture(s) exported", Seams.Boxes.Last().Text);
            }, 120000);
        }

        [SkippableFact]
        public void R4H3_ExportSelected_WithDicomImages_ExportsEveryImage()
        {
            Skip.IfNot(HaveSamples, "FOD_SAMPLES not set");
            Sta.Run(async () =>
            {
                var a = CopySample(PlainSample, "L7.dcm");
                var b = Img.Make(Path.GetDirectoryName(a), "L8.jpg", 500, 600, SKColors.Gray);
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", a, b);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                foreach (var t in vm.ImageThumbnails) t.IsSelectedForExport = true;
                var outDir = Img.NewDir("sel-out");
                Seams.NextFolder = outDir;
                vm.ExportSelectedImagesCommand.Execute(null);
                await Sta.WaitUntil(() => Seams.Boxes.Count > 0, 60000);
                var files = Files(outDir);
                Assert.Contains("L7.jpg", files);
                Assert.Contains("L8.jpg", files);
                Assert.Contains("L7.dcm", files);
            }, 120000);
        }

        [SkippableFact]
        public void R4H3_SingleExport_DicomAsJpg_WritesTheFile()
        {
            Skip.IfNot(HaveSamples, "FOD_SAMPLES not set");
            Sta.Run(async () =>
            {
                var a = CopySample(PlainSample, "L7.dcm");
                var vm = await OpenEditor(Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", a), User("inspector1"), AuthorType.Inspector, 600, 600);
                var dest = Path.Combine(Img.NewDir("single"), "out.jpg");
                Seams.NextSaveFile = dest;
                vm.ExportSingleImageCommand.Execute(vm.ImageThumbnails[0]);
                await Sta.WaitUntil(() => Seams.Boxes.Count > 0, 60000);
                Assert.True(File.Exists(dest));
                Assert.Contains("בהצלחה", Seams.Boxes.Last().Text);
            }, 120000);
        }

        [Fact]
        public void R4L2_SingleExport_UndecodableImage_DoesNotReportSuccess()
        {
            Sta.Run(async () =>
            {
                var bad = Path.Combine(Img.NewDir("h7"), "L7.jpg");
                File.WriteAllBytes(bad, new byte[] { 1, 2, 3, 4, 5 });
                var vm = new ImageEditorViewModel(Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", bad), User("inspector1"), AuthorType.Inspector);
                await vm.InitializeAsync();
                await Task.Delay(200);
                Seams.Boxes.Clear();
                var dest = Path.Combine(Img.NewDir("h7-out"), "out.jpg");
                Seams.NextSaveFile = dest;
                vm.ExportSingleImageCommand.Execute(vm.ImageThumbnails[0]);
                await Sta.WaitUntil(() => Seams.Boxes.Count > 0, 10000);
                _out.WriteLine(Seams.Boxes.Last().Text);
                Assert.False(File.Exists(dest));
                Assert.DoesNotContain("בהצלחה", Seams.Boxes.Last().Text);
                Assert.Contains("damaged", Seams.Boxes.Last().Text);
            });
        }

        [Fact]
        public void H7_Save_OneUndecodableImage_OthersExported_AndListed()
        {
            Sta.Run(async () =>
            {
                var dir = Img.NewDir("h7save");
                var good = Img.Make(dir, "L7.jpg", 300, 300, SKColors.Gray);
                var bad = Path.Combine(dir, "L8.jpg");
                File.WriteAllBytes(bad, new byte[] { 9, 9, 9 });
                var good2 = Img.Make(dir, "L9.jpg", 300, 300, SKColors.Gray);
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", good, bad, good2);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 500, 500);
                Assert.True(await vm.SaveAsync());
                var files = Files(ReportExporter.ReportFolder(r));
                string msg = Seams.Boxes.Last().Text;
                _out.WriteLine(msg);
                Assert.Contains("L7.jpg", files);
                Assert.Contains("L9.jpg", files);
                Assert.DoesNotContain("L8.jpg", files);
                Assert.Contains("2 of 3 picture(s)", msg);
                Assert.Contains("L8.jpg: the picture is damaged", msg);
                Assert.DoesNotContain("?", msg.Split('\n')[0]);         // L8: no question after saving
            });
        }

        [Fact]
        public void R4L4_M8_JpegNames_AreUnique()
        {
            var names = ReportExporter.JpegNames(new[] { @"a\L7.dcm", @"b\L7.jpg", @"c\L8.png", @"d\L7.PNG", @"e\L9.jpg" });
            Assert.Equal("L7_dcm.jpg", names[@"a\L7.dcm"]);
            Assert.Equal("L7_jpg.jpg", names[@"b\L7.jpg"]);
            Assert.Equal("L7_png.jpg", names[@"d\L7.PNG"]);
            Assert.Equal("L8.jpg", names[@"c\L8.png"]);
            Assert.Equal("L9.jpg", names[@"e\L9.jpg"]);
            Assert.Equal(names.Count, names.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }

        [Fact]
        public void R4L4_Writer_ReplacesTheWholeFile()
        {
            var f = Path.Combine(Img.NewDir("trunc"), "x.jpg");
            File.WriteAllBytes(f, new byte[10000]);
            PictureRenderer.WriteFileAtomic(f, new byte[] { 1, 2, 3 });
            Assert.Equal(3, new FileInfo(f).Length);
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(f)));
        }

        [Fact]
        public void M3_ExportedColour_IsTheAuthorColour_EvenWhenSelected()
        {
            var img = Img.Make(Img.NewDir("m3"), "L7.jpg", 400, 400, SKColors.Black);
            var c = new AnnotationModel { Author = AuthorType.AI, CenterX = 0.5, CenterY = 0.5, Radius = 0.25, IsSelected = true };
            using var bmp = PictureRenderer.Load(img);
            using var jpg = PictureRenderer.ComposeJpeg(bmp, new[] { c }, null);
            using var back = SKBitmap.Decode(jpg.ToArray());
            var px = back.GetPixel(300, 200);                       // on the circle's right edge
            _out.WriteLine(px.ToString());
            Assert.True(px.Red > 150 && px.Green < 100, "the selected AI circle was not exported red");
        }

        [Theory]
        [InlineData("..")]
        [InlineData(".")]
        [InlineData("B737 * N1 (L)...")]
        [InlineData("..\\..\\Windows")]
        [InlineData("   ")]
        public void R2H1_ExportFolder_StaysInsideTheExportsFolder(string name)
        {
            var r = Report("B737", "N1", "L", "a", "b");
            r.ProjectName = name;
            string dir = ReportExporter.ReportFolder(r);
            _out.WriteLine(dir);
            Assert.True(AppPaths.IsInside(dir, AppPaths.Exports));
            Assert.Equal(Path.GetFullPath(AppPaths.Exports).TrimEnd('\\'), Path.GetDirectoryName(dir).TrimEnd('\\'), StringComparer.OrdinalIgnoreCase);   // one level below, never the folder itself or above
            Assert.False(Path.GetFileName(dir).EndsWith("."));
        }

        [Fact]
        public void R2H1_DotDotProjectName_SaveDeletesNothingOutsideItsFolder()
        {
            Sta.Run(async () =>
            {
                var sentinel = Path.Combine(AppPaths.DataRoot, "sentinel.txt");
                File.WriteAllText(sentinel, "keep");
                var other = Path.Combine(AppPaths.Exports, "Other report", "keep.jpg");
                Directory.CreateDirectory(Path.GetDirectoryName(other));
                File.WriteAllText(other, "keep");
                var img = Img.Make(Img.NewDir("dotdot"), "L7.jpg", 200, 200, SKColors.Gray);
                var r = Report("F-15", "N1", "L", "inspector1", "verifier1", img);
                r.ProjectName = "..";
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 500, 500);
                Assert.True(await vm.SaveAsync());
                await vm.SaveAsync();
                Assert.True(File.Exists(sentinel));
                Assert.True(File.Exists(other));
                Assert.Contains("L7.jpg", Files(ReportExporter.ReportFolder(r)));
            });
        }

        [Fact]
        public void R2H2_TwoReportsForTheSameAircraftAndSide_KeepBothExports()
        {
            Sta.Run(async () =>
            {
                var a = Img.Make(Img.NewDir("r2h2a"), "L7.jpg", 200, 200, SKColors.Gray);
                var b = Img.Make(Img.NewDir("r2h2b"), "L8.jpg", 200, 200, SKColors.Gray);
                var ra = Report("B737", "N100", "L", "inspector1", "verifier1", a);
                var rb = Report("B737", "n100", "L", "inspector1", "verifier1", b);
                ReportService.Instance.AddReport(ra);
                ReportService.Instance.AddReport(rb);
                var va = await OpenEditor(ra, User("inspector1"), AuthorType.Inspector, 500, 500);
                await va.SaveAsync();
                var vb = await OpenEditor(rb, User("inspector1"), AuthorType.Inspector, 500, 500);
                await vb.SaveAsync();
                Assert.NotEqual(ReportExporter.ReportFolder(ra), ReportExporter.ReportFolder(rb), StringComparer.OrdinalIgnoreCase);
                Assert.Contains("L7.jpg", Files(ReportExporter.ReportFolder(ra)));
                Assert.Contains("L8.jpg", Files(ReportExporter.ReportFolder(rb)));
            });
        }

        [Fact]
        public void R2H2_R3M1_ReSave_KeepsTheUsersOwnFiles_RemovesOnlyStaleExports()
        {
            Sta.Run(async () =>
            {
                var dir = Img.NewDir("resave");
                var a = Img.Make(dir, "L7.jpg", 200, 200, SKColors.Gray);
                var b = Img.Make(dir, "L8.jpg", 200, 200, SKColors.Gray);
                var r = Report("B737", Uniq("N"), "L", "inspector1", "verifier1", a, b);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 500, 500);
                await vm.SaveAsync();
                string folder = ReportExporter.ReportFolder(r);
                File.WriteAllText(Path.Combine(folder, "signed report.pdf"), "the user's own file");
                vm.SelectedImage = vm.ImageThumbnails.Single(t => t.FilePath == b);
                await Task.Delay(200);
                Seams.NextBoxResults.Enqueue(MessageBoxResult.Yes);
                await Priv.CallAsync(vm, "DeleteSelectedImageAsync");
                await vm.SaveAsync();
                var files = Files(folder);
                _out.WriteLine(string.Join(", ", files));
                Assert.Contains("signed report.pdf", files);
                Assert.Contains("L7.jpg", files);
                Assert.DoesNotContain("L8.jpg", files);
                string stem = Path.GetFileName(folder);
                Assert.DoesNotContain(Directory.GetDirectories(AppPaths.Exports).Select(Path.GetFileName),
                                      n => n.StartsWith(stem + ".tmp-") || n.StartsWith(stem + ".old-"));   // no temp/old folders left
            });
        }

        [Fact]
        public void R2M1_R3M1_ExportFileHeldOpen_OthersUpdated_FailureListed_OldFileKept()
        {
            Sta.Run(async () =>
            {
                var dir = Img.NewDir("locked");
                var a = Img.Make(dir, "L7.jpg", 200, 200, SKColors.Gray);
                var b = Img.Make(dir, "L8.jpg", 200, 200, SKColors.Gray);
                var r = Report("B737", Uniq("N"), "L", "inspector1", "verifier1", a, b);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 500, 500);
                await vm.SaveAsync();
                string folder = ReportExporter.ReportFolder(r);
                long before = new FileInfo(Path.Combine(folder, "L7.jpg")).Length;
                vm.ImageThumbnails[1].ToggleStatusCommand.Execute(null);     // something to save
                using (new FileStream(Path.Combine(folder, "L7.jpg"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.True(await vm.SaveAsync());
                }
                string msg = Seams.Boxes.Last().Text;
                _out.WriteLine(msg);
                Assert.Contains("L7.jpg", msg);
                Assert.Contains("open in another program", msg);
                Assert.Equal(before, new FileInfo(Path.Combine(folder, "L7.jpg")).Length);
                Assert.True(File.Exists(Path.Combine(folder, "L8.jpg")));
            });
        }

        [Fact]
        public void R2M2_DeleteImageDuringSave_DoesNotCrash()
        {
            Sta.Run(async () =>
            {
                var dir = Img.NewDir("r2m2");
                var imgs = Enumerable.Range(7, 6).Select(i => Img.Make(dir, $"L{i}.jpg", 2500, 2500, SKColors.Gray)).ToArray();
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", imgs);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 500, 500);
                var save = vm.SaveAsync();
                await Task.Delay(100);
                Seams.NextBoxResults.Enqueue(MessageBoxResult.Yes);
                var del = Priv.CallAsync(vm, "DeleteSelectedImageAsync");
                await save; await del;
                Assert.Equal(5, vm.ImageThumbnails.Count);
            }, 120000);
        }
    }
}
