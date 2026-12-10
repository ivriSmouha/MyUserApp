using MyUserApp.DicomAnnotations;
using MyUserApp.Models;
using MyUserApp.Services;
using MyUserApp.ViewModels;
using MyUserApp.ViewModels.Commands;
using SkiaSharp;
using System.Collections.ObjectModel;
using System.Windows;
using Xunit;
using Xunit.Abstractions;
using static MyUserApp.Tests.EditorHelpers;
using static MyUserApp.Tests.TestData;

namespace MyUserApp.Tests
{
    /// <summary>
    /// QA round 4, the editor side of detection: R4-H2 (warnings shown and kept), R4-M4 (progress, Cancel, other
    /// pictures usable, undo per picture, close asks once), R4-M1 (Detect again keeps adjusted AI circles), R4-M2
    /// (adjusted AI circles are marked, also in the DICOM layer).
    /// </summary>
    public class DetectionTests
    {
        readonly ITestOutputHelper _out;
        public DetectionTests(ITestOutputHelper o) { _out = o; Seams.Reset(); RecycleBin.Override = p => { File.Delete(p); return null; }; }

        static Dictionary<string, ObservableCollection<AnnotationModel>> Session(ImageEditorViewModel vm) =>
            Priv.Get<Dictionary<string, ObservableCollection<AnnotationModel>>>(vm, "_sessionAnnotations");

        static async Task WaitDetect(ImageEditorViewModel vm, int ms = 300000) => await Sta.WaitUntil(() => !vm.IsAiLoading, ms);

        // ---------------- R4-M2: adjusted AI circles ----------------

        [Fact]
        public void R4M2_MovedAiCircle_StaysAi_RecordsWhoAndTheOriginal_UndoTakesItBack()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("ai-move"), "L7.jpg", W, H, SKColors.Gray);
                var r = ReportWith(img, Circle(AuthorType.AI, 0.5, 0.5, 60));
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                var c = vm.CurrentAnnotations[0];
                Drag(vm, ImageToScreen(vm, 0.5, 0.5), ImageToScreen(vm, 0.6, 0.55));
                Assert.Equal(AuthorType.AI, c.Author);
                Assert.Equal("inspector1", c.AdjustedBy);
                Assert.NotNull(c.AiOriginal);
                Assert.Equal(0.5, c.AiOriginal.CenterX, 6);
                Assert.Contains("adjusted by inspector1", vm.SelectedAnnotationInfo);

                var ell = FodDetectionService.ToEllipses(vm.CurrentAnnotations, 3520, 4318);
                Assert.Equal("255 0 0", ell[0].Color);
                Assert.Equal("inspector1", ell[0].AdjustedBy);
                string xml = DicomAnnotationLayer.EllipseXml(ell[0], 4318);
                _out.WriteLine(xml);
                Assert.StartsWith("<EllipseAnnotation AdjustedBy=\"inspector1\">", xml);

