using MyUserApp.Models;
using MyUserApp.Services;
using MyUserApp.ViewModels;
using SkiaSharp;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;
using static MyUserApp.Tests.TestData;

namespace MyUserApp.Tests
{
    /// <summary>Design gaps G-5, G-6 (+ L7), G-8, G-12, G-24 and the Lows R2-L2, R3-L4, R3-L3, R2-L10.</summary>
    public class GapTests : IDisposable
    {
        readonly ITestOutputHelper _out;
        readonly List<string> _binned = new();

        public GapTests(ITestOutputHelper o)
        {
            _out = o;
            Seams.Reset();
            RecycleBin.Override = p => { _binned.Add(p); if (Directory.Exists(p)) Directory.Delete(p, true); else if (File.Exists(p)) File.Delete(p); return null; };
        }

        public void Dispose()
        {
            RecycleBin.Override = null;
            Seams.Reset();
        }

        static List<JsonElement> AuditLines() =>
            File.Exists(AuditLog.CurrentFile)
                ? File.ReadAllLines(AuditLog.CurrentFile).Where(l => l.Length > 0).Select(l => JsonDocument.Parse(l).RootElement).ToList()
                : new List<JsonElement>();

        [Fact]
        public void G5_AuditLog_AppendsOneJsonLinePerEvent_InUtc()
        {
            int before = AuditLines().Count;
            var id = Guid.NewGuid();
            AuditLog.Write("inspector1", "test event", id, "detail \"quoted\"");
            var lines = AuditLines();
            Assert.Equal(before + 1, lines.Count);
            var e = lines[^1];
            Assert.Equal("inspector1", e.GetProperty("user").GetString());
            Assert.Equal(id.ToString(), e.GetProperty("report").GetString());
            Assert.EndsWith("Z", e.GetProperty("utc").GetString());
        }

        [Fact]
        public void G6_HubDelete_HidesTheReport_AdminRestores_OrRemovesWithItsFolders()
        {
            Sta.Run(() =>
            {
                // a report with its own picture folder and an export folder
                var folder = Path.Combine(AppPaths.ReportImages, Guid.NewGuid().ToString());
                Directory.CreateDirectory(folder);
                var img = Img.Make(folder, "L7.jpg", 40, 40, SKColors.Red);
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", img);
                ReportService.Instance.AddReport(r);
                var export = ReportExporter.ReportFolder(r);
                Directory.CreateDirectory(export);
                File.WriteAllText(Path.Combine(export, "L7.jpg"), "x");

                var user = User("inspector1");
                var hub = new ProjectHubViewModel(user);
                var project = hub.ProjectsView.Cast<ProjectDisplayViewModel>().Single(p => p.Report == r);
                hub.DeleteProjectCommand.Execute(project);
                Assert.True(r.IsDeleted);
                Assert.Equal("inspector1", r.DeletedBy);
                Assert.DoesNotContain(r, ReportService.Instance.GetReportsForUser("inspector1"));
                Assert.True(File.Exists(img));                               // nothing removed yet

                var admin = new AdminPanelViewModel("admin");
                Assert.Contains(r, admin.DeletedReports);
                admin.RestoreReportCommand.Execute(r);
                Assert.False(r.IsDeleted);
                Assert.Contains(r, ReportService.Instance.GetReportsForUser("inspector1"));

                ReportService.Instance.SoftDelete(r, "inspector1");
                string msg = ReportService.Instance.Purge(r, "admin");
                _out.WriteLine(msg);
                Assert.DoesNotContain(r, ReportService.Instance.GetAllReports());
                Assert.DoesNotContain(r, ReportService.Instance.GetDeletedReports());
                Assert.Contains(folder, _binned);                             // L7: pictures and exports to the Recycle Bin
                Assert.Contains(export, _binned);
                Assert.True(File.Exists(Path.Combine(AppPaths.DataRoot, "deleted-reports", $"{r.ReportId}.json")));
                var actions = AuditLines().Where(e => e.GetProperty("report").GetString() == r.ReportId.ToString())
                                          .Select(e => e.GetProperty("action").GetString()).ToList();
                Assert.Contains("report deleted (restorable)", actions);
                Assert.Contains("report restored", actions);
                Assert.Contains("report removed permanently", actions);
            });
        }

