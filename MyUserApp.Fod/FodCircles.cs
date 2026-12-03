namespace MyUserApp.Fod
{
    /// <summary>
    /// Conversions between the detector / DICOM pixel convention (x = column index, y = row index, both counted
    /// from the top-left pixel centre) and the app's relative circles (centre as a fraction of the picture's width
    /// and height measured from its top-left corner, radius as a fraction of the width, as the editor draws it).
    /// </summary>
    public static class FodCircles
    {
        /// <summary>A detection as the app's relative circle; radius = displayRadiusFactor x detection radius.</summary>
        public static (double CenterX, double CenterY, double Radius) ToRelative(FodDetection d, int width, int height, double displayRadiusFactor)
            => ((d.X + 0.5) / width, (d.Y + 0.5) / height, displayRadiusFactor * d.R / width);

        /// <summary>The app's relative circle as an ellipse in image pixels (inverse of <see cref="ToRelative"/>).</summary>
        public static ImageEllipse ToImageEllipse(double centerX, double centerY, double radius, int width, int height, string color)
        {
            double r = radius * width;
            return new ImageEllipse(centerX * width - 0.5, centerY * height - 0.5, r, r, 0, color);
        }
    }
}