                vm.UndoCommand.Execute(null);
                Assert.Null(c.AdjustedBy);
                Assert.Null(c.AiOriginal);
                Assert.False(vm.IsDirty);
            });
        }

        [Fact]
        public void R4M2_UnchangedCircles_KeepTheVendorBytes_AdjustedByRoundTrips_HebrewToo()
        {
            var plain = new ImageEllipse(100, 200, 30, 30, 0, "255 0 0");
            Assert.StartsWith("<EllipseAnnotation><Color>", DicomAnnotationLayer.EllipseXml(plain, 4318));
            var adjusted = plain with { AdjustedBy = "אילן & <co>" };
            string layer = DicomAnnotationLayer.BuildLayer(null, new[] { plain, adjusted }, 4318);
            var bytes = DicomAnnotationLayer.Encode(layer);
            var back = DicomAnnotationLayer.ParseEllipses(System.Text.Encoding.Latin1.GetString(bytes), 4318);
            Assert.Null(back[0].AdjustedBy);
            Assert.Equal("אילן & <co>", back[1].AdjustedBy);
            Assert.Equal(plain.Cx, back[1].Cx, 2);
        }

        [Fact]
        public void R4M2_AdjustedCircle_IsSavedInTheReport()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("ai-save"), "L7.jpg", W, H, SKColors.Gray);
                var r = ReportWith(img, Circle(AuthorType.AI, 0.5, 0.5, 60));
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                Drag(vm, ImageToScreen(vm, 0.5, 0.5), ImageToScreen(vm, 0.6, 0.55));
                Assert.True(await vm.SaveAsync());
                ReportService.Instance.Reload();
                var saved = ReportService.Instance.GetAllReports().Single(x => x.ReportId == r.ReportId).AnnotationsByImage[img][0];
                Assert.Equal("inspector1", saved.AdjustedBy);
                Assert.Equal(0.5, saved.AiOriginal.CenterY, 6);
            });
        }

        // ---------------- R4-M1: Detect again ----------------

        [Fact]
        public void R4M1_DetectAgain_KeepsAiCirclesTheInspectorAdjusted_AndDoesNotDuplicateThem()
        {
            Sta.Run(async () =>
            {
                var img = Img.Make(Img.NewDir("redetect"), "L7.jpg", W, H, SKColors.Gray);
                var r = ReportWith(img, Circle(AuthorType.AI, 0.5, 0.5, 60), Circle(AuthorType.AI, 0.2, 0.2, 40));
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                var moved = vm.CurrentAnnotations[0];
                Drag(vm, ImageToScreen(vm, 0.5, 0.5), ImageToScreen(vm, 0.6, 0.6));       // onto the real FOD
                var fresh = new[]
                {
                    Circle(AuthorType.AI, 0.6, 0.6, 50),     // the same object found again: inside the kept circle
                    Circle(AuthorType.AI, 0.8, 0.3, 50),     // a new one
                };
                var cmd = new ReplaceAiAnnotationsCommand(vm.CurrentAnnotations, fresh, (double)H / W);
                cmd.Execute();
                _out.WriteLine(string.Join(", ", vm.CurrentAnnotations.Select(a => $"({a.CenterX:0.00},{a.CenterY:0.00}) {a.AdjustedBy}")));
                Assert.Contains(moved, vm.CurrentAnnotations);
                Assert.Equal(2, vm.CurrentAnnotations.Count);             // kept + the new one; the untouched old one replaced
                Assert.Equal(1, cmd.KeptCount);
                Assert.Equal(1, cmd.AddedCount);
                cmd.UnExecute();
                Assert.Equal(2, vm.CurrentAnnotations.Count);
                Assert.Contains(vm.CurrentAnnotations, a => a.CenterX == 0.2);
            });
        }

        // ---------------- R4-M4: undo per picture ----------------

        [Fact]
        public void R4M4_UndoHistory_StaysWithItsPicture()
        {
            Sta.Run(async () =>
            {
                var dir = Img.NewDir("hist");
                var a = Img.Make(dir, "L7.jpg", W, H, SKColors.Gray);
                var b = Img.Make(dir, "L8.jpg", W, H, SKColors.Gray);
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", a, b);
                r.AnnotationsByImage[a] = new() { Circle(AuthorType.Inspector, 0.5, 0.5, 60) };
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                Drag(vm, ImageToScreen(vm, 0.5, 0.5), ImageToScreen(vm, 0.6, 0.6));
                Assert.True(vm.UndoCommand.CanExecute(null));
                vm.SelectedImage = vm.ImageThumbnails[1];
                await Sta.WaitUntil(() => Priv.Get<SKBitmap>(vm, "_currentBitmap") != null, 10000);
                Assert.False(vm.UndoCommand.CanExecute(null));            // L8 has its own (empty) history
                vm.SelectedImage = vm.ImageThumbnails[0];
                await Sta.WaitUntil(() => Priv.Get<SKBitmap>(vm, "_currentBitmap") != null, 10000);
                Assert.True(vm.UndoCommand.CanExecute(null));             // L7's move is still undoable
                vm.UndoCommand.Execute(null);
                Assert.Equal(0.5, vm.CurrentAnnotations[0].CenterX, 6);
                Assert.False(vm.IsDirty);
            });
        }

        // ---------------- with the real detector (sample DICOMs) ----------------

        [SkippableFact]
        public void R4M4_SwitchingImageDuringDetect_ResultLandsOnTheAnalysedImage_UndoableThere_OverlayOnlyThere()
        {
            Skip.IfNot(HaveSamples, "FOD_SAMPLES not set");
            Sta.Run(async () =>
            {
                var a = CopySample(CirclesSample, "L7.dcm");
                var b = CopySample(PlainSample, "L8.dcm");
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", a, b);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                await FodDetectionService.Instance.WarmUpAsync();
                vm.RunAiAnalysisCommand.Execute(null);
                Assert.True(vm.IsAiOverlayVisible);
                Assert.False(vm.RunAiAnalysisCommand.CanExecute(null));
                Assert.Contains("Detecting FOD in L7.dcm", vm.AiProgressText);
                vm.SelectedImage = vm.ImageThumbnails[1];
                Assert.False(vm.IsAiOverlayVisible);                       // L8 is usable meanwhile
                await WaitDetect(vm);
                var onA = Session(vm)[a];
                _out.WriteLine($"L7: {onA.Count(x => x.Author == AuthorType.AI)} AI circles; status '{vm.AiStatusText}'");
                Assert.True(onA.Count(x => x.Author == AuthorType.AI) > 0);
                Assert.All(onA.Where(x => x.Author == AuthorType.AI), x => Assert.NotNull(x.Score));
                Assert.Empty(vm.CurrentAnnotations);
                Assert.StartsWith("L7.dcm: Detected", vm.AiStatusText);
                vm.SelectedImage = vm.ImageThumbnails[0];
                await Sta.WaitUntil(() => ReferenceEquals(vm.CurrentAnnotations, onA), 30000);
                Assert.True(vm.UndoCommand.CanExecute(null));
                vm.UndoCommand.Execute(null);
                Assert.Equal(0, onA.Count(x => x.Author == AuthorType.AI));
            }, 400000);
        }

        [SkippableFact]
        public void R4M4_Cancel_StopsTheRun_NothingChanges()
        {
            Skip.IfNot(HaveSamples, "FOD_SAMPLES not set");
            Sta.Run(async () =>
            {
                var a = CopySample(CirclesSample, "L7.dcm");
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", a);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                await FodDetectionService.Instance.WarmUpAsync();
                vm.RunAiAnalysisCommand.Execute(null);
                Assert.True(vm.CancelDetectCommand.CanExecute(null));
                vm.CancelDetectCommand.Execute(null);
                await WaitDetect(vm);
                _out.WriteLine(vm.AiStatusText);
                Assert.Contains("cancelled", vm.AiStatusText);
                Assert.Empty(vm.CurrentAnnotations);
                Assert.False(vm.IsDirty);
                Assert.Empty(Seams.Boxes);
                // and the detector still works
                vm.RunAiAnalysisCommand.Execute(null);
                await WaitDetect(vm);
                Assert.NotEmpty(vm.CurrentAnnotations);
            }, 400000);
        }

        [SkippableFact]
        public void R4M4_FinishWhileDetecting_AsksOnce_NoKeepsWorking_YesStops()
        {
            Skip.IfNot(HaveSamples, "FOD_SAMPLES not set");
            Sta.Run(async () =>
            {
                var a = CopySample(CirclesSample, "L7.dcm");
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", a);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                bool finished = false;
                vm.OnFinished += () => finished = true;
                await FodDetectionService.Instance.WarmUpAsync();
                vm.RunAiAnalysisCommand.Execute(null);
                Seams.NextBoxResults.Enqueue(MessageBoxResult.No);
                vm.FinishEditingCommand.Execute(null);
                await Task.Delay(100);
                Assert.False(finished);
                Assert.Contains("still running", Seams.Boxes.Last().Text);
                Seams.NextBoxResults.Enqueue(MessageBoxResult.Yes);
                vm.FinishEditingCommand.Execute(null);
                await Sta.WaitUntil(() => finished, 10000);
                await WaitDetect(vm);
                Assert.Equal(2, Seams.Boxes.Count);                         // nothing else asked
                Assert.False(r.AnnotationsByImage.TryGetValue(a, out var l) && l.Any(x => x.Author == AuthorType.AI));
            }, 400000);
        }

        [SkippableFact]
        public void R4H2_Warnings_AreShown_AndKeptWithTheReport()
        {
            Skip.IfNot(HaveSamples, "FOD_SAMPLES not set");
            Sta.Run(async () =>
            {
                var a = CopySample(PlainSample, "X1.dcm");                  // part can't be read from the name
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", a);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                vm.RunAiAnalysisCommand.Execute(null);
                await WaitDetect(vm);
                _out.WriteLine(vm.AiStatusText);
                Assert.Contains("⚠ Part not recognised", vm.AiStatusText);
                Assert.True(await vm.SaveAsync());
                Assert.Contains(r.AiNotesByImage[a], n => n.Contains("Part not recognised"));
                // a reviewer opening the report later sees them
                var vm2 = await OpenEditor(r, User("verifier1"), AuthorType.Verifier, 600, 600);
                Assert.Contains("Part not recognised", vm2.AiStatusText);
                // the score of a selected AI circle
                var ai = vm2.CurrentAnnotations.First(x => x.Author == AuthorType.AI);
                vm2.StartInteraction(ImageToScreen(vm2, ai.CenterX, ai.CenterY).X, ImageToScreen(vm2, ai.CenterX, ai.CenterY).Y, false);
                vm2.EndInteraction(ImageToScreen(vm2, ai.CenterX, ai.CenterY).X, ImageToScreen(vm2, ai.CenterX, ai.CenterY).Y);
                _out.WriteLine(vm2.SelectedAnnotationInfo);
                Assert.Matches(@"AI alarm, score 0\.\d{3}", vm2.SelectedAnnotationInfo);
            }, 400000);
        }
    }
}
