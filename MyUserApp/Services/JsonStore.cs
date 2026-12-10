using System.IO;
using System.Text;
using System.Text.Json;

namespace MyUserApp.Services
{
    /// <summary>A data file could not be saved; <see cref="Exception.Message"/> is written for the user.</summary>
    public sealed class DataSaveException : Exception
    {
        public DataSaveException(string message, Exception? inner = null) : base(message, inner) { }
    }

    /// <summary>
    /// Reads and writes the app's JSON data files safely (R3-C1, H5):
    /// <list type="bullet">
    /// <item>a save writes "name.tmp" in the same folder, flushes it to disk, then swaps it in with File.Replace, which
    /// keeps the previous file as "name.bak". A crash, power cut or full disk leaves either the old or the new file;</item>
    /// <item>the first save of each day also keeps a dated copy in the backup folder (the last 14 are kept);</item>
    /// <item>a save is refused, with a message, when the disk has no room for it, and retried a few times when another
    /// program holds the file;</item>
    /// <item>a load that fails falls back to "name.bak"; a damaged file is renamed "name.corrupt-&lt;time&gt;" (never
    /// deleted or overwritten) and the problem is returned for the user.</item>
    /// </list>
    /// </summary>
    public static class JsonStore
    {
        public static readonly JsonSerializerOptions Options = new JsonSerializerOptions { WriteIndented = true };

        /// <summary>Daily copies kept per file in the backup folder.</summary>
        public const int BackupGenerations = 14;

        /// <summary>Free space kept on the disk beyond the file itself.</summary>
        public const long SpareBytes = 20L * 1024 * 1024;

        public static void Save<T>(string path, T value) => WriteAllText(path, JsonSerializer.Serialize(value, Options));

