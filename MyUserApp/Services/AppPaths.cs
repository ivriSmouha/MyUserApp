using System.IO;

namespace MyUserApp.Services
{
    /// <summary>
    /// Where the app keeps its data: users, reports, options, report images, exports, backups and logs.
    /// Every service builds its paths from <see cref="DataRoot"/>.
    /// </summary>
    public static class AppPaths
    {
        /// <summary>Environment variable that overrides the data folder (used by the tests).</summary>
        public const string DataRootVariable = "MYUSERAPP_DATA_ROOT";

        private static string _dataRoot;

        public static string DataRoot
        {
            get
            {
                if (_dataRoot == null)
                {
                    string root = ResolveDataRoot();
                    Directory.CreateDirectory(root);
                    _dataRoot = Path.GetFullPath(root);
                }
                return _dataRoot;
            }
        }

        public static string Users => Path.Combine(DataRoot, "users.json");
        public static string Reports => Path.Combine(DataRoot, "inspection_reports.json");
        public static string Options => Path.Combine(DataRoot, "app_options.json");
        public static string ReportImages => Path.Combine(DataRoot, "ReportImages");
        public static string Exports => Path.Combine(DataRoot, "Exported Reports");
        public static string Backups => Path.Combine(DataRoot, "backup");
        public static string Logs => Path.Combine(DataRoot, "logs");

        private static string ResolveDataRoot()
        {
            string fromEnv = Environment.GetEnvironmentVariable(DataRootVariable);
            if (!string.IsNullOrWhiteSpace(fromEnv)) return Environment.ExpandEnvironmentVariables(fromEnv.Trim());
            // the data files have always been read from the working directory
            return Directory.GetCurrentDirectory();
        }

        /// <summary>Tests only: forget the resolved folder so the next use resolves it again.</summary>
        internal static void ResetForTests() => _dataRoot = null;

        /// <summary>True when <paramref name="path"/> is inside <paramref name="folder"/> (after resolving "..").</summary>
        public static bool IsInside(string path, string folder)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(folder)) return false;
            try
            {
                string full = Path.GetFullPath(path);
                string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }     // malformed path
        }
    }
}
