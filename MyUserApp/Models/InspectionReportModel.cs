using System.Text.Json;

namespace MyUserApp.Models
{
    /// <summary>
    /// Represents the complete data model for a single inspection report.
    /// This class aggregates all information related to an inspection.
    /// </summary>
    public class InspectionReportModel
    {
        public Dictionary<string, string> ImageStatuses { get; set; } = new Dictionary<string, string>();
        /// <summary>
        /// A unique identifier for the report.
        /// </summary>
        public Guid ReportId { get; set; } = Guid.NewGuid();

        /// <summary>
        /// The user-facing name of the project, often generated from other details.
        /// </summary>
        public string ProjectName { get; set; }

        /// <summary>
        /// The date and time when the report was first created.
        /// </summary>
        public DateTime CreationDate { get; set; } = DateTime.Now;

        /// <summary>
        /// The date and time when the report was last modified.
        /// </summary>
        public DateTime LastModifiedDate { get; set; } = DateTime.Now;

        /// <summary>
        /// The type of aircraft being inspected.
        /// </summary>
        public string AircraftType { get; set; }

        /// <summary>
        /// The unique tail number or identifier of the aircraft.
        /// </summary>
        public string TailNumber { get; set; }

        /// <summary>
        /// The specific side or section of the aircraft under inspection.
        /// </summary>
        public string AircraftSide { get; set; }

        /// <summary>
        /// The reason or purpose for conducting the inspection.
        /// </summary>
        public string Reason { get; set; }

        /// <summary>
        /// Gets or sets the date of the test/inspection.
        /// </summary>
        public string TestDate { get; set; }

        /// <summary>
        /// The username of the inspector assigned to this report.
        /// </summary>
        public string InspectorName { get; set; }

        /// <summary>
        /// The username of the verifier assigned to this report.
        /// </summary>
        public string VerifierName { get; set; }

        /// <summary>
        /// A list of full file paths to the images included in this report.
        /// </summary>
        public List<string> ImagePaths { get; set; } = new List<string>();

        /// <summary>
        /// A dictionary that maps an image file path to its list of annotations.
        /// This structure is used for saving and loading annotations.
        /// </summary>
        public Dictionary<string, List<AnnotationModel>> AnnotationsByImage { get; set; } = new Dictionary<string, List<AnnotationModel>>();

        /// <summary>
        /// A dictionary that maps an image file path to its brightness/contrast adjustments.
        /// </summary>
        public Dictionary<string, ImageAdjustmentModel> AdjustmentsByImage { get; set; } = new Dictionary<string, ImageAdjustmentModel>();

        /// <summary>
        /// What the last FOD detection of each image said (count, device, warnings such as "part not validated"), kept
        /// with the report so a reviewer sees later how the AI circles were found (R4-H2).
        /// </summary>
        public Dictionary<string, List<string>> AiNotesByImage { get; set; } = new Dictionary<string, List<string>>();

        /// <summary>G-12: who last changed each picture's status, and when ("name · yyyy-MM-dd HH:mm UTC").</summary>
        public Dictionary<string, string> StatusChangedBy { get; set; } = new Dictionary<string, string>();

        /// <summary>G-6: a deleted report is kept (hidden) until the administrator restores it or deletes it permanently.</summary>
        public bool IsDeleted { get; set; }
        public string DeletedBy { get; set; }
        public DateTime? DeletedAt { get; set; }

        /// <summary>G-24: the app version that last saved the report, and the data layout version.</summary>
        public string AppVersion { get; set; }
        public int SchemaVersion { get; set; }

        /// <summary>The current data layout: 2 = relative photo paths (R3-H1) and upright photos (R2-M7).</summary>
        public const int CurrentSchema = 2;

        /// <summary>
        /// R2-M7: 1 when the circles are placed on photos turned upright by their EXIF orientation. Reports saved by
        /// earlier versions (0) have their circles moved to the upright photo once, when they are loaded.
        /// </summary>
        public int PictureOrientation { get; set; }

        /// <summary>A deep copy (lists, dictionaries, circles and adjustments are new objects).</summary>
        public InspectionReportModel Clone() =>
            JsonSerializer.Deserialize<InspectionReportModel>(JsonSerializer.Serialize(this));

        /// <summary>Makes this object a deep copy of <paramref name="other"/> (keeps the reference other code holds).</summary>
        public void CopyFrom(InspectionReportModel other)
        {
            var c = other.Clone();
            ReportId = c.ReportId;
            ProjectName = c.ProjectName;
            CreationDate = c.CreationDate;
            LastModifiedDate = c.LastModifiedDate;
            AircraftType = c.AircraftType;
            TailNumber = c.TailNumber;
            AircraftSide = c.AircraftSide;
            Reason = c.Reason;
            TestDate = c.TestDate;
            InspectorName = c.InspectorName;
            VerifierName = c.VerifierName;
            ImagePaths = c.ImagePaths;
            ImageStatuses = c.ImageStatuses;
            AnnotationsByImage = c.AnnotationsByImage;
            AdjustmentsByImage = c.AdjustmentsByImage;
            StatusChangedBy = c.StatusChangedBy;
            IsDeleted = c.IsDeleted;
            DeletedBy = c.DeletedBy;
            DeletedAt = c.DeletedAt;
            AppVersion = c.AppVersion;
            SchemaVersion = c.SchemaVersion;
            PictureOrientation = c.PictureOrientation;
            AiNotesByImage = c.AiNotesByImage;
        }

        /// <summary>The one format of a report's display name (Report Entry and the editor both use it, M7).</summary>
        public static string BuildProjectName(string aircraftType, string tailNumber, string aircraftSide) =>
            $"{aircraftType} * {tailNumber} ({aircraftSide})";
    }
}