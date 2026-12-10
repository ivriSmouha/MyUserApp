using MyUserApp.Models;
using MyUserApp.ViewModels;
using SkiaSharp;

namespace MyUserApp.Tests
{
    public static class TestData
    {
        /// <summary>Copies of the FOD sample DICOMs (FOD_SAMPLES); tests that need them are skipped without.</summary>
        public static string Samples => Environment.GetEnvironmentVariable("FOD_SAMPLES") ?? "";
        public static bool HaveSamples => Directory.Exists(Samples) && File.Exists(Path.Combine(Samples, PlainSample)) && File.Exists(Path.Combine(Samples, CirclesSample));

        /// <summary>A sample without stored circles, and one with the inspectors' circles in its annotation layer.</summary>
        public const string PlainSample = "7L_212_atf.dcm", CirclesSample = "7L_test.dcm";

        public static InspectionReportModel Report(string type, string tail, string side, string inspector, string verifier, params string[] images) => new()
        {
            ProjectName = $"{type} * {tail} ({side})",   // same format ReportEntryViewModel uses
            AircraftType = type, TailNumber = tail, AircraftSide = side,
            InspectorName = inspector, VerifierName = verifier,
            ImagePaths = images.ToList()
        };

        public static UserModel User(string name) => new() { Username = name };

        /// <summary>Opens an editor, waits for the first image to decode, and renders once at the given canvas size.</summary>
        public static async Task<ImageEditorViewModel> OpenEditor(InspectionReportModel r, UserModel u, AuthorType role, int cw = 1000, int ch = 500)
        {
            var vm = new ImageEditorViewModel(r, u, role);
            await vm.InitializeAsync();
            if (r.ImagePaths.Any(File.Exists))
                await Sta.WaitUntil(() => Priv.Get<SKBitmap>(vm, "_currentBitmap") != null && vm.CurrentAnnotations != null, 30000);
            Render(vm, cw, ch);
            return vm;
        }

        public static void Render(ImageEditorViewModel vm, int cw, int ch)
        {
            var info = new SKImageInfo(cw, ch);
            using var surface = SKSurface.Create(info);
            vm.Draw(surface, info);
        }

        /// <summary>A private copy of a sample DICOM.</summary>
        public static string CopySample(string name, string newName = null)
        {
            var d = Img.NewDir("dcm");
            var p = Path.Combine(d, newName ?? name);
            File.Copy(Path.Combine(Samples, name), p);
            return p;
        }

        public static string Uniq(string prefix) => prefix + Guid.NewGuid().ToString("N")[..6];
    }
}
