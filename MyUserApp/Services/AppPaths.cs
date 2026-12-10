using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace MyUserApp.Services
{
    /// <summary>
    /// Where the app keeps its data: users, reports, options, report images, exports, backups and logs (M14, R3-H1).
    /// One folder, outside the program folder and independent of the working directory:
    /// <list type="number">
    /// <item>the folder in the environment variable MYUSERAPP_DATA_ROOT (the tests use it);</item>
    /// <item>else the folder named in <c>data_root.txt</c> next to the program (one line; relative = to the program folder);</item>
    /// <item>else <c>%ProgramData%\MyUserApp</c> (shared by every Windows account of the station).</item>
    /// </list>
    /// Data of earlier versions (JSON files in the working directory, photos in the program folder) is copied there on
    /// the first start by <see cref="MigrateLegacyData"/>; the old files stay where they were.
    /// </summary>
    public static class AppPaths
    {
        /// <summary>Environment variable that overrides the data folder (used by the tests).</summary>
        public const string DataRootVariable = "MYUSERAPP_DATA_ROOT";
        public const string DataRootFile = "data_root.txt";
        public const string MigratedMarker = "migrated-from.txt";

        private static string _dataRoot;

        public static string DataRoot
        {
            get
            {
                if (_dataRoot == null)
                {
                    string root = Path.GetFullPath(ResolveDataRoot());
                    bool isNew = !Directory.Exists(root);
                    Directory.CreateDirectory(root);
                    if (isNew && IsDefaultRoot(root)) ShareWithAllUsers(root);
                    _dataRoot = root;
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

        /// <summary>The default data folder: %ProgramData%\MyUserApp.</summary>
        public static string DefaultRoot =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MyUserApp");

        private static bool IsDefaultRoot(string root) =>
            string.Equals(Path.GetFullPath(root).TrimEnd('\\'), Path.GetFullPath(DefaultRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        private static string ResolveDataRoot()
        {
            string fromEnv = Environment.GetEnvironmentVariable(DataRootVariable);
            if (!string.IsNullOrWhiteSpace(fromEnv)) return Environment.ExpandEnvironmentVariables(fromEnv.Trim());
            string fromFile = ReadDataRootFile(AppContext.BaseDirectory);
            return fromFile ?? DefaultRoot;
        }

        /// <summary>The folder named in data_root.txt in <paramref name="programFolder"/>, or null.</summary>
        internal static string ReadDataRootFile(string programFolder)
        {
            try
            {
                string file = Path.Combine(programFolder, DataRootFile);
                if (!File.Exists(file)) return null;
                string line = File.ReadLines(file).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("#"));
                if (line == null) return null;
                line = Environment.ExpandEnvironmentVariables(line.Trim('"'));
                return Path.IsPathRooted(line) ? line : Path.GetFullPath(Path.Combine(programFolder, line));
            }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// %ProgramData% lets only the account that created a folder write in it; the station's accounts all need to.
        /// Gives the local Users group modify rights on the new data folder (inherited). Never throws.
        /// </summary>
        private static void ShareWithAllUsers(string root)
        {
            try
            {
                var info = new DirectoryInfo(root);
                var acl = info.GetAccessControl();
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                    FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
                info.SetAccessControl(acl);
            }
            catch (Exception ex) { AppLog.Warn($"Could not share {root} with all users", ex); }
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

        /// <summary>
        /// False for paths the app must not open when they come from a report file (R2-M4): network paths (\\server\...,
        /// which make Windows contact the share with the user's credentials), device paths (\\.\, \\?\) and paths with
        /// ".." segments. Such pictures stay in the report and are shown as "can't be opened".
        /// </summary>
        public static bool IsSafeToOpen(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string p = path.Replace('/', '\\');
            if (p.StartsWith("\\\\")) return false;
            if (!Path.IsPathRooted(p) || p.Length < 3 || p[1] != ':') return false;
            return !p.Split('\\').Any(seg => seg == "..");
        }

        /// <summary><see cref="File.Exists"/> for a path from a report file, without ever touching a network share.</summary>
        public static bool LocalFileExists(string path) => IsSafeToOpen(path) && File.Exists(path);

        // ---------------------------------------------------------------- image paths in the JSON (R3-H1)

        /// <summary>
        /// How an image path is written to inspection_reports.json: relative to the data folder when the image is the
        /// app's own copy ("ReportImages\&lt;id&gt;\L7.jpg"), so moving or reinstalling never detaches it; unchanged otherwise.
        /// </summary>
        public static string ToStored(string path)
        {
            if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path) || !IsInside(path, DataRoot)) return path;
            return Path.GetRelativePath(DataRoot, Path.GetFullPath(path));
        }

        /// <summary>
        /// An image path as read from the JSON, made absolute: relative paths are in the data folder. An absolute path of
        /// an earlier version that points into some "...\ReportImages\..." folder is moved to the same place in this data
        /// folder's ReportImages when the file is there (the migrated copy).
        /// </summary>
        public static string FromStored(string stored)
        {
            if (string.IsNullOrWhiteSpace(stored)) return stored;
            try
            {
                if (!Path.IsPathRooted(stored)) return Path.GetFullPath(Path.Combine(DataRoot, stored));
                if (IsInside(stored, DataRoot)) return stored;
                const string marker = "\\ReportImages\\";
                int at = stored.Replace('/', '\\').LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (at >= 0)
                {
                    string candidate = Path.Combine(ReportImages, stored.Substring(at + marker.Length));
                    if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                }
                return stored;
            }
            catch (Exception) { return stored; }     // malformed: left as it is (shown as missing)
        }

        // ---------------------------------------------------------------- migration (M14)

        /// <summary>
        /// The first start with this data folder: copies the data of an earlier version into it. The JSON files come from
        /// the first of <paramref name="legacyFolders"/> that has any (by default the working directory, then the program
        /// folder); report photos from every "ReportImages" folder among them. Nothing is moved or deleted: the old files
        /// stay. Returns a message for the user, or null when there was nothing to migrate. Never throws.
        /// </summary>
        public static string MigrateLegacyData(IEnumerable<string>? legacyFolders = null) => MigrateInto(DataRoot, legacyFolders);

        /// <summary><see cref="MigrateLegacyData"/> into a given folder (the tests use their own).</summary>
        internal static string MigrateInto(string root, IEnumerable<string> legacyFolders)
        {
            try
            {
                Directory.CreateDirectory(root);
                string images = Path.Combine(root, "ReportImages");
                if (new[] { "users.json", "inspection_reports.json", "app_options.json", MigratedMarker }.Any(n => File.Exists(Path.Combine(root, n))))
                    return null;                       // this data folder is already in use
                var folders = (legacyFolders ?? new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
                    .Where(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f))
                    .Select(f => Path.GetFullPath(f).TrimEnd('\\'))
                    .Where(f => !string.Equals(f, root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                string[] names = { "users.json", "inspection_reports.json", "app_options.json" };
                string source = folders.FirstOrDefault(f => names.Any(n => File.Exists(Path.Combine(f, n))));
                var imageFolders = folders.Select(f => Path.Combine(f, "ReportImages")).Where(Directory.Exists).ToList();
                if (source == null && imageFolders.Count == 0) return null;

                var copied = new List<string>();
                var failed = new List<string>();
                if (source != null)
                {
                    foreach (var n in names)
                    {
                        foreach (var file in new[] { n, n + ".bak" })
                        {
                            string from = Path.Combine(source, file);
                            if (!File.Exists(from)) continue;
                            try { File.Copy(from, Path.Combine(root, file), overwrite: false); if (!file.EndsWith(".bak")) copied.Add(file); }
                            catch (Exception ex) { failed.Add($"{file}: {ex.Message}"); AppLog.Error($"Migration of {from} failed", ex); }
                        }
                    }
                }
                int photos = 0;
                foreach (var dir in imageFolders)
                    photos += CopyTree(dir, images, failed);

                File.WriteAllText(Path.Combine(root, MigratedMarker),
                    $"Copied on {DateTime.Now:yyyy-MM-dd HH:mm} from:{Environment.NewLine}" +
                    string.Join(Environment.NewLine, new[] { source }.Concat(imageFolders).Where(x => x != null)) + Environment.NewLine);
                AppLog.Info($"Data migrated to {root}: {string.Join(", ", copied)}; {photos} photo file(s); {failed.Count} failure(s)");

                string msg = $"Your data was copied to the app's data folder:\n{root}\n\n" +
                             (copied.Count > 0 ? $"From {source}: {string.Join(", ", copied)}\n" : "") +
                             (photos > 0 ? $"{photos} report photo file(s) copied.\n" : "") +
                             "The old files were left where they were.";
                if (failed.Count > 0)
                    msg += "\n\nNot copied:\n- " + string.Join("\n- ", failed.Take(10)) + (failed.Count > 10 ? $"\n- and {failed.Count - 10} more (see the app log)" : "");
                return msg;
            }
            catch (Exception ex)
            {
                AppLog.Error("Data migration failed", ex);
                return $"The app's data could not be copied to its data folder ({ex.Message}). The old files are unchanged.";
            }
        }

        private static int CopyTree(string from, string to, List<string> failed)
        {
            int n = 0;
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(to, Path.GetRelativePath(from, file));
                try
                {
                    if (File.Exists(target)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.Copy(file, target);
                    n++;
                }
                catch (Exception ex) { failed.Add($"{file}: {ex.Message}"); AppLog.Error($"Migration of {file} failed", ex); }
            }
            return n;
        }

        /// <summary>A reason the data folder can't be written to, or null (checked once at start-up).</summary>
        public static string WritableProblem()
        {
            try
            {
                string probe = Path.Combine(DataRoot, $".write-test-{Guid.NewGuid():N}");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return null;
            }
            catch (Exception ex)
            {
                return $"The app can't write to its data folder:\n{_dataRoot ?? DefaultRoot}\n({ex.Message})\n\n" +
                       $"Ask the administrator to give the station's users write access to it, or put another folder's path in " +
                       $"{Path.Combine(AppContext.BaseDirectory, DataRootFile)}.";
            }
        }
    }
}
