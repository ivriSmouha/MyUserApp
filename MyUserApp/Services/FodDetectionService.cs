using System.Diagnostics;
using System.IO;
using FellowOakDicom;
using MyUserApp.DicomAnnotations;
using MyUserApp.Fod;
using MyUserApp.Models;

namespace MyUserApp.Services
{
    /// <summary>A detection for the editor: the AI circles to draw, how long it took and where it ran.</summary>
    public sealed record EditorDetection(List<AnnotationModel> Annotations, double Seconds, string Device);

    /// <summary>
    /// The app's AI service: hands the DICOM picture to the FOD detector (<see cref="FodDetector"/>), off the UI
    /// thread, and turns the circles it returns into the editor's AI circles (relative coordinates, editable like
    /// hand-drawn ones). The detector loads, warms up, falls back to the CPU and logs by itself.
    /// </summary>
    public sealed class FodDetectionService : IAnnotationService
    {
        public static FodDetectionService Instance { get; } = new FodDetectionService();

        private FodDetectionService() { }

        /// <summary>Starts loading the detector in the background (call when the app starts).</summary>
        public Task WarmUpAsync() => FodDetector.WarmUpInBackground();

        /// <summary>
        /// Detects FOD in a DICOM picture. <paramref name="loaded"/>: the picture as the editor already opened it, if
        /// it has it; otherwise the file is opened here.
        /// </summary>
        public Task<EditorDetection> DetectForEditorAsync(string imagePath, DicomFile? loaded = null, CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var dicom = loaded ?? DicomFile.Open(imagePath);
                var circles = FodDetector.Detect(dicom, ct);
                int width = dicom.Dataset.GetSingleValue<ushort>(DicomTag.Columns);
                int height = dicom.Dataset.GetSingleValue<ushort>(DicomTag.Rows);
                return new EditorDetection(ToAnnotations(circles, width, height), sw.Elapsed.TotalSeconds, FodDetector.Device);
            }, ct);
        }

        public async Task<List<AnnotationModel>> GetAnnotationsAsync(string imagePath) =>
            (await DetectForEditorAsync(imagePath)).Annotations;

        /// <summary>The detector's circles (image pixels, y from the top) as the editor's AI circles (relative).</summary>
        public static List<AnnotationModel> ToAnnotations(IEnumerable<FodCircle> circles, int width, int height)
        {
            return circles.Select(c =>
            {
                var (cx, cy, r) = CircleGeometry.ToRelative(c.X, c.Y, c.R, width, height);
                return new AnnotationModel { Author = AuthorType.AI, CenterX = cx, CenterY = cy, Radius = r };
            }).ToList();
        }

        /// <summary>
        /// The app's circles of one picture -> ellipses in image pixels for the DICOM annotation layer (the save
        /// feature, <see cref="DicomAnnotationLayer"/>). Colours: inspector green (as the inspectors' own circles in
        /// the original files), verifier yellow, AI red.
        /// </summary>
        public static List<ImageEllipse> ToEllipses(IEnumerable<AnnotationModel> annotations, int width, int height)
        {
            return annotations.Select(a => CircleGeometry.ToImageEllipse(a.CenterX, a.CenterY, a.Radius, width, height, ColorOf(a.Author))).ToList();
        }

        public static string ColorOf(AuthorType author) => author switch
        {
            AuthorType.Inspector => "0 255 0",
            AuthorType.Verifier => "255 255 0",
            AuthorType.AI => "255 0 0",
            _ => "255 255 255"
        };
    }
}
