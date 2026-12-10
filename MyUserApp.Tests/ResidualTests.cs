using HarmonyLib;
using MyUserApp.Models;
using MyUserApp.Services;
using MyUserApp.ViewModels;
using System.Globalization;
using System.Reflection;
using Xunit;

namespace MyUserApp.Tests
{
    /// <summary>
    /// H1 and H2 residuals (the combined L+R report: newest report of a side, side names) and R2-L9 (Gregorian default
    /// test date), which the final report listed as having no automated test.
    /// </summary>
    public class ResidualTests : IDisposable
    {
        public ResidualTests() { Seams.Reset(); BuildCombinedSpy.Install(); BuildCombinedSpy.Calls.Clear(); }
        public void Dispose() { ExcelReportService.ExcelInstalledOverride = null; Seams.Reset(); }

        /// <summary>Records which two reports the Hub hands to <see cref="ExcelReportService.BuildCombined"/>.</summary>
        static class BuildCombinedSpy
        {
            public static readonly List<(InspectionReportModel Left, InspectionReportModel Right)> Calls = new();
            static bool _installed;
            public static void Install()
            {
                lock (Calls)
                {
                    if (_installed) return;
                    new Harmony("myuserapp.tests.residual").Patch(
                        typeof(ExcelReportService).GetMethod(nameof(ExcelReportService.BuildCombined)),
                        prefix: new HarmonyMethod(typeof(BuildCombinedSpy), nameof(Prefix)));
                    _installed = true;
                }
            }
            static void Prefix(InspectionReportModel left, InspectionReportModel right) { lock (Calls) Calls.Add((left, right)); }
        }

        static readonly UserModel Admin = new() { Username = "admin", IsAdmin = true };

        static InspectionReportModel Report(string side, string name, DateTime modified, string picture)
        {
            var r = TestData.Report("F-15", "4X-123", side, "inspector1", "verifier1", $@"C:\x\{picture}.dcm");
            r.ProjectName = name;
            r.LastModifiedDate = modified;
            r.ImageStatuses[$@"C:\x\{picture}.dcm"] = ImageItemModel.Serviceable;
            return r;
        }

        static bool IsSide(InspectionReportModel r, string side)
        {
            var m = typeof(ProjectHubViewModel).GetMethod("IsSide", BindingFlags.NonPublic | BindingFlags.Static);
            return (bool)m.Invoke(null, new object[] { new ProjectDisplayViewModel(r, Admin), side });
        }

        // ------------------------------------------------------------------ H2: side names

        [Theory]
        [InlineData("L", "L", true)]
        [InlineData("R", "R", true)]
        [InlineData("l", "L", true)]               // case ignored
        [InlineData(" R ", "R", true)]             // spaces ignored
        [InlineData("Left", "L", true)]            // older option lists (wrong before the fix: no pair found)
        [InlineData("Right", "R", true)]
        [InlineData("LEFT", "L", true)]
        [InlineData("right", "R", true)]
        [InlineData("שמאל", "L", true)]            // Hebrew side names (wrong before the fix)
        [InlineData("ימין", "R", true)]
        [InlineData("Left", "R", false)]           // never the other side
        [InlineData("Right", "L", false)]
        [InlineData("שמאל", "R", false)]
        [InlineData("ימין", "L", false)]
        [InlineData("R", "L", false)]
        [InlineData("Center", "L", false)]         // an unknown side is neither
        [InlineData("Center", "R", false)]
        public void H2_SideField_IsReadInEveryKnownSpelling(string field, string side, bool expected)
        {
            var r = Report(field, "F-15 * 4X-123 (X)", DateTime.Now, "L7");
            Assert.Equal(expected, IsSide(r, side));
        }

