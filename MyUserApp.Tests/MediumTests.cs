using ClosedXML.Excel;
using FellowOakDicom.Imaging.Codec;
using MyUserApp.Models;
using MyUserApp.Services;
using MyUserApp.ViewModels;
using SkiaSharp;
using System.Windows.Media.Imaging;
using Xunit;
using Xunit.Abstractions;

namespace MyUserApp.Tests
{
    /// <summary>
    /// Report Entry (M9, R2-M9, R2-L3, R2-L6, R3-L1), Excel/PDF (M12, M13, D1), safety and start-up (M15, M16, M17-adjacent
    /// R4-L3, R2-M4, R3-M2) and thumbnails (R4-M5).
    /// </summary>
    public class MediumTests : IDisposable
    {
        readonly ITestOutputHelper _out;
        public MediumTests(ITestOutputHelper o) { _out = o; Seams.Reset(); }

        public void Dispose()
        {
            DiskSpace.FreeBytesOverride = null;
            ExcelReportService.ExcelInstalledOverride = null;
            Seams.Reset();
        }

        static ReportEntryViewModel Entry(params string[] pictures)
        {
            var vm = new ReportEntryViewModel(new UserModel { Username = "inspector1" })
            {
                SelectedAircraftType = "F-15",
                SelectedTailNumber = TestData.Uniq("T"),
                SelectedAircraftSide = "L",
            };
            foreach (var p in pictures) vm.SelectedImagePaths.Add(p);
            return vm;
        }

        static InspectionReportModel Submit(ReportEntryViewModel vm)
        {
            InspectionReportModel made = null;
            vm.OnReportSubmitted += r => made = r;
            vm.SubmitReportCommand.Execute(null);
            return made;
        }

        // ------------------------------------------------------------------ Report Entry

        [Fact]
        public void M9_TwoPicturesWithTheSameName_BothKept()
        {
            Sta.Run(() =>
            {
                var a = Img.Make(Img.NewDir("m9a"), "L7.jpg", 40, 40, SKColors.Red);
                var b = Img.Make(Img.NewDir("m9b"), "L7.jpg", 40, 40, SKColors.Blue);
                var r = Submit(Entry(a, b, a));                 // the same file twice counts once
                Assert.NotNull(r);
                Assert.Equal(2, r.ImagePaths.Count);
                Assert.Equal(new[] { "L7.jpg", "L7 (2).jpg" }, r.ImagePaths.Select(Path.GetFileName));
                Assert.True(Img.Near(Img.Pixel(r.ImagePaths[1], 5, 5), SKColors.Blue));
                Assert.Equal(r.ReportId.ToString(), Path.GetFileName(Path.GetDirectoryName(r.ImagePaths[0])));
                Assert.Equal(InspectionReportModel.BuildProjectName("F-15", r.TailNumber, "L"), r.ProjectName);
                ReportService.Instance.DeleteReport(r);
            });
        }

        [Fact]
        public void R2M9_PlaceholderAndAdmins_AreNotOfferedAsAssignees()
        {
            Sta.Run(() =>
            {
                var vm = Entry();
                Assert.DoesNotContain(UserService.DeletedUserUsername, vm.Usernames);
                foreach (var admin in UserService.Instance.Users.Where(u => u.IsAdmin)) Assert.DoesNotContain(admin.Username, vm.Usernames);
            });
        }

        [Fact]
        public void R2L3_NoPictureCouldBeCopied_NoEmptyReport_FolderRemoved()
        {
            Sta.Run(() =>
            {
                int before = ReportService.Instance.GetAllReports().Count;
                int folders = Directory.Exists(AppPaths.ReportImages) ? Directory.GetDirectories(AppPaths.ReportImages).Length : 0;
                var gone = Path.Combine(Img.NewDir("r2l3"), "missing.jpg");
                var r = Submit(Entry(gone));
                Assert.Null(r);
                Assert.Equal(before, ReportService.Instance.GetAllReports().Count);
                Assert.Equal(folders, Directory.Exists(AppPaths.ReportImages) ? Directory.GetDirectories(AppPaths.ReportImages).Length : 0);
                Assert.Contains(Seams.Boxes, b => b.Caption == "Report not created" && b.Text.Contains("missing.jpg"));
            });
        }

