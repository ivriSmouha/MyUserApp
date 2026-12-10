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
    /// <summary>Low issues: R2-L5, R2-L1, R2-L4, L9, L5.</summary>
    public class LowTests
    {
        readonly ITestOutputHelper _out;
        public LowTests(ITestOutputHelper o) { _out = o; Seams.Reset(); }

        [Fact]
        public void R2L5_HubNext_NeverGoesPastTheLastPicture()
        {
            Sta.Run(() =>
            {
                var dir = Img.NewDir("r2l5");
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1",
                               Img.Make(dir, "L7.jpg", 40, 40, SKColors.Red), Img.Make(dir, "L8.jpg", 40, 40, SKColors.Blue));
                var user = User("inspector1");
                var hub = new ProjectHubViewModel(user);
                hub.SelectedProject = new ProjectDisplayViewModel(r, user);
                for (int i = 0; i < 5; i++) Priv.Call(hub, "ShowNextImage", new object[] { null });
                Assert.Equal(1, Priv.Get<int>(hub, "_currentImageIndex"));
                for (int i = 0; i < 5; i++) Priv.Call(hub, "ShowPreviousImage", new object[] { null });
                Assert.Equal(0, Priv.Get<int>(hub, "_currentImageIndex"));
            });
        }

        [Fact]
        public void R2L1_UndoOfASelectedCircle_ClearsTheSelection_RedoStillWorks()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("r2l1"), "L7.jpg", W, H, SKColors.Gray);
                var vm = await OpenEditor(ReportWith(img), User("inspector1"), AuthorType.Inspector, 600, 600);
                Drag(vm, ImageToScreen(vm, 0.5, 0.5), ImageToScreen(vm, 0.6, 0.5));        // draw (and select) a circle
                Assert.NotNull(vm.SelectedAnnotation);
                vm.UndoCommand.Execute(null);
                Assert.Null(vm.SelectedAnnotation);                                         // no ghost
                vm.DeleteSelectedAnnotation();                                              // nothing to delete
                vm.RedoCommand.Execute(null);
                Assert.Single(vm.CurrentAnnotations);                                       // Redo was not destroyed
            });
        }

        [Fact]
        public void R2L4_Creator_OpensInTheRoleTheReportGivesThem()
        {
            Sta.Run(async () =>
            {
                var main = new MainViewModel();
                var img = Img.Make(Img.NewDir("r2l4"), "L7.jpg", 40, 40, SKColors.Gray);
                var asVerifier = Report("F-15", Uniq("T"), "L", "someone", "inspector1", img);
                await (Task)Priv.Call(main, "OnReportSubmissionSucceededAsync", asVerifier, User("inspector1"));
                var editor = Assert.IsType<ImageEditorViewModel>(main.CurrentView);
                Assert.Equal(AuthorType.Verifier, editor.ActiveRole);
                editor.Dispose();

                var notAssigned = Report("F-15", Uniq("T"), "L", "someone", "other", img);
                await (Task)Priv.Call(main, "OnReportSubmissionSucceededAsync", notAssigned, User("inspector1"));
                Assert.IsType<ProjectHubViewModel>(main.CurrentView);
                Assert.Contains(Seams.Boxes, b => b.Caption == "Report created");
            });
        }

        [Fact]
        public void L9_UserNames_MatchIgnoringCaseAndSpaces_Everywhere()
        {
            var r = Report("F-15", "T1", "L", "Inspector1 ", "VERIFIER1", @"C:\x\L7.jpg");
            var asInspector = new ProjectDisplayViewModel(r, User("inspector1"));
            Assert.Equal(AuthorType.Inspector, asInspector.CurrentUserRole);
            var asVerifier = new ProjectDisplayViewModel(r, User("verifier1"));
            Assert.Equal(AuthorType.Verifier, asVerifier.CurrentUserRole);
        }

        [Fact]
        public void L5_AdminOptions_BlankOrDuplicateValues_AreNotAdded()
        {
            var before = OptionsService.Instance.Options.Reasons.Count;
            OptionsService.Instance.AddReason("   ");
            Assert.Equal(before, OptionsService.Instance.Options.Reasons.Count);
            string v = Uniq("Reason");
            OptionsService.Instance.AddReason("  " + v + " ");
            OptionsService.Instance.AddReason(v.ToUpperInvariant());
            Assert.Single(OptionsService.Instance.Options.Reasons, x => x.Equals(v, StringComparison.OrdinalIgnoreCase));
            OptionsService.Instance.DeleteReason(v);
        }
    }
}
