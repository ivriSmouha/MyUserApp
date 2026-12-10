using MyUserApp.Models;
using MyUserApp.Services;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace MyUserApp.Tests
{
    /// <summary>M14 / R3-H1: one data folder, automatic migration of earlier data, photo paths relative to it.</summary>
    public class DataLocationTests
    {
        readonly ITestOutputHelper _out;
        public DataLocationTests(ITestOutputHelper o) { _out = o; Seams.Reset(); }

        [Fact]
        public void M14_DefaultDataFolder_IsProgramData_NotTheWorkingDirectory()
        {
            Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MyUserApp"), AppPaths.DefaultRoot);
            Assert.True(AppPaths.IsInside(AppPaths.ReportImages, AppPaths.DataRoot));
            Assert.True(AppPaths.IsInside(AppPaths.Exports, AppPaths.DataRoot));
            Assert.Null(AppPaths.WritableProblem());
        }

        [Fact]
        public void M14_DataRootFile_NamesTheFolder_RelativeToTheProgram()
        {
            var prog = Img.NewDir("prog");
            Assert.Null(AppPaths.ReadDataRootFile(prog));
            File.WriteAllText(Path.Combine(prog, AppPaths.DataRootFile), "# comment\r\n  ..\\station-data  \r\n");
            Assert.Equal(Path.GetFullPath(Path.Combine(prog, "..", "station-data")), AppPaths.ReadDataRootFile(prog));
            File.WriteAllText(Path.Combine(prog, AppPaths.DataRootFile), "\"D:\\Shared\\MyUserApp\"");
            Assert.Equal(@"D:\Shared\MyUserApp", AppPaths.ReadDataRootFile(prog));
        }

        [Fact]
        public void M14_Migration_CopiesJsonAndPhotos_LeavesTheOldFiles_RunsOnce()
        {
            var oldCwd = Img.NewDir("old-cwd");
            var oldProgram = Img.NewDir("old-program");
            File.WriteAllText(Path.Combine(oldCwd, "users.json"), "[ { \"Username\": \"admin\", \"Password\": \"123\", \"IsAdmin\": true } ]");
            File.WriteAllText(Path.Combine(oldCwd, "inspection_reports.json"), "[]");
            File.WriteAllText(Path.Combine(oldCwd, "app_options.json"), "{}");
            var photo = Path.Combine(oldProgram, "ReportImages", "1111", "L7.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(photo));
            File.WriteAllText(photo, "jpeg");
            var newRoot = Path.Combine(Img.NewDir("new-root"), "MyUserApp");

            string msg = AppPaths.MigrateInto(newRoot, new[] { oldCwd, oldProgram });
            _out.WriteLine(msg);
            Assert.NotNull(msg);
            foreach (var n in new[] { "users.json", "inspection_reports.json", "app_options.json" })
            {
                Assert.True(File.Exists(Path.Combine(newRoot, n)), n);
                Assert.True(File.Exists(Path.Combine(oldCwd, n)), n + " left in place");
            }
            Assert.True(File.Exists(Path.Combine(newRoot, "ReportImages", "1111", "L7.jpg")));
            Assert.True(File.Exists(photo));
            Assert.Contains("1 report photo file(s) copied", msg);
            Assert.Null(AppPaths.MigrateInto(newRoot, new[] { oldCwd, oldProgram }));    // only once
        }

        [Fact]
        public void M14_Migration_NothingToMigrate_SaysNothing()
        {
            Assert.Null(AppPaths.MigrateInto(Path.Combine(Img.NewDir("empty-root"), "x"), new[] { Img.NewDir("nothing-here") }));
        }

        [Fact]
        public void R3H1_AppPhotos_AreStoredRelative_AndLoadAbsolute_OtherPathsUnchanged()
        {
            var own = Path.Combine(AppPaths.ReportImages, Guid.NewGuid().ToString(), "L7.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(own));
            File.WriteAllText(own, "x");
            var outside = Path.Combine(Img.NewDir("outside"), "L8.jpg");
            var r = TestData.Report("F-15", TestData.Uniq("T"), "L", "inspector1", "verifier1", own, outside);
            r.AnnotationsByImage[own] = new() { new AnnotationModel { CenterX = 0.5, CenterY = 0.5, Radius = 0.1 } };
            r.ImageStatuses[own] = "שמיש";
            ReportService.Instance.AddReport(r);

            string json = File.ReadAllText(AppPaths.Reports);
            string rel = Path.GetRelativePath(AppPaths.DataRoot, own).Replace("\\", "\\\\");
            Assert.Contains($"\"{rel}\"", json);
            Assert.DoesNotContain(own.Replace("\\", "\\\\"), json);
            Assert.Contains(outside.Replace("\\", "\\\\"), json);
            Assert.Equal(own, r.ImagePaths[0]);                       // in memory: unchanged

            ReportService.Instance.Reload();
            var back = ReportService.Instance.GetAllReports().Single(x => x.ReportId == r.ReportId);
            Assert.Equal(own, back.ImagePaths[0]);
            Assert.Equal(outside, back.ImagePaths[1]);
            Assert.True(back.AnnotationsByImage.ContainsKey(own));
            Assert.True(back.ImageStatuses.ContainsKey(own));
        }

        [Fact]
        public void R3H1_OldAbsolutePath_IntoAnotherInstallsReportImages_FindsTheMigratedCopy()
        {
            string id = Guid.NewGuid().ToString();
            var migrated = Path.Combine(AppPaths.ReportImages, id, "L7.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(migrated));
            File.WriteAllText(migrated, "x");
            string old = $@"C:\Program Files\MyUserApp-v1\ReportImages\{id}\L7.jpg";
            Assert.Equal(migrated, AppPaths.FromStored(old));
            string gone = $@"C:\Program Files\MyUserApp-v1\ReportImages\{Guid.NewGuid()}\L9.jpg";
            Assert.Equal(gone, AppPaths.FromStored(gone));            // no copy: left as it is (shown as missing)
        }
    }
}
