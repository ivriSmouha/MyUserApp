using MyUserApp.Models;
using MyUserApp.Services;
using MyUserApp.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace MyUserApp.Tests
{
    /// <summary>H8 (password hashes, migration, placeholder login, forced change) and R2-H3 (assignments by the admin).</summary>
    public class SecurityTests : IDisposable
    {
        readonly ITestOutputHelper _out;
        public SecurityTests(ITestOutputHelper o) { _out = o; Seams.Reset(); }

        public void Dispose()
        {
            MainViewModel.NewPasswordPrompt = (_, _) => null;
            foreach (var f in Directory.GetFiles(AppPaths.DataRoot, "users.json*")) File.Delete(f);
            if (Directory.Exists(AppPaths.Backups))
                foreach (var f in Directory.GetFiles(AppPaths.Backups, "users-*.json")) File.Delete(f);
            UserService.Instance.Reload();
            Seams.Reset();
        }

        const string LegacyUsers = """
            [ { "Username": "admin", "Password": "123", "IsAdmin": true },
              { "Username": "bob", "Password": "pw-bob", "IsAdmin": false },
              { "Username": "[Deleted User]", "Password": "000", "IsAdmin": false } ]
            """;

        static void WriteLegacy()
        {
            foreach (var f in Directory.GetFiles(AppPaths.DataRoot, "users.json*")) File.Delete(f);
            File.WriteAllText(AppPaths.Users, LegacyUsers);
            File.WriteAllText(AppPaths.Users + ".bak", LegacyUsers);
            Directory.CreateDirectory(AppPaths.Backups);
            File.WriteAllText(Path.Combine(AppPaths.Backups, "users-20261201.json"), LegacyUsers);
        }

        [Fact]
        public void H8_PlainPasswords_AreHashedAutomatically_AndNoPlainCopyIsLeft()
        {
            WriteLegacy();
            UserService.Instance.Reload();
            string json = File.ReadAllText(AppPaths.Users);
            _out.WriteLine(json);
            Assert.DoesNotContain("\"Password\"", json);
            Assert.DoesNotContain("pw-bob", json);
            Assert.Contains("pbkdf2-sha256$", json);
            foreach (var copy in new[] { AppPaths.Users + ".bak", Path.Combine(AppPaths.Backups, "users-20261201.json") })
                Assert.DoesNotContain("pw-bob", File.ReadAllText(copy));
            // the same logins still work
            Assert.NotNull(UserService.Instance.Authenticate("bob", "pw-bob"));
            Assert.NotNull(UserService.Instance.Authenticate("BOB ", "pw-bob"));
            Assert.Null(UserService.Instance.Authenticate("bob", "wrong"));
            var admin = UserService.Instance.Authenticate("admin", "123");
            Assert.NotNull(admin);
            Assert.True(admin.MustChangePassword);
            Assert.False(UserService.Instance.Users.Single(u => u.Username == "bob").MustChangePassword);
            Assert.Empty(Seams.Boxes);                               // silent: nothing for the user to do
        }

        [Fact]
        public void H8_DeletedUserPlaceholder_CannotLogIn()
        {
            WriteLegacy();
            UserService.Instance.Reload();
            Assert.Null(UserService.Instance.Authenticate(UserService.DeletedUserUsername, "000"));
            Assert.Null(UserService.Instance.Authenticate(UserService.DeletedUserUsername, ""));
        }

        [Fact]
        public void H8_NewInstall_DefaultAdmin_MustChangeAtFirstLogin()
        {
            foreach (var f in Directory.GetFiles(AppPaths.DataRoot, "users.json*")) File.Delete(f);
            UserService.Instance.Reload();
            Assert.DoesNotContain("\"123\"", File.ReadAllText(AppPaths.Users));
            var admin = UserService.Instance.Authenticate("admin", "123");
            Assert.True(admin.MustChangePassword);
        }

        [Fact]
        public void H8_Login_WithMustChange_AsksForANewPassword_ThenTheOldOneNoLongerWorks()
        {
            Sta.Run(async () =>
            {
                WriteLegacy();
                UserService.Instance.Reload();
                var main = new MainViewModel();
                var admin = UserService.Instance.Authenticate("admin", "123");
                string asked = null;
                MainViewModel.NewPasswordPrompt = (title, user) => { asked = user; return "station-pw-1"; };
                Priv.Call(main, "OnLoginSucceeded", admin);
                Assert.Equal("admin", asked);
                Assert.IsType<AdminPanelViewModel>(main.CurrentView);
                Assert.Null(UserService.Instance.Authenticate("admin", "123"));
                Assert.NotNull(UserService.Instance.Authenticate("admin", "station-pw-1"));
                Assert.False(admin.MustChangePassword);
                await Task.CompletedTask;
            });
        }

        [Fact]
        public void H8_Login_WithMustChange_Cancelled_StaysOnTheLoginScreen()
        {
            Sta.Run(async () =>
            {
                foreach (var f in Directory.GetFiles(AppPaths.DataRoot, "users.json*")) File.Delete(f);
                UserService.Instance.Reload();
                var main = new MainViewModel();
                MainViewModel.NewPasswordPrompt = (_, _) => null;
                Priv.Call(main, "OnLoginSucceeded", UserService.Instance.Authenticate("admin", "123"));
                Assert.IsType<LoginViewModel>(main.CurrentView);
                Assert.NotNull(UserService.Instance.Authenticate("admin", "123"));
                await Task.CompletedTask;
            });
        }

        [Fact]
        public void H8_AdminAddsUser_StoredAsHash_UserChoosesOwnPassword_AdminCanReset()
        {
            Sta.Run(async () =>
            {
                var panel = new AdminPanelViewModel { NewUsername = "carol", NewPassword = "temp-1" };
                panel.AddUserCommand.Execute(null);
                var carol = UserService.Instance.Users.Single(u => u.Username == "carol");
                Assert.Null(carol.Password);
                Assert.True(carol.MustChangePassword);
                Assert.NotNull(UserService.Instance.Authenticate("carol", "temp-1"));
                Assert.DoesNotContain("temp-1", File.ReadAllText(AppPaths.Users));

                UserService.Instance.SetPassword(carol, "carols-own", mustChange: false);
                MainViewModel.NewPasswordPrompt = (_, _) => "reset-22";
                panel.ResetPasswordCommand.Execute(carol);
                Assert.NotNull(UserService.Instance.Authenticate("carol", "reset-22"));
                Assert.True(carol.MustChangePassword);
                Assert.Contains("carol must choose a new password", Seams.Boxes.Last().Text);
                await Task.CompletedTask;
            });
        }

        [Fact]
        public void H8_PasswordHashes_AreSalted_AndMalformedHashesNeverMatch()
        {
            string a = PasswordHasher.Hash("same"), b = PasswordHasher.Hash("same");
            Assert.NotEqual(a, b);
            Assert.True(PasswordHasher.Verify("same", a));
            Assert.False(PasswordHasher.Verify("same", "garbage"));
            Assert.False(PasswordHasher.Verify("same", "pbkdf2-sha256$0$AA==$AA=="));
            Assert.False(PasswordHasher.Verify("same", null));
        }

        [Fact]
        public void R2H3_AdminChangesAssignments_InTheAdminPanel()
        {
            Sta.Run(async () =>
            {
                UserService.Instance.Reload();         // a fresh list: an earlier test's admin panel bound the old one on its own thread
                foreach (var n in new[] { "insp-a", "insp-b" })
                    if (!UserService.Instance.Users.Any(u => u.Username == n))
                        UserService.Instance.AddUser(new UserModel { Username = n, PasswordHash = PasswordHasher.Hash("pass-" + n) });
                var r = TestData.Report("F-15", TestData.Uniq("T"), "L", "insp-a", "verifier1");
                ReportService.Instance.AddReport(r);
                var panel = new AdminPanelViewModel();
                Assert.Contains("insp-b", panel.AssignableUsers);
                Assert.DoesNotContain(UserService.DeletedUserUsername, panel.AssignableUsers);
                var row = panel.Assignments.Single(x => x.Report.ReportId == r.ReportId);
                row.Inspector = "insp-b";
                Assert.True(row.IsChanged);
                panel.SaveAssignmentsCommand.Execute(null);
                Assert.Equal("insp-b", r.InspectorName);
                Assert.False(row.IsChanged);
                ReportService.Instance.Reload();
                Assert.Equal("insp-b", ReportService.Instance.GetAllReports().Single(x => x.ReportId == r.ReportId).InspectorName);
                await Task.CompletedTask;
            });
        }
    }
}
