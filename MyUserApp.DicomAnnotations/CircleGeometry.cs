namespace MyUserApp.DicomAnnotations
{
    /// <summary>
    /// Conversions between image pixels (x = column index, y = row index, both counted from the top-left pixel
    /// centre; the convention of the detector and of the DICOM annotation layer) and the app's relative circles
    /// (centre as a fraction of the picture's width and height measured from its top-left corner, radius as a
    /// fraction of the width, as the editor draws it).
    /// </summary>
    public static class CircleGeometry
    {
        /// <summary>A circle in image pixels as the app's relative circle.</summary>
        public static (double CenterX, double CenterY, double Radius) ToRelative(double x, double y, double r, int width, int height)
            => ((x + 0.5) / width, (y + 0.5) / height, r / width);

        /// <summary>The app's relative circle as an ellipse in image pixels (inverse of <see cref="ToRelative"/>).</summary>
        public static ImageEllipse ToImageEllipse(double centerX, double centerY, double radius, int width, int height, string color)
        {
            double r = radius * width;
            return new ImageEllipse(centerX * width - 0.5, centerY * height - 0.5, r, r, 0, color);
        }
    }
}
