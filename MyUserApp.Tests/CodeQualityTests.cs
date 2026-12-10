using MyUserApp.Fod;
using MyUserApp.Models;
using MyUserApp.Services;
using MyUserApp.ViewModels;
using SkiaSharp;
using Xunit;
using static MyUserApp.Tests.TestData;

namespace MyUserApp.Tests
{
    /// <summary>Section 4 (duplicates D6, D7, the DICOM extension rule) and section 5 (hygiene).</summary>
    public class CodeQualityTests
    {
        [Theory]
        [InlineData(@"C:\a\L7.dcm", 0)]
        [InlineData(@"C:\a\r11a.jpg", 5)]
        [InlineData(@"C:\a\L17H.png", 12)]
        [InlineData(@"C:\a\R22.dicom", 21)]
        [InlineData(@"C:\a\photo.jpg", int.MaxValue)]
        public void D7_OneImageOrder(string path, int rank) => Assert.Equal(rank, ImageOrder.Rank(path));

        [Fact]
        public void D7_ReportEntry_Editor_AndExcel_UseTheSameOrder()
        {
            var shuffled = new[] { @"C:\x\L22.jpg", @"C:\x\zz.jpg", @"C:\x\L7.jpg", @"C:\x\L17H.jpg", @"C:\x\L17.jpg" };
            Assert.Equal(new[] { @"C:\x\L7.jpg", @"C:\x\L17H.jpg", @"C:\x\L17.jpg", @"C:\x\L22.jpg", @"C:\x\zz.jpg" },
                         ImageOrder.Sort(shuffled, p => p).ToArray());
            Assert.Equal(44, ExcelReportService.CellMap.Count);
            Assert.Equal("I13", ExcelReportService.CellMap["L7"]);       // first template row = first picture
            Assert.Equal("D13", ExcelReportService.CellMap["R7"]);
        }

        [Theory]
        [InlineData("a.dcm", true)]
        [InlineData("a.DICOM", true)]
        [InlineData("a.jpg", false)]
        [InlineData(null, false)]
        public void DicomExtension_TheAppAndTheDetectorAgree(string path, bool dicom)
        {
            Assert.Equal(dicom, PictureRenderer.IsDicom(path));
            Assert.Equal(dicom, FodDetector.IsDicomPath(path));
        }

        sealed class Probe : BaseViewModel
        {
            string _name;
            public string Name { get => _name; set => SetField(ref _name, value); }
        }

        [Fact]
        public void D6_SetField_NotifiesOnlyOnChange()
        {
            var p = new Probe();
            var raised = new List<string>();
            p.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            p.Name = "a";
            p.Name = "a";
            p.Name = "b";
            Assert.Equal(new[] { "Name", "Name" }, raised);
        }

        [Fact]
        public void D6_EditorDetailSetters_MarkUnsaved_AndRenameTheProject()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("d6"), "L7.jpg", 80, 80, SKColors.Gray);
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", img);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector);
                var raised = new List<string>();
                vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
                vm.ReportTailNumber = "T-NEW";
                Assert.True(vm.IsDirty);
                Assert.Contains("T-NEW", vm.ProjectName);
                Assert.Contains(nameof(vm.ReportTailNumber), raised);
                Assert.Contains(nameof(vm.ProjectName), raised);
                vm.ReportReason = "check";
                Assert.Equal("check", vm.ReportReason);
                vm.BrightnessValue = 0.3f;
                Assert.Equal(0.3f, vm.BrightnessValue);
                vm.Dispose();
                ReportService.Instance.DeleteReport(r);
            }, 120000);
        }

        [Fact]
        public void R2L7_TooLongOption_IsRefusedWhenAdded()
        {
            Sta.Run(() =>
            {
                string longType = new string('X', OptionsService.MaxOptionLength + 1);
                OptionsService.Instance.AddAircraftType(longType);
                Assert.DoesNotContain(longType, OptionsService.Instance.Options.AircraftTypes);
                string ok = Uniq("F");
                OptionsService.Instance.AddAircraftType(ok);
                Assert.Contains(ok, OptionsService.Instance.Options.AircraftTypes);
                OptionsService.Instance.DeleteAircraftType(ok);
            });
        }

        [Fact]
        public void Hygiene_EditorViewModel_IsSplitByConcern()
        {
            string dir = Path.Combine(RepoRoot(), "MyUserApp", "ViewModels");
            foreach (var part in new[] { "Export", "Detection", "Interaction" })
                Assert.True(File.Exists(Path.Combine(dir, $"ImageEditorViewModel.{part}.cs")), part);
            Assert.True(File.ReadAllLines(Path.Combine(dir, "ImageEditorViewModel.cs")).Length < 1200);
            // no obsolete Skia calls left
            foreach (var f in Directory.GetFiles(Path.Combine(RepoRoot(), "MyUserApp"), "*.cs", SearchOption.AllDirectories))
                Assert.DoesNotContain("PostConcat(ref", File.ReadAllText(f));
        }

        static string RepoRoot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "MyUserApp.sln"))) d = d.Parent;
            return d!.FullName;
        }
    }
}
