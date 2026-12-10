using MyUserApp.Models;
using MyUserApp.Services;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace MyUserApp.Tests
{
    /// <summary>R3-C1, H5, R2-M5, R2-M6: the data files are written atomically, read back safely, never silently reset.</summary>
    public class DataFileTests
    {
        readonly ITestOutputHelper _out;
        public DataFileTests(ITestOutputHelper o) { _out = o; Seams.Reset(); }

        // ---------------- JsonStore ----------------

        [Fact]
        public void R3C1_Save_KeepsThePreviousFileAsBak_AndLeavesNoTempFile()
        {
            var f = Path.Combine(Img.NewDir("store"), "data.json");
            JsonStore.Save(f, new List<string> { "one" });
            JsonStore.Save(f, new List<string> { "two" });
            Assert.Equal(new[] { "two" }, JsonSerializer.Deserialize<List<string>>(File.ReadAllText(f)));
            Assert.Equal(new[] { "one" }, JsonSerializer.Deserialize<List<string>>(File.ReadAllText(f + ".bak")));
            Assert.False(File.Exists(f + ".tmp"));
        }

        [Fact]
        public void R3C1_ASaveThatDiedHalfway_LeavesTheGoodFile()
        {
            // what a kill / power cut during the write leaves behind: a partial temp file next to the intact data file
            var f = Path.Combine(Img.NewDir("store"), "data.json");
            JsonStore.Save(f, new List<string> { "good" });
            File.WriteAllText(f + ".tmp", "[ \"half");
            var r = JsonStore.Load<List<string>>(f);
            Assert.Null(r.Problem);
            Assert.Equal(new[] { "good" }, r.Value);
            JsonStore.Save(f, new List<string> { "next" });         // the stale temp file doesn't block the next save
            Assert.Equal(new[] { "next" }, JsonStore.Load<List<string>>(f).Value);
        }

        [Fact]
        public void R3C1_DamagedFile_LoadsTheBackup_AndKeepsTheDamagedFile()
        {
            var dir = Img.NewDir("store");
            var f = Path.Combine(dir, "data.json");
            JsonStore.Save(f, new List<string> { "older" });
            JsonStore.Save(f, new List<string> { "newer" });
            File.WriteAllBytes(f, new byte[0]);                     // truncated to zero by a crash in the old code
            var r = JsonStore.Load<List<string>>(f);
            _out.WriteLine(r.Problem);
            Assert.Equal(new[] { "older" }, r.Value);
            Assert.NotNull(r.Problem);
            Assert.Single(Directory.GetFiles(dir, "data.json.corrupt-*"));
        }

        [Fact]
        public void H5_DamagedFile_NoBackup_NotFound_ProblemReported_FileKept()
        {
            var dir = Img.NewDir("store");
            var f = Path.Combine(dir, "data.json");
            File.WriteAllText(f, "{ this is not json");
            var r = JsonStore.Load<List<string>>(f);
            Assert.False(r.Found);
            Assert.Null(r.Value);
            Assert.Contains("could not be read", r.Problem);
            var kept = Assert.Single(Directory.GetFiles(dir, "data.json.corrupt-*"));
            Assert.Equal("{ this is not json", File.ReadAllText(kept));
        }

        [Fact]
        public void R3C1_FirstSaveOfTheDay_KeepsADatedCopy()
        {
            var f = Path.Combine(AppPaths.DataRoot, Guid.NewGuid().ToString("N") + ".json");
            JsonStore.Save(f, new List<string> { "a" });
            JsonStore.Save(f, new List<string> { "b" });
            string stem = Path.GetFileNameWithoutExtension(f);
            var copy = Path.Combine(AppPaths.Backups, $"{stem}-{DateTime.Now:yyyyMMdd}.json");
            Assert.True(File.Exists(copy));
            Assert.Equal(new[] { "a" }, JsonSerializer.Deserialize<List<string>>(File.ReadAllText(copy)));
        }

        [Fact]
        public void R3C1_FileLockedForAMoment_SaveWaitsAndSucceeds()
        {
            var f = Path.Combine(Img.NewDir("store"), "data.json");
            JsonStore.Save(f, new List<string> { "a" });
            var held = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None);
            var release = Task.Run(async () => { await Task.Delay(250); held.Dispose(); });
            JsonStore.Save(f, new List<string> { "b" });
            release.Wait();
            Assert.Equal(new[] { "b" }, JsonStore.Load<List<string>>(f).Value);
        }

        [Fact]
        public void R3C1_FileLockedForLong_ClearMessage_OldDataIntact()
        {
            var f = Path.Combine(Img.NewDir("store"), "data.json");
            JsonStore.Save(f, new List<string> { "a" });
            using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var ex = Assert.Throws<DataSaveException>(() => JsonStore.Save(f, new List<string> { "b" }));
                _out.WriteLine(ex.Message);
                Assert.Contains("another program", ex.Message);
            }
            Assert.Equal(new[] { "a" }, JsonStore.Load<List<string>>(f).Value);
            Assert.False(File.Exists(f + ".tmp"));
        }

        [Fact]
        public void H5_ReadOnlyFile_ClearMessage_NoCrash()
        {
            var f = Path.Combine(Img.NewDir("store"), "data.json");
            JsonStore.Save(f, new List<string> { "a" });
            File.SetAttributes(f, FileAttributes.ReadOnly);
            try
            {
                var ex = Assert.Throws<DataSaveException>(() => JsonStore.Save(f, new List<string> { "b" }));
                _out.WriteLine(ex.Message);
            }
            finally { File.SetAttributes(f, FileAttributes.Normal); }
        }

        // ---------------- the three services ----------------

        /// <summary>Puts a data file in place, runs the check, then restores a clean state for the other tests.</summary>
        static void WithFile(string path, string content, Action check)
        {
            foreach (var old in Directory.GetFiles(Path.GetDirectoryName(path), Path.GetFileName(path) + "*")) File.Delete(old);
            if (content != null) File.WriteAllText(path, content);
            try { check(); }
            finally
            {
                foreach (var old in Directory.GetFiles(Path.GetDirectoryName(path), Path.GetFileName(path) + "*")) File.Delete(old);
                UserService.Instance.Reload();
                ReportService.Instance.Reload();
                OptionsService.Instance.LoadOptions();
                Seams.Reset();
            }
        }

        [Fact]
        public void H5_CorruptUsersFile_NoCrash_AdminAvailable_UserTold_FileKept()
        {
            WithFile(AppPaths.Users, "[ { \"Username\": \"insp", () =>
            {
                UserService.Instance.Reload();
                Assert.Contains(UserService.Instance.Users, u => u.Username == "admin" && u.IsAdmin);
                Assert.Contains(Seams.Boxes, b => b.Text.Contains("users.json"));
                Assert.Single(Directory.GetFiles(AppPaths.DataRoot, "users.json.corrupt-*"));
            });
        }

        [Fact]
        public void H5_UsersFileNull_StillHasAnAdmin()
        {
            WithFile(AppPaths.Users, "null", () =>
            {
                UserService.Instance.Reload();
                Assert.Contains(UserService.Instance.Users, u => u.IsAdmin && u.Username != UserService.DeletedUserUsername);
            });
        }

        [Fact]
        public void R2M5_UsersFile_DeletedUserAsAdmin_AndNamelessEntry_AreRepaired()
        {
            WithFile(AppPaths.Users, """
                [ { "Username": "boss", "Password": "x", "IsAdmin": true },
                  { "Username": "[Deleted User]", "Password": "000", "IsAdmin": true },
                  { "Password": "nameless" } ]
                """, () =>
            {
                UserService.Instance.Reload();
                var users = UserService.Instance.Users;
                Assert.False(users.Single(u => u.Username == UserService.DeletedUserUsername).IsAdmin);
                Assert.DoesNotContain(users, u => string.IsNullOrEmpty(u.Username));
                Assert.True(UserService.Instance.AddUser(new UserModel { Username = Guid.NewGuid().ToString("N") }));   // no NullReferenceException
            });
        }

        [Fact]
        public void H5_ReportsFileWrongShape_NoCrash_UserTold()
        {
            WithFile(AppPaths.Reports, "{}", () =>
            {
                ReportService.Instance.Reload();
                Assert.Empty(ReportService.Instance.GetAllReports());
                Assert.Contains(Seams.Boxes, b => b.Text.Contains("inspection_reports.json"));
            });
        }

        [Fact]
        public void R2M5_R2M6_PartlyValidReports_AreRepaired_DuplicateIdsSeparated()
        {
            var id = Guid.NewGuid();
            WithFile(AppPaths.Reports, $$"""
                [ null,
                  { "ReportId": "{{id}}", "ProjectName": "A", "ImagePaths": null, "AnnotationsByImage": { "x.jpg": null } },
                  { "ReportId": "{{id}}", "AircraftType": "F-15", "TailNumber": "N1", "AircraftSide": "L" } ]
                """, () =>
            {
                ReportService.Instance.Reload();
                var all = ReportService.Instance.GetAllReports();
                Assert.Equal(2, all.Count);
                Assert.NotEqual(all[0].ReportId, all[1].ReportId);
                Assert.All(all, r => { Assert.NotNull(r.ImagePaths); Assert.NotNull(r.ImageStatuses); Assert.NotNull(r.AdjustmentsByImage); });
                Assert.Contains(all, r => r.ProjectName == "F-15 * N1 (L)");
                Assert.Contains(Seams.Boxes, b => b.Text.Contains("repaired"));
            });
        }

        [Fact]
        public void H5_CorruptOptionsFile_IsNotOverwrittenByTheDefaults()
        {
            WithFile(AppPaths.Options, "{ \"AircraftTypes\": [ \"MyJet\"", () =>
            {
                OptionsService.Instance.LoadOptions();
                Assert.Contains("Boeing 737", OptionsService.Instance.Options.AircraftTypes);        // defaults in memory
                Assert.False(File.Exists(AppPaths.Options));                                         // not written over
                var kept = Assert.Single(Directory.GetFiles(AppPaths.DataRoot, "app_options.json.corrupt-*"));
                Assert.Contains("MyJet", File.ReadAllText(kept));
            });
        }

        [Fact]
        public void H5_ReportsFileReadOnly_SaveFails_WithAMessage_NoCrash()
        {
            WithFile(AppPaths.Reports, "[]", () =>
            {
                ReportService.Instance.Reload();
                File.SetAttributes(AppPaths.Reports, FileAttributes.ReadOnly);
                try
                {
                    bool ok = ReportService.Instance.AddReport(TestData.Report("F-15", "N1", "L", "a", "b"));
                    Assert.False(ok);
                    Assert.Contains(Seams.Boxes, b => b.Caption.Contains("not saved"));
                }
                finally { File.SetAttributes(AppPaths.Reports, FileAttributes.Normal); }
            });
        }
    }
}
