using MyUserApp.Models;
using MyUserApp.Services;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;
using static MyUserApp.Tests.TestData;

namespace MyUserApp.Tests
{
    /// <summary>R4-H4 / H4: the picture on screen is always the selected one.</summary>
    public class ImageLoadTests
    {
        readonly ITestOutputHelper _out;
        public ImageLoadTests(ITestOutputHelper o) { _out = o; Seams.Reset(); }

        [Fact]
        public void R4H4_SwitchingImagesQuickly_ShowsTheSelectedPicture()
        {
            Sta.Run(async () =>
            {
                var dir = Img.NewDir("race");
                var big = Img.Make(dir, "L7.jpg", 7000, 7000, SKColors.Red);
                var small = Img.Make(dir, "L8.jpg", 400, 300, SKColors.Blue);
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", small, big);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                int bad = 0;
                for (int i = 0; i < 5; i++)
                {
                    vm.SelectedImage = vm.ImageThumbnails[1];   // big: slow decode
                    await Task.Delay(1);
                    vm.SelectedImage = vm.ImageThumbnails[0];   // small: fast decode
                    await Task.Delay(2500);
                    var bmp = Priv.Get<SKBitmap>(vm, "_currentBitmap");
                    if (bmp == null || bmp.Width != 400) bad++;
                    Assert.Same(Priv.Get<Dictionary<string, System.Collections.ObjectModel.ObservableCollection<AnnotationModel>>>(vm, "_sessionAnnotations")[small], vm.CurrentAnnotations);
                }
                _out.WriteLine($"{bad}/5 quick switches left the wrong picture on screen");
                Assert.Equal(0, bad);
            }, 120000);
        }

        [SkippableFact]
        public void R4H4_DetectorIsHandedTheSelectedPicturesFile()
        {
            Skip.IfNot(HaveSamples, "FOD_SAMPLES not set");
            Sta.Run(async () =>
            {
                var a = CopySample(PlainSample, "L7.dcm");
                var b = CopySample(CirclesSample, "L8.dcm");
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", a, b);
                var vm = await OpenEditor(r, User("inspector1"), AuthorType.Inspector, 600, 600);
                for (int i = 0; i < 3; i++)
                {
                    vm.SelectedImage = vm.ImageThumbnails[1];
                    vm.SelectedImage = vm.ImageThumbnails[0];
                    vm.SelectedImage = vm.ImageThumbnails[1];
                    await Sta.WaitUntil(() => Priv.Get<SKBitmap>(vm, "_currentBitmap") != null, 30000);
                    await Task.Delay(500);
                    var loaded = Priv.Get<(string Path, FellowOakDicom.DicomFile File)?>(vm, "_loadedDicom");
                    Assert.NotNull(loaded);
                    Assert.Equal(b, loaded.Value.Path);
                    Assert.Equal(b, loaded.Value.File.File.Name);
                }
            }, 120000);
        }

        [Fact]
        public void C1ext_MissingPicture_SaysSo_CirclesKept()
        {
            Sta.Run(async () =>
            {
                var gone = Path.Combine(Img.NewDir("gone"), "L7.jpg");
                var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", gone);
                r.AnnotationsByImage[gone] = new() { new AnnotationModel { CenterX = 0.5, CenterY = 0.5, Radius = 0.1 } };
                var vm = new MyUserApp.ViewModels.ImageEditorViewModel(r, User("inspector1"), AuthorType.Inspector);
                await vm.InitializeAsync();
                await Sta.WaitUntil(() => vm.StatusNotice != "", 5000);
                _out.WriteLine(vm.StatusNotice);
                Assert.Contains("L7.jpg can't be shown: the file is missing", vm.StatusNotice);
                Assert.Single(vm.CurrentAnnotations);
                Assert.Empty(Seams.Boxes);
            });
        }
    }
}
