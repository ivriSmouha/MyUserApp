using MyUserApp.Models;
using MyUserApp.Services;
using MyUserApp.ViewModels;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;
using static MyUserApp.Tests.TestData;

namespace MyUserApp.Tests
{
    /// <summary>C2: Delete image removes it from the report, deletes only the app's own copy (to the Recycle Bin).</summary>
    public class DeleteImageTests
    {
        readonly ITestOutputHelper _out;
        public DeleteImageTests(ITestOutputHelper o) { _out = o; Seams.Reset(); }

        /// <summary>Records what would go to the Recycle Bin, and deletes it (the real bin is left alone by tests).</summary>
        static List<string> FakeBin()
        {
            var sent = new List<string>();
            RecycleBin.Override = p => { sent.Add(p); File.Delete(p); return null; };
            return sent;
        }

        [Fact]
        public void C2_DeleteImage_AddedFromOutside_DeletesOnlyTheAppsCopy_ToTheRecycleBin()
        {
            var bin = FakeBin();
            Sta.Run(async () =>
            {
                var start = Img.Make(Img.NewDir("c2"), "L8.jpg", 300, 300, SKColors.Gray);
                var userPhoto = Img.Make(Img.NewDir("c2-user-pictures"), "L7.jpg", 300, 300, SKColors.Gray);
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", start);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 500, 500);
                Seams.NextOpenFiles = new[] { userPhoto };
                vm.AddImagesCommand.Execute(null);
                var copy = vm.ImageThumbnails.First(t => Path.GetFileName(t.FilePath) == "L7.jpg").FilePath;
                Assert.NotEqual(userPhoto, copy);
                vm.SelectedImage = vm.ImageThumbnails.First(t => t.FilePath == copy);
                await Task.Delay(300);
                Seams.NextBoxResults.Enqueue(System.Windows.MessageBoxResult.Yes);
                await Priv.CallAsync(vm, "DeleteSelectedImageAsync");
                Assert.Empty(bin);                                   // the copy goes when the report is saved (R2-M3)
                Assert.True(await vm.SaveAsync());
                Assert.True(File.Exists(userPhoto), "the user's original was deleted");
                Assert.Contains(copy, bin);
                Assert.DoesNotContain(vm.ImageThumbnails, t => t.FilePath == copy);
                Assert.Equal("", vm.StatusNotice);
            });
        }

        [Fact]
        public void C2_DeleteImage_LegacyOrPlantedPath_OutsideTheReportFolder_IsRemovedFromTheReport_FileLeftInPlace()
        {
            var bin = FakeBin();
            Sta.Run(async () =>
            {
                // a report saved by the earlier version, whose "Add Images" stored the user's own path
                var userPhoto = Img.Make(Img.NewDir("c2-legacy-user-pictures"), "L7.jpg", 300, 300, SKColors.Gray);
                var other = Img.Make(Img.NewDir("c2-legacy"), "L8.jpg", 300, 300, SKColors.Gray);
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", userPhoto, other);
                ReportService.Instance.AddReport(r);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 500, 500);
                Seams.NextBoxResults.Enqueue(System.Windows.MessageBoxResult.Yes);
                int boxesBefore = Seams.Boxes.Count;
                await Priv.CallAsync(vm, "DeleteSelectedImageAsync");
                _out.WriteLine("note: " + vm.StatusNotice);
                Assert.True(File.Exists(userPhoto));
                Assert.Empty(bin);
                Assert.DoesNotContain(vm.ImageThumbnails, t => t.FilePath == userPhoto);
                Assert.Equal($"Removed from the report; original file left in place: {userPhoto}", vm.StatusNotice);
                // the note is not one more box to click away
                Assert.DoesNotContain(Seams.Boxes.Skip(boxesBefore), b => b.Text.Contains("original file left in place"));
            });
        }

        [Fact]
        public void C2_RemoveImageFile_MalformedOrMissingPath_DoesNothing()
        {
            var bin = FakeBin();
            Assert.Null(ImageEditorViewModel.RemoveImageFile(null));
            Assert.Null(ImageEditorViewModel.RemoveImageFile(Path.Combine(Img.NewDir("gone"), "missing.jpg")));
            Assert.Null(ImageEditorViewModel.RemoveImageFile("bad\0path"));
            Assert.Empty(bin);
        }
    }
}
