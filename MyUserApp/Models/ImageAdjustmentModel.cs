namespace MyUserApp.Models
{
    /// <summary>
    /// Holds the brightness and contrast settings for an image.
    /// </summary>
    public class ImageAdjustmentModel
    {
        /// <summary>
        /// The brightness level for the image. Default is 0f (no change).
        /// </summary>
        public float Brightness { get; set; } = 0f;

        /// <summary>
        /// The contrast level for the image. Default is 1f (no change).
        /// </summary>
        public float Contrast { get; set; } = 1f;

        public ImageAdjustmentModel Clone() => (ImageAdjustmentModel)MemberwiseClone();

        /// <summary>No change to the picture (the same as having no adjustment at all).</summary>
        public bool IsNeutral => Brightness == 0f && Contrast == 1f;
    }
}