        [Fact]
        public void G6_Purge_KeepsAFolderAnotherReportStillUses()
        {
            var folder = Path.Combine(AppPaths.ReportImages, Guid.NewGuid().ToString());
            Directory.CreateDirectory(folder);
            var a = Img.Make(folder, "L7.jpg", 40, 40, SKColors.Red);
            var b = Img.Make(folder, "L8.jpg", 40, 40, SKColors.Red);
            var r1 = Report("F-15", Uniq("T"), "L", "x", "y", a);
            var r2 = Report("F-15", Uniq("T"), "L", "x", "y", b);
            ReportService.Instance.AddReport(r1);
            ReportService.Instance.AddReport(r2);
            ReportService.Instance.SoftDelete(r1, "x");
            ReportService.Instance.Purge(r1, "admin");
            Assert.DoesNotContain(folder, _binned);
            Assert.True(File.Exists(b));
            ReportService.Instance.DeleteReport(r2);
        }

        [Fact]
        public void G8_DisablingAUser_KeepsTheirNameOnReports_BlocksLogin_CanBeUndone()
        {
            Sta.Run(() =>
            {
                UserService.Instance.Reload();         // a fresh list: an earlier test's admin panel bound the old one on its own thread
                string name = Uniq("insp");
                var u = new UserModel { Username = name, PasswordHash = PasswordHasher.Hash("pass-1") };
                Assert.True(UserService.Instance.AddUser(u));
                var r = Report("F-15", Uniq("T"), "L", name, "verifier1");
                ReportService.Instance.AddReport(r);
                var admin = new AdminPanelViewModel("admin");
                admin.DeleteUserCommand.Execute(u);                            // "Delete" = disable, after a Yes
                Assert.False(u.IsActive);
                Assert.Contains(UserService.Instance.Users, x => x.Username == name);
                Assert.Equal(name, r.InspectorName);                           // history kept
                Assert.Null(UserService.Instance.Authenticate(name, "pass-1"));
                Assert.DoesNotContain(name, admin.AssignableUsers);
                admin.DeleteUserCommand.Execute(u);                            // "Enable"
                Assert.True(u.IsActive);
                Assert.NotNull(UserService.Instance.Authenticate(name, "pass-1"));
                ReportService.Instance.DeleteReport(r);
            });
        }

        [Fact]
        public void G8_TheLastActiveAdministrator_CannotBeDisabled()
        {
            Sta.Run(() =>
            {
                var admins = UserService.Instance.Users.Where(x => x.IsAdmin && x.IsActive).ToList();
                foreach (var a in admins) UserService.Instance.SetActive(a, false, "test");
                Assert.Contains(UserService.Instance.Users, x => x.IsAdmin && x.IsActive);
                foreach (var a in admins) UserService.Instance.SetActive(a, true, "test");
            });
        }