        [Fact]
        public void H2_EmptySideField_FallsBackToTheReportName_AndAFilledFieldWins()
        {
            Assert.True(IsSide(Report("", "F-15 * 4X-123 (L)", DateTime.Now, "L7"), "L"));
            Assert.False(IsSide(Report("", "F-15 * 4X-123 (L)", DateTime.Now, "L7"), "R"));
            Assert.True(IsSide(Report(null, "F-15 * 4X-123 (r)", DateTime.Now, "R7"), "R"));
            // the field says R although the name says (L): the field wins
            Assert.True(IsSide(Report("R", "F-15 * 4X-123 (L)", DateTime.Now, "R7"), "R"));
            Assert.False(IsSide(Report("R", "F-15 * 4X-123 (L)", DateTime.Now, "R7"), "L"));
        }

        [Theory]
        [InlineData("Left", "Right")]
        [InlineData("שמאל", "ימין")]
        [InlineData("left", "R")]                  // mixed spellings in one folder
        public void H2_CombinedReport_WithOldOrHebrewSideNames_IsMade(string leftSide, string rightSide)
        {
            Sta.Run(async () =>
            {
                ExcelReportService.ExcelInstalledOverride = () => false;
                var hub = new ProjectHubViewModel(Admin);
                var left = Report(leftSide, "left report", DateTime.Now, "L7");
                var right = Report(rightSide, "right report", DateTime.Now, "R7");
                var folder = new ProjectHubViewModel.AircraftFolder { AircraftName = "F-15 4X-123" };
                folder.Projects.Add(new ProjectDisplayViewModel(left, Admin));
                folder.Projects.Add(new ProjectDisplayViewModel(right, Admin));
                string pdf = Path.Combine(Img.NewDir("h2"), "combined.pdf");
                Seams.NextSaveFile = pdf;
                await Priv.CallAsync(hub, "GenerateCombinedReportAsync", folder);
                Assert.DoesNotContain(Seams.Boxes, b => b.Text.Contains("needs a right (R) and a left (L) report"));
                var call = Assert.Single(BuildCombinedSpy.Calls);
                Assert.Same(left, call.Left);
                Assert.Same(right, call.Right);
                Assert.True(File.Exists(pdf));
            });
        }

        [Fact]
        public void H2_FolderWithoutOneSide_SaysSo_AndMakesNothing()
        {
            Sta.Run(async () =>
            {
                ExcelReportService.ExcelInstalledOverride = () => false;
                var hub = new ProjectHubViewModel(Admin);
                var folder = new ProjectHubViewModel.AircraftFolder { AircraftName = "F-15 4X-123" };
                folder.Projects.Add(new ProjectDisplayViewModel(Report("Left", "a", DateTime.Now, "L7"), Admin));
                folder.Projects.Add(new ProjectDisplayViewModel(Report("שמאל", "b", DateTime.Now, "L8"), Admin));
                await Priv.CallAsync(hub, "GenerateCombinedReportAsync", folder);
                Assert.Contains(Seams.Boxes, b => b.Text.Contains("needs a right (R) and a left (L) report"));
                Assert.Empty(BuildCombinedSpy.Calls);
            });
        }

        // ------------------------------------------------------------------ H1: the newest report of a side