        [Fact]
        public void R2L3_SomePicturesFail_ReportCreated_WithOneListOfTheFailures()
        {
            Sta.Run(() =>
            {
                var ok = Img.Make(Img.NewDir("r2l3b"), "L8.jpg", 40, 40, SKColors.Red);
                var gone = Path.Combine(Img.NewDir("r2l3c"), "L9.jpg");
                var r = Submit(Entry(ok, gone));
                Assert.NotNull(r);
                Assert.Single(r.ImagePaths);
                var box = Assert.Single(Seams.Boxes, b => b.Caption == "Pictures not added");
                Assert.Contains("L9.jpg", box.Text);
                ReportService.Instance.DeleteReport(r);
            });
        }

        [Fact]
        public void R2L6_SecondSubmitWhileOneRuns_DoesNothing()
        {
            Sta.Run(() =>
            {
                var vm = Entry(Img.Make(Img.NewDir("r2l6"), "L7.jpg", 40, 40, SKColors.Red));
                int before = ReportService.Instance.GetAllReports().Count;
                Priv.Set(vm, "_submitting", true);
                vm.SubmitReportCommand.Execute(null);
                Assert.Equal(before, ReportService.Instance.GetAllReports().Count);
                Priv.Set(vm, "_submitting", false);
                var r = Submit(vm);
                Assert.Equal(before + 1, ReportService.Instance.GetAllReports().Count);
                ReportService.Instance.DeleteReport(r);
            });
        }

        [Fact]
        public void R3L1_ReportCannotBeSaved_CopiedPicturesRemoved_ReportNotKept()
        {
            Sta.Run(() =>
            {
                Priv.Call(ReportService.Instance, "SaveReports");
                File.SetAttributes(AppPaths.Reports, FileAttributes.ReadOnly);
                try
                {
                    int before = ReportService.Instance.GetAllReports().Count;
                    int folders = Directory.Exists(AppPaths.ReportImages) ? Directory.GetDirectories(AppPaths.ReportImages).Length : 0;
                    var r = Submit(Entry(Img.Make(Img.NewDir("r3l1"), "L7.jpg", 40, 40, SKColors.Red)));
                    Assert.Null(r);
                    Assert.Equal(before, ReportService.Instance.GetAllReports().Count);
                    Assert.Equal(folders, Directory.GetDirectories(AppPaths.ReportImages).Length);
                    Assert.Contains(Seams.Boxes, b => b.Caption.Contains("not saved"));
                }
                finally { File.SetAttributes(AppPaths.Reports, FileAttributes.Normal); }
            });
        }

        // ------------------------------------------------------------------ Excel / PDF

        static InspectionReportModel Side(string side, params (string Name, string Status)[] pics)
        {
            var r = TestData.Report("F-15", "4X-123", side, "inspector1", "verifier1", pics.Select(p => $@"C:\x\{p.Name}.dcm").ToArray());
            r.Reason = "לפני הרצה";
            foreach (var p in pics) r.ImageStatuses[$@"C:\x\{p.Name}.dcm"] = p.Status;
            return r;
        }

        [Fact]
        public void M12_OneMap_CaseIgnored_HeaderFilled_UnmappedListed()
        {
            Assert.Equal(44, ExcelReportService.CellMap.Count);       // 22 places per side
            Assert.Equal("I13", ExcelReportService.CellMap["l7"]);
            Assert.Equal("D18", ExcelReportService.CellMap["R11A"]);
            Assert.Equal("I34", ExcelReportService.CellMap["L22"]);
            var left = Side("L", ("l7", "שמיש"), ("L11a", "גו\"ז"), ("Extra", "שמיש"));
            var right = Side("R", ("R22", "שמיש"));
            var (xlsx, unmapped) = ExcelReportService.BuildCombined(left, right);
            try
            {
                Assert.Equal(new[] { "Extra.dcm" }, unmapped);
                using var wb = new XLWorkbook(xlsx);
                var ws = wb.Worksheet(1);
                Assert.Equal("שמיש", ws.Cell("I13").GetString());
                Assert.Equal("גו\"ז", ws.Cell("I18").GetString());
                Assert.Equal("שמיש", ws.Cell("D34").GetString());
                Assert.EndsWith("\n4X-123", ws.Cell("C9").GetString());
                Assert.EndsWith("\nלפני הרצה", ws.Cell("I9").GetString());
                Assert.StartsWith("בז/רעם", ws.Cell("C9").GetString());          // the label stays
            }
            finally { File.Delete(xlsx); }
        }