        [Fact]
        public void G12_G24_Save_RecordsWhoChangedAStatus_AndTheVersions()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("g12"), "L7.jpg", 200, 240, SKColors.Gray);
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", img);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector);
                vm.ImageThumbnails[0].ToggleStatusCommand.Execute(null);
                Assert.True(await vm.SaveAsync());
                Assert.False(vm.IsDirty);                                      // the record is not an unsaved change
                Assert.StartsWith("inspector1 · ", r.StatusChangedBy[img]);
                Assert.Equal(InspectionReportModel.CurrentSchema, r.SchemaVersion);
                Assert.False(string.IsNullOrEmpty(r.AppVersion));
                var change = AuditLines().Last(e => e.GetProperty("action").GetString() == "status changed");
                Assert.Contains("שמיש", change.GetProperty("detail").GetString());
                // a second save without changes keeps the record
                vm.BrightnessValue = 0.2f;
                Assert.True(await vm.SaveAsync());
                Assert.StartsWith("inspector1 · ", r.StatusChangedBy[img]);
                vm.Dispose();
                ReportService.Instance.DeleteReport(r);
            }, 120000);
        }

        [Fact]
        public void G24_DetectorVersion_NamesTheModels()
        {
            string v = FodDetectionService.DetectorVersion;
            _out.WriteLine(v);
            Assert.Contains("hp_all.onnx 5a2988d9", v);
            Assert.Contains("threshold", v);
        }

        [Theory]
        [InlineData("ｂｏｂ", "bob")]                 // full-width letters
        [InlineData("b\u200Bob", "bob")]           // zero-width space
        [InlineData("  Bob   Smith ", "Bob Smith")]
        public void R2L2_LookAlikeNames_AreTheSameName(string typed, string normal)
        {
            Assert.Equal(normal, UserService.NormalizeName(typed));
        }

        [Fact]
        public void R2L2_LookAlikeOfAnExistingAccount_IsRefused()
        {
            Sta.Run(() =>
            {
                UserService.Instance.Reload();
                string name = Uniq("carol");
                Assert.True(UserService.Instance.AddUser(new UserModel { Username = name, PasswordHash = PasswordHasher.Hash("pass-1") }));
                Assert.False(UserService.Instance.AddUser(new UserModel { Username = name.ToUpperInvariant().Insert(2, "\u200B") }));
                Assert.False(UserService.Instance.AddUser(new UserModel { Username = "bad<name>" }));
                Assert.NotNull(UserService.NameProblem("a;b"));
                Assert.Null(UserService.NameProblem("ישראל כהן"));             // Hebrew names with a space are fine
            });
        }

        [Fact]
        public void R3L4_ClockBehindTheData_IsReported()
        {
            var r = Report("F-15", Uniq("T"), "L", "x", "y");
            ReportService.Instance.AddReport(r);
            r.LastModifiedDate = DateTime.Now.AddDays(2);
            Assert.NotNull(ReportService.Instance.ClockWarning());
            Assert.Null(ReportService.Instance.ClockWarning(DateTime.Now.AddDays(3)));
            ReportService.Instance.DeleteReport(r);
        }

        [Fact]
        public void R3L3_ExportedJpeg_KeepsTheExif_WithOrientationUpright()
        {
            // a photo with EXIF: orientation 6 and a camera make
            var dir = Img.NewDir("r3l3");
            using var bmp = new SKBitmap(60, 40);
            using (var c = new SKCanvas(bmp)) c.Clear(SKColors.Gray);
            byte[] jpg = bmp.Encode(SKEncodedImageFormat.Jpeg, 90).ToArray();
            var tiff = new List<byte> { (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0 };
            var app1 = new List<byte> { (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0 };
            app1.AddRange(tiff);
            var src = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1, (byte)((app1.Count + 2) >> 8), (byte)(app1.Count + 2) };
            src.AddRange(app1);
            src.AddRange(jpg.Skip(2));
            string photo = Path.Combine(dir, "L7.jpg");
            File.WriteAllBytes(photo, src.ToArray());

            byte[] outBytes = ExifCopy.WithSourceExif(photo, jpg);
            var seg = ExifCopy.FindExifSegment(outBytes);
            Assert.NotNull(seg);
            using var codec = SKCodec.Create(new SKMemoryStream(outBytes));
            Assert.Equal(SKEncodedOrigin.TopLeft, codec.EncodedOrigin);     // pixels already upright: orientation reset
            Assert.Equal(src.Count, outBytes.Length);                       // the same APP1 segment, once
            // a DICOM source or a photo without EXIF: unchanged
            Assert.Equal(jpg, ExifCopy.WithSourceExif(Path.Combine(dir, "x.dcm"), jpg));
        }

        [Fact]
        public void R2L10_Items_HaveReadableNames()
        {
            var item = new ImageItemModel(@"C:\x\L7.jpg", null);
            Assert.Equal("L7.jpg, " + ImageItemModel.NotReviewed, item.ToString());
            var r = Report("F-15", "T1", "L", "a", "b");
            Assert.Equal(r.ProjectName, new ProjectDisplayViewModel(r, User("a")).ToString());
            Assert.Equal("F-15 T1", new ProjectHubViewModel.AircraftFolder { AircraftName = "F-15 T1" }.ToString());
        }
    }
}