        /// <summary>Atomic text write (see the class summary). Throws <see cref="DataSaveException"/> with a user message.</summary>
        public static void WriteAllText(string path, string text)
        {
            string name = Path.GetFileName(path);
            string folder = Path.GetDirectoryName(Path.GetFullPath(path));
            byte[] bytes = new UTF8Encoding(false).GetBytes(text);
            string tmp = path + ".tmp";
            try
            {
                Directory.CreateDirectory(folder);
                CheckFreeSpace(folder, bytes.Length, name);
                KeepDailyBackup(path);
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(flushToDisk: true);
                }
                Retry(() =>
                {
                    if (File.Exists(path)) File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true);
                    else File.Move(tmp, path);
                });
            }
            catch (DataSaveException)
            {
                TryDelete(tmp);
                throw;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                TryDelete(tmp);
                AppLog.Error($"Saving {path} failed", ex);
                string why = ex is UnauthorizedAccessException
                    ? "Windows does not allow the app to write there (the file or folder is read-only or protected)"
                    : IsDiskFull(ex) ? "the disk is full" : IsLocked(ex) ? "another program is using the file" : ex.Message;
                throw new DataSaveException($"{name} could not be saved: {why}.\nYour last saved data is unchanged.\nFolder: {folder}", ex);
            }
        }

        /// <summary>The result of <see cref="Load{T}"/>.</summary>
        public sealed class LoadResult<T>
        {
            public T Value { get; init; }
            /// <summary>The file existed (or its backup did) and was read.</summary>
            public bool Found { get; init; }
            /// <summary>A message for the user when the file had to be repaired, replaced by its backup, or could not be read.</summary>
            public string Problem { get; init; }
        }

        /// <summary>
        /// Reads a JSON file. <paramref name="validate"/> may reject a parsed value (return the reason) so the backup is
        /// tried instead. Never throws.
        /// </summary>
        public static LoadResult<T> Load<T>(string path, Func<T, string>? validate = null) where T : class
        {
            string name = Path.GetFileName(path);
            string mainError = null;
            if (File.Exists(path))
            {
                if (TryRead(path, validate, out T value, out mainError))
                    return new LoadResult<T> { Value = value, Found = true };
            }
            string bak = path + ".bak";
            if (File.Exists(bak) && TryRead(bak, validate, out T fromBak, out string bakError))
            {
                string kept = mainError != null ? Quarantine(path) : null;
                AppLog.Warn($"{path}: {mainError ?? "missing"}; loaded {bak}");
                string problem = mainError == null ? null
                    : $"{name} was damaged ({mainError}). The previous copy ({name}.bak) was loaded instead; the changes of the last save may be missing."
                      + (kept != null ? $"\nThe damaged file was kept as {Path.GetFileName(kept)}." : "");
                return new LoadResult<T> { Value = fromBak, Found = true, Problem = problem };
            }
            if (mainError == null) return new LoadResult<T> { Found = false };   // a new installation
            string corrupt = Quarantine(path);
            AppLog.Error($"{path}: {mainError}; no usable backup");
            return new LoadResult<T>
            {
                Found = false,
                Problem = $"{name} could not be read ({mainError}) and there is no usable backup."
                          + (corrupt != null ? $"\nThe damaged file was kept as {Path.GetFileName(corrupt)} in {Path.GetDirectoryName(Path.GetFullPath(path))}." : "")
                          + $"\nDated copies, if any, are in {AppPaths.Backups}."
            };
        }

        private static bool TryRead<T>(string file, Func<T, string> validate, out T value, out string error) where T : class
        {
            value = null;
            error = null;
            try
            {
                string json = Retry(() => File.ReadAllText(file));
                if (string.IsNullOrWhiteSpace(json)) { error = "the file is empty"; return false; }
                value = JsonSerializer.Deserialize<T>(json);
                if (value == null) { error = "the file holds no data"; return false; }
                error = validate?.Invoke(value);
                return error == null;
            }
            catch (JsonException ex) { error = "it is not valid JSON" + (ex.LineNumber.HasValue ? $", line {ex.LineNumber + 1}" : ""); }
            catch (Exception ex) { error = ex.Message; }
            value = null;
            return false;
        }

        /// <summary>Renames a damaged file out of the way (never deletes it). Returns the new path, or null.</summary>
        private static string Quarantine(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string target = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
                File.Move(path, target);
                return target;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not rename damaged {path}", ex);
                return null;
            }
        }

        private static void KeepDailyBackup(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                string stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
                Directory.CreateDirectory(AppPaths.Backups);
                string today = Path.Combine(AppPaths.Backups, $"{stem}-{DateTime.Now:yyyyMMdd}{ext}");
                if (File.Exists(today)) return;
                File.Copy(path, today);
                File.SetAttributes(today, FileAttributes.Normal);    // a read-only data file must not make its backups read-only
                var old = Directory.GetFiles(AppPaths.Backups, $"{stem}-????????{ext}")
                    .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
                    .Skip(BackupGenerations);
                foreach (var f in old) TryDelete(f);
            }
            catch (Exception ex) { AppLog.Warn($"Daily backup of {path} failed", ex); }   // a backup must not block the save
        }

        private static void CheckFreeSpace(string folder, long bytes, string name)
        {
            long free;
            try { free = new DriveInfo(Path.GetPathRoot(folder)).AvailableFreeSpace; }
            catch (Exception) { return; }   // network folders: no reliable answer, let the write decide
            if (free < bytes + SpareBytes)
                throw new DataSaveException($"{name} was not saved: the disk is full ({free / 1048576} MB free).\n" +
                                            "Your last saved data is unchanged. Free some space and save again.\nFolder: " + folder);
        }

        private static T Retry<T>(Func<T> action)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { return action(); }
                catch (IOException ex) when (attempt < 4 && IsLocked(ex)) { Thread.Sleep(150); }
            }
        }

        private static void Retry(Action action) => Retry(() => { action(); return 0; });

        private static bool IsLocked(Exception ex) => ex is IOException && (ex.HResult & 0xFFFF) is 32 or 33;     // sharing / lock violation
        private static bool IsDiskFull(Exception ex) => ex is IOException && (ex.HResult & 0xFFFF) is 112 or 39;  // disk full / handle disk full

        private static void TryDelete(string file)
        {
            try { if (File.Exists(file)) File.Delete(file); } catch (Exception) { }
        }
    }
}