        [Fact]
        public void M13_WithoutExcel_ThePdfIsMadeDirectly_TempFileRemoved()
        {
            Sta.Run(async () =>
            {
                ExcelReportService.ExcelInstalledOverride = () => false;
                var hub = new ProjectHubViewModel(new UserModel { Username = "admin", IsAdmin = true });
                var folder = new ProjectHubViewModel.AircraftFolder { AircraftName = "F-15 4X-123" };
                var user = new UserModel { Username = "admin", IsAdmin = true };
                folder.Projects.Add(new ProjectDisplayViewModel(Side("L", ("L7", "שמיש")), user));
                folder.Projects.Add(new ProjectDisplayViewModel(Side("R", ("R7", "שמיש")), user));
                string pdf = Path.Combine(Img.NewDir("m13"), "combined.pdf");
                Seams.NextSaveFile = pdf;
                int tempsBefore = Directory.GetFiles(Path.GetTempPath(), "CombinedReport_*.xlsx").Length;
                await Priv.CallAsync(hub, "GenerateCombinedReportAsync", folder);
                Assert.Empty(Seams.Started);                                   // Excel was not started
                Assert.Contains(Seams.Boxes, b => b.Text.Contains("Excel is not installed"));
                Assert.True(File.Exists(pdf));
                Assert.StartsWith("%PDF", File.ReadAllText(pdf)[..4]);
                Assert.Equal(tempsBefore, Directory.GetFiles(Path.GetTempPath(), "CombinedReport_*.xlsx").Length);
            });
        }

        [Fact]
        public void M13_WithExcel_TheWorkbookOpensForEditing_First()
        {
            Sta.Run(async () =>
            {
                ExcelReportService.ExcelInstalledOverride = () => true;
                var user = new UserModel { Username = "admin", IsAdmin = true };
                var hub = new ProjectHubViewModel(user);
                var folder = new ProjectHubViewModel.AircraftFolder { AircraftName = "F-15 4X-124" };
                folder.Projects.Add(new ProjectDisplayViewModel(Side("L", ("L7", "שמיש")), user));
                folder.Projects.Add(new ProjectDisplayViewModel(Side("R", ("R7", "שמיש")), user));
                Seams.NextSaveFile = null;                                     // the user cancels the PDF dialog
                await Priv.CallAsync(hub, "GenerateCombinedReportAsync", folder);
                var started = Assert.Single(Seams.Started);
                Assert.EndsWith(".xlsx", started.FileName);
                Assert.Contains(Seams.Boxes, b => b.Text.Contains("make your changes"));
            });
        }

        // ------------------------------------------------------------------ start-up and safety

        [Fact]
        public void M16_SecondCopyOnTheSameDataFolder_IsRefused_OtherFoldersAreNot()
        {
            string root = Img.NewDir("m16");
            var first = App.ClaimInstance(root);
            Assert.NotNull(first);
            Assert.Null(App.ClaimInstance(root + "\\"));                 // same folder, other spelling
            using (var other = App.ClaimInstance(Img.NewDir("m16b"))) Assert.NotNull(other);
            first.ReleaseMutex();
            first.Dispose();
            using var again = App.ClaimInstance(root);
            Assert.NotNull(again);
            again.ReleaseMutex();
        }

        [Fact]
        public void M15_CrashMessage_SaysWorkIsStillOpen_AndWhereTheLogIs()
        {
            App.ShowCrashMessage(new InvalidOperationException("boom"));
            var box = Assert.Single(Seams.Boxes);
            Assert.Contains("boom", box.Text);
            Assert.Contains(AppLog.CurrentFile, box.Text);
            Assert.Contains("unsaved work is still open", box.Text);
        }

        [Fact]
        public void R4L3_CompressedDicom_CanBeWrittenAndOpened()
        {
            // a small 16-bit picture compressed to JPEG-LS and back: needs the codec package the app ships (fo-dicom.Codecs)
            var ds = new FellowOakDicom.DicomDataset(FellowOakDicom.DicomTransferSyntax.ExplicitVRLittleEndian)
            {
                { FellowOakDicom.DicomTag.SOPClassUID, FellowOakDicom.DicomUID.SecondaryCaptureImageStorage },
                { FellowOakDicom.DicomTag.SOPInstanceUID, FellowOakDicom.DicomUIDGenerator.GenerateDerivedFromUUID() },
                { FellowOakDicom.DicomTag.PhotometricInterpretation, "MONOCHROME2" },
                { FellowOakDicom.DicomTag.Rows, (ushort)64 }, { FellowOakDicom.DicomTag.Columns, (ushort)48 },
                { FellowOakDicom.DicomTag.BitsAllocated, (ushort)16 }, { FellowOakDicom.DicomTag.BitsStored, (ushort)16 },
                { FellowOakDicom.DicomTag.HighBit, (ushort)15 }, { FellowOakDicom.DicomTag.PixelRepresentation, (ushort)0 },
                { FellowOakDicom.DicomTag.SamplesPerPixel, (ushort)1 },
            };
            var px = FellowOakDicom.Imaging.DicomPixelData.Create(ds, true);
            var raw = new byte[64 * 48 * 2];
            for (int i = 0; i < raw.Length; i += 2) raw[i + 1] = (byte)(i % 251);
            px.AddFrame(new FellowOakDicom.IO.Buffer.MemoryByteBuffer(raw));
            var packed = new DicomTranscoder(ds.InternalTransferSyntax, FellowOakDicom.DicomTransferSyntax.JPEGLSLossless).Transcode(ds);
            string path = Path.Combine(Img.NewDir("r4l3"), "L7.dcm");
            new FellowOakDicom.DicomFile(packed).Save(path);
            using var bmp = PictureRenderer.Load(path);                         // the editor's loader opens it
            Assert.Equal(48, bmp.Width);
            Assert.Equal(64, bmp.Height);
        }

