using System.Windows;

namespace MyUserApp.Services
{
    /// <summary>Tells the user about a data file that could not be read or saved (one place for the wording and the log).</summary>
    public static class DataProblems
    {
        public static void Show(string message, string caption = "Data file")
        {
            AppLog.Warn(caption + ": " + message.Replace("\n", " | "));
            try { MessageBox.Show(message, caption, MessageBoxButton.OK, MessageBoxImage.Warning); }
            catch (Exception ex) { AppLog.Error("Could not show a data-file message", ex); }   // no UI (tests, start-up)
        }
    }
}
