// File: MyUserApp/Services/ReportService.cs
using MyUserApp.Models;

namespace MyUserApp.Services
{
    /// <summary>
    /// Singleton service that holds all inspection reports and keeps inspection_reports.json in step.
    /// Loading never throws (a damaged file falls back to its backup, see <see cref="JsonStore"/>), and a save that
    /// fails tells the user and returns false instead of crashing; the data in memory is kept, so the next save retries.
    /// </summary>
    public class ReportService
    {
        private List<InspectionReportModel> _allReports = new List<InspectionReportModel>();
        private static readonly Lazy<ReportService> _instance = new Lazy<ReportService>(() => new ReportService());
        public static ReportService Instance => _instance.Value;

        private ReportService() { Reload(); }

        /// <summary>(Re)reads the reports file. Problems are shown to the user once.</summary>
        internal void Reload()
        {
            var result = JsonStore.Load<List<InspectionReportModel>>(AppPaths.Reports);
            _allReports = result.Value ?? new List<InspectionReportModel>();
            var repairs = Normalize(_allReports);
            foreach (var r in _allReports) MapImagePaths(r, AppPaths.FromStored);     // R3-H1: absolute in memory
            foreach (var r in _allReports) TurnCirclesUpright(r);                       // R2-M7: once per earlier report
            var problems = new List<string>();
            if (result.Problem != null) problems.Add(result.Problem);
            if (repairs.Count > 0) problems.Add("Some reports were repaired when loading:\n- " + string.Join("\n- ", repairs.Take(15)) +
                                                 (repairs.Count > 15 ? $"\n- and {repairs.Count - 15} more" : ""));
            if (problems.Count > 0) DataProblems.Show(string.Join("\n\n", problems), "Inspection reports");
        }

        /// <summary>
        /// Makes loaded reports safe to use (R2-M5, R2-M6): no null records, lists or dictionaries; a name for every
        /// report; a unique ReportId. Returns what was repaired, for the user.
        /// </summary>
        internal static List<string> Normalize(List<InspectionReportModel> reports)
        {
            var repairs = new List<string>();
            int nulls = reports.RemoveAll(r => r == null);
            if (nulls > 0) repairs.Add($"{nulls} empty record(s) removed");
            var ids = new HashSet<Guid>();
            foreach (var r in reports)
            {
                r.ImagePaths ??= new List<string>();
                r.ImagePaths.RemoveAll(string.IsNullOrWhiteSpace);
                r.ImageStatuses = Clean(r.ImageStatuses);
                r.AnnotationsByImage = Clean(r.AnnotationsByImage);
                foreach (var key in r.AnnotationsByImage.Keys.ToList())
                {
                    var list = r.AnnotationsByImage[key] ?? new List<AnnotationModel>();
                    list.RemoveAll(a => a == null);
                    r.AnnotationsByImage[key] = list;
                }
                r.AdjustmentsByImage = Clean(r.AdjustmentsByImage);
                r.AiNotesByImage = Clean(r.AiNotesByImage);
                foreach (var key in r.AdjustmentsByImage.Keys.ToList())
                    r.AdjustmentsByImage[key] ??= new ImageAdjustmentModel();
                if (string.IsNullOrWhiteSpace(r.ProjectName))
                {
                    r.ProjectName = InspectionReportModel.BuildProjectName(r.AircraftType, r.TailNumber, r.AircraftSide);
                    repairs.Add($"report without a name named \"{r.ProjectName}\"");
                }
                if (r.ReportId == Guid.Empty || !ids.Add(r.ReportId))
                {
                    var old = r.ReportId;
                    r.ReportId = Guid.NewGuid();
                    ids.Add(r.ReportId);
                    repairs.Add($"\"{r.ProjectName}\" shared its ID {old} with another report and got a new one");
                }
            }
            return repairs;
        }

        /// <summary>Applies <paramref name="map"/> to every image path of a report: the list and the keys of its dictionaries.</summary>
        internal static void MapImagePaths(InspectionReportModel r, Func<string, string> map)
        {
            r.ImagePaths = r.ImagePaths.Select(map).ToList();
            r.ImageStatuses = MapKeys(r.ImageStatuses, map);
            r.AnnotationsByImage = MapKeys(r.AnnotationsByImage, map);
            r.AdjustmentsByImage = MapKeys(r.AdjustmentsByImage, map);
            r.AiNotesByImage = MapKeys(r.AiNotesByImage, map);
        }

        private static Dictionary<string, TValue> MapKeys<TValue>(Dictionary<string, TValue> d, Func<string, string> map)
        {
            var result = new Dictionary<string, TValue>();
            foreach (var kv in d) result[map(kv.Key)] = kv.Value;
            return result;
        }

        private static Dictionary<string, TValue> Clean<TValue>(Dictionary<string, TValue> d)
        {
            var clean = new Dictionary<string, TValue>();
            if (d == null) return clean;
            foreach (var kv in d)
                if (!string.IsNullOrWhiteSpace(kv.Key)) clean[kv.Key] = kv.Value;
            return clean;
        }

