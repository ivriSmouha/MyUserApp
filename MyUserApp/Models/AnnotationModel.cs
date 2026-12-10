using MyUserApp.ViewModels; // Inherited for property change notifications.
using System.Text.Json.Serialization;

namespace MyUserApp.Models
{
    /// <summary>
    /// Defines the data structure for a single annotation placed on an image.
    /// This class also includes UI-related properties for selection state.
    /// </summary>
    public class AnnotationModel : BaseViewModel
    {
        /// <summary>
        /// A unique identifier for the annotation.
        /// </summary>
        public Guid Id { get; set; } = Guid.NewGuid();

        /// <summary>
        /// The type of author who created the annotation (e.g., Inspector, Verifier, AI).
        /// </summary>
        public AuthorType Author { get; set; }

        /// <summary>
        /// The relative X-coordinate of the annotation's center (from 0.0 to 1.0).
        /// </summary>
        public double CenterX { get; set; }

        /// <summary>
        /// The relative Y-coordinate of the annotation's center (from 0.0 to 1.0).
        /// </summary>
        public double CenterY { get; set; }

        /// <summary>
        /// The relative radius of the annotation, typically based on the image width.
        /// </summary>
        public double Radius { get; set; }

        /// <summary>AI circles: the detector's score (0-1, higher = more certain); null for hand-drawn circles.</summary>
        public double? Score { get; set; }

        /// <summary>
        /// AI circles only: who moved or resized it (R4-M2). It stays an AI finding (red, author AI); the AI's own
        /// position is kept in <see cref="AiOriginal"/>. null = as the detector placed it.
        /// </summary>
        public string AdjustedBy { get; set; }

        /// <summary>Where the detector placed this circle before the inspector adjusted it (null when not adjusted).</summary>
        public AiPosition AiOriginal { get; set; }

        // Private backing field for the IsSelected property.
        private bool _isSelected;

        /// <summary>
        /// Gets or sets a value indicating if the annotation is currently selected in the UI.
        /// When set, it notifies the UI to update its appearance. Screen state only: not saved (M3).
        /// </summary>
        [JsonIgnore]
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                _isSelected = value;
                OnPropertyChanged(); // Triggers the PropertyChanged event for UI updates.
            }
        }

        /// <summary>
        /// A copy with the same Id (so undo and selection still match); never selected. The editor works on copies
        /// and hands copies back to the report only on Save (R4-H1).
        /// </summary>
        public AnnotationModel Clone()
        {
            var c = (AnnotationModel)MemberwiseClone();
            c.ClearPropertyChangedHandlers();
            c._isSelected = false;
            return c;
        }
    }

    /// <summary>A circle position in the editor's relative coordinates (immutable, so copies may share it).</summary>
    public sealed record AiPosition(double CenterX, double CenterY, double Radius);
}
