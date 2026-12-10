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
    /// <summary>R4-H1, H3, H6, M10, R2-M3, L3: "No, don't save" means no, and "unsaved changes" means unsaved.</summary>
    public class EditorStateTests
    {
        readonly ITestOutputHelper _out;
        public EditorStateTests(ITestOutputHelper o) { _out = o; Seams.Reset(); RecycleBin.Override = p => { File.Delete(p); return null; }; }

        [Fact]
        public void R4H1_NoDontSave_AfterMovingACircle_LeavesTheReportUnchanged()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("nosave"), "L7.jpg", W, H, SKColors.Gray);
                var r = ReportWith(img, Circle(AuthorType.Inspector, 0.4, 0.4, 50));
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                Drag(vm, ImageToScreen(vm, 0.4, 0.4), ImageToScreen(vm, 0.7, 0.7));
                Assert.True(vm.IsDirty);
                Seams.NextBoxResults.Enqueue(MessageBoxResult.No);
                Assert.True(await vm.CanCloseAsync());
                var stored = r.AnnotationsByImage[img][0];
                Assert.Equal(0.4, stored.CenterX, 3);
                Assert.Equal(0.4, stored.CenterY, 3);
            });
        }

        [Fact]
        public void R4H1_SaveThenResizeThenNoDontSave_KeepsTheSavedGeometry()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("save-resize"), "L7.jpg", W, H, SKColors.Gray);
                var r = ReportWith(img);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                Drag(vm, ImageToScreen(vm, 0.5, 0.5), ImageToScreen(vm, 0.55, 0.5));      // draw r = 50 px
                Assert.True(await vm.SaveAsync());
                Assert.False(vm.IsDirty);
                double savedR = r.AnnotationsByImage[img][0].Radius;
                Drag(vm, ImageToScreen(vm, 0.55, 0.5), ImageToScreen(vm, 0.65, 0.5));      // grab the rim, make it bigger
                Assert.True(vm.IsDirty);
                Assert.Equal(savedR, r.AnnotationsByImage[img][0].Radius, 6);              // the saved report is not the editor's
                Seams.NextBoxResults.Enqueue(MessageBoxResult.No);
                await vm.CanCloseAsync();
                Assert.Equal(savedR, r.AnnotationsByImage[img][0].Radius, 6);
            });
        }

        [Fact]
        public void H3_Brightness_OnAnImageWithSavedAdjustments_NoDontSave_DoesNotLeak()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("h3"), "L7.jpg", 300, 300, SKColors.Gray);
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", img);
                r.AdjustmentsByImage[img] = new ImageAdjustmentModel { Brightness = 0.1f, Contrast = 1f };
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 500, 500);
                vm.BrightnessValue = 0.5f;
                Assert.Equal(0.1f, r.AdjustmentsByImage[img].Brightness, 3);
                Seams.NextBoxResults.Enqueue(MessageBoxResult.No);
                await vm.CanCloseAsync();
                Assert.Equal(0.1f, r.AdjustmentsByImage[img].Brightness, 3);
            });
        }

        [Fact]
        public void H3_MetadataAndAddedImages_NoDontSave_DoNotLeak_CopyRecycled()
        {
            Sta.Run(async () =>
            {
                var start = Img.Make(Img.NewDir("h3b"), "L8.jpg", 300, 300, SKColors.Gray);
                var extra = Img.Make(Img.NewDir("h3b-user"), "L7.jpg", 300, 300, SKColors.Gray);
                var r = Report("F-15", "N100", "L", "inspector1", "verifier1", start);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 500, 500);
                vm.ReportTailNumber = "CHANGED";
                Seams.NextOpenFiles = new[] { extra };
                vm.AddImagesCommand.Execute(null);
                string copy = vm.ImageThumbnails.Single(t => Path.GetFileName(t.FilePath) == "L7.jpg").FilePath;
                Assert.True(File.Exists(copy));
                Assert.Equal("N100", r.TailNumber);
                Assert.Single(r.ImagePaths);
                Seams.NextBoxResults.Enqueue(MessageBoxResult.No);
                await vm.CanCloseAsync();
                ReportService.Instance.AddReport(Report("F-16", Uniq("T"), "R", "a", "b"));   // any later save of the file
                Assert.Equal("N100", r.TailNumber);
                Assert.Equal(new[] { start }, r.ImagePaths);
                Assert.False(File.Exists(copy), "the unsaved Add Images copy is left behind");
                Assert.True(File.Exists(extra));
            });
        }

        [Fact]
        public void H6_Undo_DoesNotClearDirty_WhenOtherUnsavedChangesExist()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("h6"), "L7.jpg", W, H, SKColors.Gray);
                var r = ReportWith(img);
                r.ImageStatuses[img] = ImageItemModel.Unserviceable;      // M5: toggling twice comes back to a marked status
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                vm.BrightnessValue = 0.3f;
                vm.ImageThumbnails[0].ToggleStatusCommand.Execute(null);
                Drag(vm, ImageToScreen(vm, 0.5, 0.5), ImageToScreen(vm, 0.6, 0.5));
                vm.UndoCommand.Execute(null);
                Assert.True(vm.IsDirty);
                // back to exactly what was saved: no unsaved changes
                vm.BrightnessValue = 0f;
                vm.ImageThumbnails[0].ToggleStatusCommand.Execute(null);
                Assert.False(vm.IsDirty);
            });
        }

        [Fact]
        public void H6_MoveThenUndo_IsClean_RedoIsDirty()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("h6b"), "L7.jpg", W, H, SKColors.Gray);
                var r = ReportWith(img, Circle(AuthorType.Inspector, 0.5, 0.5, 60));
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                Drag(vm, ImageToScreen(vm, 0.5, 0.5), ImageToScreen(vm, 0.6, 0.6));
                Assert.True(vm.IsDirty);
                vm.UndoCommand.Execute(null);
                Assert.False(vm.IsDirty);
                vm.RedoCommand.Execute(null);
                Assert.True(vm.IsDirty);
            });
        }

        [Fact]
        public void M10_AfterNoDontSave_ClosingAgainDoesNotAskAgain()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("m10"), "L7.jpg", 300, 300, SKColors.Gray);
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", img);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 500, 500);
                vm.ReportReason = "changed";
                Seams.NextBoxResults.Enqueue(MessageBoxResult.No);
                Assert.True(await vm.CanCloseAsync());
                int boxes = Seams.Boxes.Count;
                Assert.False(vm.IsDirty);
                Assert.True(await vm.CanCloseAsync());
                Assert.Equal(boxes, Seams.Boxes.Count);
            });
        }

        [Fact]
        public void R2M3_DeleteImage_DoesNotSaveOtherPendingEdits_AndNoBringsItBack()
        {
            Sta.Run(async () =>
            {
                var dir = Img.NewDir("r2m3");
                var a = Img.Make(dir, "L7.jpg", 300, 300, SKColors.Gray);
                var b = Img.Make(dir, "L8.jpg", 300, 300, SKColors.Gray);
                var r = Report("F-15", "N1", "L", "inspector1", "verifier1", a, b);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 500, 500);
                vm.ReportTailNumber = "UNSAVED";
                Seams.NextBoxResults.Enqueue(MessageBoxResult.Yes);
                await Priv.CallAsync(vm, "DeleteSelectedImageAsync");
                Assert.Single(vm.ImageThumbnails);
                Assert.True(vm.IsDirty);
                Assert.Equal("N1", r.TailNumber);
                Assert.Equal(2, r.ImagePaths.Count);
                Seams.NextBoxResults.Enqueue(MessageBoxResult.No);
                await vm.CanCloseAsync();
                Assert.Equal(2, vm.ImageThumbnails.Count);
                Assert.Equal(new[] { a, b }, r.ImagePaths);
            });
        }

        [Fact]
        public void L3_Rotation_IsNotAnUnsavedChange()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("l3"), "L7.jpg", 300, 300, SKColors.Gray);
                var vm = await OpenEditor(Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", img), User("inspector1"), AuthorType.Inspector, 500, 500);
                vm.RotateRightCommand.Execute(null);
                Assert.False(vm.IsDirty);
            });
        }

        [Fact]
        public void R4H1_SaveFails_EditorStaysUnsaved_ReportUnchanged()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("savefail"), "L7.jpg", 300, 300, SKColors.Gray);
                var r = Report("F-15", "N1", "L", "inspector1", "verifier1", img);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 500, 500);
                vm.ReportTailNumber = "NEW";
                File.SetAttributes(AppPaths.Reports, FileAttributes.ReadOnly);
                try
                {
                    Assert.False(await vm.SaveAsync());
                    Assert.True(vm.IsDirty);
                    Assert.Equal("N1", r.TailNumber);
                    Seams.NextBoxResults.Enqueue(MessageBoxResult.Yes);           // "save?" Yes, and the save fails again
                    Assert.False(await vm.CanCloseAsync());                       // the editor stays open
                }
                finally { File.SetAttributes(AppPaths.Reports, FileAttributes.Normal); }
            });
        }

        [Fact]
        public void CopyFrom_CopiesEveryProperty()
        {
            var a = Report("F-15", "N1", "L", "x", "y", "p.jpg");
            a.Reason = "r"; a.TestDate = "2026-01-01"; a.CreationDate = new DateTime(2020, 1, 1); a.LastModifiedDate = new DateTime(2021, 1, 1);
            a.ImageStatuses["p.jpg"] = "s"; a.AnnotationsByImage["p.jpg"] = new() { new AnnotationModel { CenterX = 0.3 } };
            a.AdjustmentsByImage["p.jpg"] = new ImageAdjustmentModel { Brightness = 0.2f };
            var b = new InspectionReportModel();
            b.CopyFrom(a);
            foreach (var prop in typeof(InspectionReportModel).GetProperties())
                Assert.Equal(System.Text.Json.JsonSerializer.Serialize(prop.GetValue(a)), System.Text.Json.JsonSerializer.Serialize(prop.GetValue(b)));
            Assert.NotSame(a.AnnotationsByImage["p.jpg"][0], b.AnnotationsByImage["p.jpg"][0]);
        }
    }
}