        /// <summary>Writes all reports. On failure the user is told and false is returned; nothing in memory is lost.</summary>
        private bool SaveReports()
        {
            try
            {
                // R3-H1: the app's own photos are written relative to the data folder (in memory they stay absolute)
                var stored = _allReports.Select(r =>
                {
                    var c = r.Clone();
                    MapImagePaths(c, AppPaths.ToStored);
                    return c;
                }).ToList();
                JsonStore.Save(AppPaths.Reports, stored);
                return true;
            }
            catch (DataSaveException ex)
            {
                DataProblems.Show(ex.Message, "Inspection reports not saved");
                return false;
            }
        }

        /// <summary>
        /// R2-M7: circles that earlier versions placed on sideways photos (they ignored the EXIF orientation) are moved to
        /// the same spot on the upright photo the app now shows. Only photos whose file can be read are changed (the
        /// orientation is in the file); DICOM pictures have none. Runs on the loaded copy; the file is rewritten at the next save.
        /// </summary>
        internal static void TurnCirclesUpright(InspectionReportModel r)
        {
            if (r.PictureOrientation >= 1) return;
            foreach (var (path, circles) in r.AnnotationsByImage)
            {
                if (circles == null || circles.Count == 0) continue;
                var o = PictureRenderer.ReadOrigin(path);
                if (o == SkiaSharp.SKEncodedOrigin.TopLeft) continue;
                var (w, h) = PictureRenderer.RawSize(path);
                if (w == 0 || h == 0) continue;
                foreach (var a in circles)
                {
                    (a.CenterX, a.CenterY, a.Radius) = PictureRenderer.ToUpright(a.CenterX, a.CenterY, a.Radius, o, w, h);
                    if (a.AiOriginal is { } ai)
                    {
                        var (x, y, rr) = PictureRenderer.ToUpright(ai.CenterX, ai.CenterY, ai.Radius, o, w, h);
                        a.AiOriginal = new AiPosition(x, y, rr);
                    }
                }
                AppLog.Info($"Circles of {path} moved to the upright photo (EXIF orientation {o})");
            }
            r.PictureOrientation = 1;
        }

        public bool DeleteReport(InspectionReportModel report)
        {
            if (report == null) return false;
            _allReports.Remove(report);
            return SaveReports();
        }

        public bool AddReport(InspectionReportModel report)
        {
            if (report == null) return false;
            report.PictureOrientation = 1;          // new circles are drawn on upright photos
            if (_allReports.Any(r => r != report && r.ReportId == report.ReportId))
                report.ReportId = Guid.NewGuid();     // R2-M6: never two reports with one ID
            bool added = !_allReports.Contains(report);
            if (added) _allReports.Add(report);
            if (SaveReports()) return true;
            if (added) _allReports.Remove(report);      // R3-L1: a report that could not be saved is not kept half-created
            return false;
        }

        /// <summary>
        /// Saves a changed report. The report is found by reference first, then by its ID (R2-M6). Returns false when
        /// the file could not be written (the user has been told).
        /// </summary>
        public bool UpdateReport(InspectionReportModel updatedReport)
        {
            if (updatedReport == null) return false;
            int index = _allReports.IndexOf(updatedReport);
            if (index == -1) index = _allReports.FindIndex(r => r.ReportId == updatedReport.ReportId);
            if (index == -1) { updatedReport.PictureOrientation = 1; _allReports.Add(updatedReport); }
            else _allReports[index] = updatedReport;
            return SaveReports();
        }

        public List<InspectionReportModel> GetReportsForUser(string username)
        {
            if (string.IsNullOrEmpty(username)) return new List<InspectionReportModel>();
            return _allReports
                .Where(r => UserService.SameName(r.InspectorName, username) || UserService.SameName(r.VerifierName, username))
                .OrderByDescending(r => r.LastModifiedDate)
                .ToList();
        }

        public List<InspectionReportModel> GetAllReports()
        {
            return _allReports.OrderByDescending(r => r.LastModifiedDate).ToList();
        }

        /// <summary>
        /// Safely counts the number of projects a user is assigned to without modifying data.
        /// </summary>
        public (int inspectorCount, int verifierCount) GetProjectCountsForUser(string username)
        {
            int inspectorCount = _allReports.Count(r => UserService.SameName(r.InspectorName, username));
            int verifierCount = _allReports.Count(r => UserService.SameName(r.VerifierName, username));
            return (inspectorCount, verifierCount);
        }

        /// <summary>
        /// Reassigns all projects from an old user to a new user directly in memory and saves to disk.
        /// </summary>
        public bool ReassignProjects(string oldUsername, string newUsername)
        {
            bool changesMade = false;
            foreach (var report in _allReports)
            {
                if (UserService.SameName(report.InspectorName, oldUsername))
                {
                    report.InspectorName = newUsername;
                    changesMade = true;
                }
                if (UserService.SameName(report.VerifierName, oldUsername))
                {
                    report.VerifierName = newUsername;
                    changesMade = true;
                }
            }
            return !changesMade || SaveReports();
        }
    }
}
