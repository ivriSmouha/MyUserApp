using MyUserApp.Models;
using System.Collections.ObjectModel;
using System.Globalization;

namespace MyUserApp.Services
{
    /// <summary>
    /// A singleton service to manage loading, saving, and modifying application-wide options like dropdown lists
    /// (app_options.json). A damaged file is never replaced by the defaults (H5): its backup is loaded, or the defaults
    /// are used in memory while the damaged file is kept for inspection.
    /// </summary>
    public class OptionsService
    {
        private static readonly Lazy<OptionsService> _instance = new Lazy<OptionsService>(() => new OptionsService());
        public static OptionsService Instance => _instance.Value;

        public AppOptionsModel Options { get; private set; }

        private OptionsService()
        {
            LoadOptions();
        }

        public void LoadOptions()
        {
            var result = JsonStore.Load<AppOptionsModel>(AppPaths.Options);
            if (result.Value != null)
            {
                var o = result.Value;
                Options = new AppOptionsModel
                {
                    AircraftTypes = Clean(o.AircraftTypes),
                    TailNumbers = Clean(o.TailNumbers),
                    AircraftSides = Clean(o.AircraftSides),
                    Reasons = Clean(o.Reasons),
                    TestDates = Clean(o.TestDates)
                };
            }
            else
            {
                Options = DefaultOptions();
                if (result.Problem == null) SaveOptions();     // a new installation: write the defaults once
            }
            if (result.Problem != null)
                DataProblems.Show(result.Problem + (result.Value == null ? "\n\nThe default lists are used until an option is changed." : ""), "Options");
        }

        private static ObservableCollection<string> Clean(IEnumerable<string> items) =>
            new ObservableCollection<string>((items ?? Enumerable.Empty<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase));

        private static AppOptionsModel DefaultOptions() => new AppOptionsModel
        {
            AircraftTypes = { "Boeing 737", "Airbus A320" },
            AircraftSides = { "L", "R" },
            Reasons = { "Routine Check", "Reported Issue" },
            TailNumbers = { "N123UA", "N456SW", "N789DL" },
            TestDates = { DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }   // R2-L9: Gregorian, ISO
        };

        /// <summary>Writes the options. Returns false (after telling the user) when the file could not be written.</summary>
        public bool SaveOptions()
        {
            try
            {
                JsonStore.Save(AppPaths.Options, Options);
                return true;
            }
            catch (DataSaveException ex)
            {
                DataProblems.Show(ex.Message, "Options not saved");
                return false;
            }
        }

        /// <summary>Longest option value accepted (R2-L7).</summary>
        public const int MaxOptionLength = 60;

        /// <summary>Adds a trimmed value unless it is blank or already listed (case ignored, L5). D5: one method for every list.</summary>
        private bool AddOption(ObservableCollection<string> list, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            value = value.Trim();
            // R2-L7: option values become part of report and folder names; say so here instead of failing at export
            if (value.Length > MaxOptionLength)
            {
                System.Windows.MessageBox.Show($"An option can have at most {MaxOptionLength} characters (this one has {value.Length}).", "Too long");
                return false;
            }
            if (list.Any(v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase))) return false;
            list.Add(value);
            return SaveOptions();
        }

        private bool RemoveOption(ObservableCollection<string> list, string value) => list.Remove(value) && SaveOptions();

        public void AddTestDate(string newDate) => AddOption(Options.TestDates, newDate);
        public void DeleteTestDate(string dateToDelete) => RemoveOption(Options.TestDates, dateToDelete);
        public void AddAircraftType(string type) => AddOption(Options.AircraftTypes, type);
        public void DeleteAircraftType(string type) => RemoveOption(Options.AircraftTypes, type);
        public void AddTailNumber(string tailNumber) => AddOption(Options.TailNumbers, tailNumber);
        public void DeleteTailNumber(string tailNumber) => RemoveOption(Options.TailNumbers, tailNumber);
        public void AddAircraftSide(string side) => AddOption(Options.AircraftSides, side);
        public void DeleteAircraftSide(string side) => RemoveOption(Options.AircraftSides, side);
        public void AddReason(string reason) => AddOption(Options.Reasons, reason);
        public void DeleteReason(string reason) => RemoveOption(Options.Reasons, reason);
    }
}