        [Fact]
        public void H1_TwoReportsForOneSide_TheNewestIsUsed_AndTheUserIsTold()
        {
            Sta.Run(async () =>
            {
                ExcelReportService.ExcelInstalledOverride = () => false;
                var hub = new ProjectHubViewModel(Admin);
                var t = new DateTime(2026, 12, 1, 10, 0, 0);
                var olderL = Report("L", "older left", t, "L7");
                var newerL = Report("Left", "newer left", t.AddHours(3), "L8");
                var oldestL = Report("שמאל", "oldest left", t.AddDays(-5), "L9");
                var olderR = Report("R", "older right", t.AddDays(-1), "R7");
                var newerR = Report("ימין", "newer right", t.AddMinutes(1), "R8");
                var folder = new ProjectHubViewModel.AircraftFolder { AircraftName = "F-15 4X-123" };
                // order in the folder must not matter: the newest is not first or last
                foreach (var r in new[] { olderL, newerR, newerL, olderR, oldestL })
                    folder.Projects.Add(new ProjectDisplayViewModel(r, Admin));
                Seams.NextSaveFile = Path.Combine(Img.NewDir("h1"), "combined.pdf");
                await Priv.CallAsync(hub, "GenerateCombinedReportAsync", folder);
                var call = Assert.Single(BuildCombinedSpy.Calls);
                Assert.Same(newerL, call.Left);
                Assert.Same(newerR, call.Right);
                var box = Assert.Single(Seams.Boxes, b => b.Text.Contains("more than one report for a side"));
                Assert.Contains("newer left", box.Text);
                Assert.Contains("newer right", box.Text);
            });
        }

        [Fact]
        public void H1_OneReportPerSide_NoNoteAboutDuplicates()
        {
            Sta.Run(async () =>
            {
                ExcelReportService.ExcelInstalledOverride = () => false;
                var hub = new ProjectHubViewModel(Admin);
                var folder = new ProjectHubViewModel.AircraftFolder { AircraftName = "F-15 4X-123" };
                folder.Projects.Add(new ProjectDisplayViewModel(Report("L", "left", DateTime.Now, "L7"), Admin));
                folder.Projects.Add(new ProjectDisplayViewModel(Report("R", "right", DateTime.Now, "R7"), Admin));
                Seams.NextSaveFile = Path.Combine(Img.NewDir("h1b"), "combined.pdf");
                await Priv.CallAsync(hub, "GenerateCombinedReportAsync", folder);
                Assert.Single(BuildCombinedSpy.Calls);
                Assert.DoesNotContain(Seams.Boxes, b => b.Text.Contains("more than one report for a side"));
            });
        }

        // ------------------------------------------------------------------ R2-L9: Gregorian default test date

        static CultureInfo WithCalendar(string name, Calendar calendar)
        {
            var c = (CultureInfo)CultureInfo.GetCultureInfo(name).Clone();
            if (calendar != null) c.DateTimeFormat.Calendar = calendar;
            return c;
        }

        public static IEnumerable<object[]> Cultures() => new[]
        {
            new object[] { "he-IL", "Hebrew" },                // the station's language, with the Hebrew calendar
            new object[] { "he-IL", null },                    // he-IL with its default (Gregorian) calendar
            new object[] { "ar-SA", null },                    // Um Al-Qura by default
            new object[] { "th-TH", null },                    // Thai Buddhist by default
            new object[] { "fa-IR", null },                    // Persian by default
            new object[] { "en-US", null },
        };

        [Theory]
        [MemberData(nameof(Cultures))]
        public void R2L9_DefaultTestDate_IsGregorianIso_InEveryCulture(string culture, string calendar)
        {
            var c = WithCalendar(culture, calendar == "Hebrew" ? new HebrewCalendar() : null);
            if (calendar == "Hebrew") Assert.IsType<HebrewCalendar>(c.DateTimeFormat.Calendar);   // the setup is what it says
            var (oldCulture, oldUi) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
            try
            {
                CultureInfo.CurrentCulture = c;
                CultureInfo.CurrentUICulture = c;
                var options = (AppOptionsModel)typeof(OptionsService)
                    .GetMethod("DefaultOptions", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
                string date = Assert.Single(options.TestDates);
                Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", date);
                var parsed = DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                Assert.Equal(DateTime.Today, parsed);                  // today, in the Gregorian calendar
                Assert.InRange(parsed.Year, 2000, 2100);               // not 5787 (Hebrew), 1448 (Hijri), 2569 (Thai) or 1405 (Persian)
            }
            finally
            {
                CultureInfo.CurrentCulture = oldCulture;
                CultureInfo.CurrentUICulture = oldUi;
            }
        }
    }
}
