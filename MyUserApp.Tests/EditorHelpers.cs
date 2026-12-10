using MyUserApp.Models;
using MyUserApp.ViewModels;
using SkiaSharp;
using static MyUserApp.Tests.TestData;

namespace MyUserApp.Tests
{
    /// <summary>Pointer helpers for the editor (from the QA round-4 EditorTests): the same calls the canvas mouse events make.</summary>
    public static class EditorHelpers
    {
        // a picture with the aspect ratio of the FOD DICOMs (3520 x 4318)
        public const int W = 1000, H = 1227;

        public static SKPoint ImageToScreen(ImageEditorViewModel vm, double rx, double ry)
        {
            var bmp = Priv.Get<SKBitmap>(vm, "_currentBitmap");
            float zoom = Priv.Get<float>(vm, "_zoomScale");
            var pan = Priv.Get<SKPoint>(vm, "_panOffset");
            float rot = Priv.Get<float>(vm, "_rotationDegrees");
            var info = Priv.Get<SKImageInfo>(vm, "_lastCanvasInfo");
            var m = SKMatrix.CreateIdentity();
            m = m.PostConcat(SKMatrix.CreateTranslation(-bmp.Width / 2f, -bmp.Height / 2f));
            m = m.PostConcat(SKMatrix.CreateScale(zoom, zoom));
            m = m.PostConcat(SKMatrix.CreateRotationDegrees(rot));
            m = m.PostConcat(SKMatrix.CreateTranslation(pan.X, pan.Y));
            m = m.PostConcat(SKMatrix.CreateTranslation(info.Width / 2f, info.Height / 2f));
            return m.MapPoint(new SKPoint((float)(rx * bmp.Width), (float)(ry * bmp.Height)));
        }

        public static void Drag(ImageEditorViewModel vm, SKPoint a, SKPoint b, int steps = 5)
        {
            vm.StartInteraction(a.X, a.Y, false);
            for (int i = 1; i <= steps; i++)
                vm.UpdateInteraction(a.X + (b.X - a.X) * i / steps, a.Y + (b.Y - a.Y) * i / steps);
            vm.EndInteraction(b.X, b.Y);
        }

        public static InspectionReportModel ReportWith(string img, params AnnotationModel[] circles)
        {
            var r = Report("F-15", Uniq("T"), "L", "inspector1", "verifier1", img);
            r.AnnotationsByImage[img] = circles.ToList();
            return r;
        }

        public static AnnotationModel Circle(AuthorType a, double x, double y, double rPx) =>
            new() { Author = a, CenterX = x, CenterY = y, Radius = rPx / W };
    }
}