        [Theory]
        [InlineData(@"\\server\share\L7.jpg", false)]
        [InlineData(@"//server/share/L7.jpg", false)]
        [InlineData(@"\\?\C:\x\L7.jpg", false)]
        [InlineData(@"\\.\C:\x\L7.jpg", false)]
        [InlineData(@"C:\data\..\Windows\L7.jpg", false)]
        [InlineData(@"L7.jpg", false)]
        [InlineData(@"C:\data\ReportImages\a\L7.jpg", true)]
        public void R2M4_NetworkAndUnusualPaths_AreNeverOpened(string path, bool safe)
        {
            Assert.Equal(safe, AppPaths.IsSafeToOpen(path));
            if (!safe)
            {
                Assert.False(AppPaths.LocalFileExists(path));
                Assert.Null(ThumbnailLoader.Load(path));
                var ex = Assert.Throws<PictureException>(() => PictureRenderer.Load(path).Dispose());
                Assert.Contains("network", ex.Message);
            }
        }

        [Fact]
        public void R3M2_LowDiskSpace_Warns_ButDoesNotBlockSubmit()
        {
            DiskSpace.FreeBytesOverride = _ => 2L * 1024 * 1024 * 1024;
            Assert.Contains("2.0 GB", DiskSpace.LowSpaceWarning(AppPaths.DataRoot));
            Sta.Run(() =>
            {
                var r = Submit(Entry(Img.Make(Img.NewDir("r3m2"), "L7.jpg", 40, 40, SKColors.Red)));
                Assert.NotNull(r);                                           // still created
                Assert.Contains(Seams.Boxes, b => b.Caption == "Disk space");
                ReportService.Instance.DeleteReport(r);
            });
        }

        // ------------------------------------------------------------------ thumbnails

        [Fact]
        public void R4M5_PhotoThumbnail_IsSmall_AndTheFileIsNotLocked()
        {
            var big = Img.Make(Img.NewDir("r4m5"), "L7.jpg", 2000, 1500, SKColors.Green);
            var t = Assert.IsAssignableFrom<BitmapSource>(ThumbnailLoader.Load(big));
            Assert.Equal(ThumbnailLoader.Width, t.PixelWidth);
            File.Delete(big);                                                  // not held open
        }

        [SkippableFact]
        public async Task R4M5_DicomThumbnail_IsSmall_AndMadeOffTheUiThread()
        {
            Skip.IfNot(TestData.HaveSamples, "FOD_SAMPLES not set");
            var dcm = TestData.CopySample(TestData.PlainSample, TestData.Uniq("thumb") + ".dcm");
            int caller = Environment.CurrentManagedThreadId;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var task = ThumbnailLoader.LoadAsync(dcm);
            Assert.True(sw.ElapsedMilliseconds < 50, $"LoadAsync blocked the caller for {sw.ElapsedMilliseconds} ms");
            var t = Assert.IsAssignableFrom<BitmapSource>(await task);
            _out.WriteLine($"{t.PixelWidth}x{t.PixelHeight} in {sw.ElapsedMilliseconds} ms");
            Assert.Equal(ThumbnailLoader.Width, t.PixelWidth);
            Assert.InRange(t.PixelHeight, 300, 330);                          // 3520 x 4318 keeps its shape
            Assert.True(t.IsFrozen);
            sw.Restart();
            Assert.Same(t, ThumbnailLoader.Load(dcm));                        // cached
            Assert.True(sw.ElapsedMilliseconds < 50);
        }
    }
}
