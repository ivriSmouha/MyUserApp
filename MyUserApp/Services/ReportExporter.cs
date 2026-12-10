using MyUserApp.DicomAnnotations;
using MyUserApp.Models;
using System.IO;
using System.Text;

namespace MyUserApp.Services
{
    /// <summary>What an export did, for one message at the end (L8, H7, R2-M1).</summary>
    public sealed class ExportOutcome
    {
        public string Folder { get; set; }
        public int Pictures { get; set; }
        public int JpegsWritten { get; set; }
        public int DicomsWritten { get; set; }
        /// <summary>"L7.jpg: the picture is damaged ..." — one line per picture or file that was not written.</summary>
        public List<string> Failures { get; } = new List<string>();
        /// <summary>Set when nothing could be exported at all (for example the folder could not be created).</summary>
        public string Fatal { get; set; }

        /// <summary>The completion message: what was written where, and what was not and why.</summary>
        public string Message(string title)
        {
            var sb = new StringBuilder(title);
            if (Fatal != null) return sb.Append("\n\nThe pictures were not exported: ").Append(Fatal).ToString();
            sb.Append($"\n\n{JpegsWritten} of {Pictures} picture(s) exported as JPEG");
            if (DicomsWritten > 0) sb.Append($", {DicomsWritten} DICOM file(s) with the circles");
            sb.Append($"\nFolder: {Folder}");
            if (Failures.Count > 0)
                sb.Append("\n\nNot exported:\n- ").Append(string.Join("\n- ", Failures.Take(20)))
                  .Append(Failures.Count > 20 ? $"\n- and {Failures.Count - 20} more (see the app log)" : "");
            return sb.ToString();
        }
    }

    /// <summary>
    /// Exports report pictures with their circles (one implementation for Save, Export Selected and single export, D2).
    /// Each picture is exported on its own: one that can't be read or written is listed, the others are still exported.
    /// </summary>
    public static class ReportExporter
    {
        public const string ManifestName = ".export-manifest.txt";

        /// <summary>
        /// A unique JPEG name for each picture (R4-L4, M8): "L7.jpg" normally; when two pictures would get the same name
        /// (L7.dcm and L7.jpg), each keeps its extension in the name ("L7_dcm.jpg", "L7_jpg.jpg"), then "_2", "_3".
        /// </summary>
        public static Dictionary<string, string> JpegNames(IEnumerable<string> paths)
        {
            var list = paths.ToList();
            var names = new Dictionary<string, string>();
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var clash = list.GroupBy(p => Path.GetFileNameWithoutExtension(p), StringComparer.OrdinalIgnoreCase)
                            .Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
            foreach (var p in list)
            {
                string stem = Path.GetFileNameWithoutExtension(p);
                if (clash.Contains(p)) stem += "_" + Path.GetExtension(p).TrimStart('.').ToLowerInvariant();
                string name = stem + ".jpg";
                for (int n = 2; !taken.Add(name); n++) name = $"{stem}_{n}.jpg";
                names[p] = name;
            }
            return names;
        }

        /// <summary>
        /// Writes each picture as JPEG with its adjustments and circles into <paramref name="folder"/>, and each DICOM
        /// also as .dcm with the circles in its annotation layer when <paramref name="withDicom"/>. Never throws for one
        /// picture; returns the file names written.
        /// </summary>
        public static List<string> ExportPictures(IReadOnlyList<string> paths,
            IReadOnlyDictionary<string, List<AnnotationModel>> circles,
            IReadOnlyDictionary<string, ImageAdjustmentModel> adjustments,
            string folder, bool withDicom, ExportOutcome outcome)
        {
            var written = new List<string>();
            var names = JpegNames(paths);
            outcome.Pictures += paths.Count;
            foreach (var path in paths)
            {
                string shown = Path.GetFileName(path);
                circles.TryGetValue(path, out var mine);
                mine ??= new List<AnnotationModel>();
                adjustments.TryGetValue(path, out var adj);

                if (withDicom && PictureRenderer.IsDicom(path) && File.Exists(path))
                {
                    string dcmName = Path.GetFileNameWithoutExtension(names[path]) + ".dcm";
                    try
                    {
                        string warn = DicomAnnotationLayer.WriteAnnotatedCopy(path, Path.Combine(folder, dcmName),
                            (w, h) => FodDetectionService.ToEllipses(mine, w, h));
                        written.Add(dcmName);
                        outcome.DicomsWritten++;
                        if (warn != null) outcome.Failures.Add($"{dcmName}: {warn}");
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error($"DICOM export of {path} failed", ex);
                        outcome.Failures.Add($"{dcmName}: {Plain(ex)}");
                    }
                }

                try
                {
                    using var bmp = PictureRenderer.Load(path);
                    using var jpeg = PictureRenderer.ComposeJpeg(bmp, mine, adj);
                    PictureRenderer.WriteFileAtomic(Path.Combine(folder, names[path]), ExifCopy.WithSourceExif(path, jpeg.AsSpan()));   // R3-L3
                    written.Add(names[path]);
                    outcome.JpegsWritten++;
                }
                catch (Exception ex)
                {
                    AppLog.Error($"JPEG export of {path} failed", ex);
                    outcome.Failures.Add($"{shown}: {Plain(ex)}");
                }
            }
            return written;
        }

        /// <summary>A reason a user can act on.</summary>
        public static string Plain(Exception ex) => ex switch
        {
            PictureException p => p.Message,
            PathTooLongException => "the file or folder name is too long",
            UnauthorizedAccessException => "Windows does not allow writing there (read-only or protected)",
            IOException io when (io.HResult & 0xFFFF) is 32 or 33 => "the file is open in another program",
            IOException io when (io.HResult & 0xFFFF) is 112 or 39 => "the disk is full",
            _ => ex.Message
        };

        /// <summary>
        /// A folder name made from display text (R2-H1): no invalid characters, no trailing dots or spaces, never "." or
        /// "..", at most 60 characters.
        /// </summary>
        public static string SafeFolderName(string text)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder();
            foreach (char ch in text ?? "") sb.Append(invalid.Contains(ch) ? '_' : ch);
            string s = sb.ToString().Trim().TrimEnd('.', ' ');
            if (s.Length > 60) s = s.Substring(0, 60).TrimEnd('.', ' ');
            if (s.Length == 0 || s.All(c => c == '.' || c == '_')) s = "report";
            return s;
        }

        /// <summary>
        /// The report's own export folder (R2-H2): "&lt;name&gt; [&lt;first 8 of ReportId&gt;]" under the exports folder, so two
        /// reports never share one. Always inside the exports folder (R2-H1).
        /// </summary>
        public static string ReportFolder(InspectionReportModel report)
        {
            string root = AppPaths.Exports;
            string dir = Path.GetFullPath(Path.Combine(root, $"{SafeFolderName(report.ProjectName)} [{report.ReportId.ToString("N").Substring(0, 8)}]"));
            if (!AppPaths.IsInside(dir, root)) throw new InvalidOperationException("Export folder outside the exports folder: " + dir);
            return dir;
        }

        /// <summary>
        /// Exports a saved report into its own folder without ever leaving it half done (R3-M1): the pictures are written
        /// into a new temporary folder next to it, with a manifest of what the app wrote; then the new folder replaces the
        /// old one. Files the user put in the old folder (not in its manifest) are moved into the new one: the app only
        /// deletes files it wrote itself (R2-H2).
        /// </summary>
        public static ExportOutcome ExportReport(InspectionReportModel snapshot)
        {
            var outcome = new ExportOutcome();
            string final;
            try { final = ReportFolder(snapshot); }
            catch (Exception ex) { outcome.Fatal = Plain(ex); return outcome; }
            outcome.Folder = final;
            string temp = final + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                Directory.CreateDirectory(temp);
                var written = ExportPictures(snapshot.ImagePaths, snapshot.AnnotationsByImage, snapshot.AdjustmentsByImage, temp, withDicom: true, outcome);
                File.WriteAllLines(Path.Combine(temp, ManifestName), written, new UTF8Encoding(false));
                SwapIn(temp, final, outcome);
            }
            catch (Exception ex)
            {
                AppLog.Error($"Export of {snapshot.ProjectName} to {final} failed", ex);
                outcome.Fatal = Plain(ex);
                outcome.JpegsWritten = outcome.DicomsWritten = 0;
            }
            finally
            {
                TryDeleteOwnFolder(temp);
            }
            return outcome;
        }

        private static HashSet<string> ReadManifest(string folder)
        {
            string m = Path.Combine(folder, ManifestName);
            return File.Exists(m)
                ? new HashSet<string>(File.ReadAllLines(m).Where(l => l.Length > 0), StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private static void SwapIn(string temp, string final, ExportOutcome outcome)
        {
            if (!Directory.Exists(final))
            {
                Directory.Move(temp, final);
                return;
            }
            var oldOwn = ReadManifest(final);
            var newOwn = ReadManifest(temp);
            string old = final + ".old-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                Directory.Move(final, old);
            }
            catch (IOException)
            {
                // the folder is open somewhere (Explorer, a viewer): update it file by file instead, each file atomically
                foreach (var file in Directory.GetFiles(temp))
                {
                    string name = Path.GetFileName(file);
                    try { File.Move(file, Path.Combine(final, name), overwrite: true); }
                    catch (Exception ex)
                    {
                        AppLog.Warn($"Could not replace {name} in {final}", ex);
                        if (name == ManifestName) continue;
                        string why = FileState.IsInUse(Path.Combine(final, name)) ? "the file is open in another program" : Plain(ex);
                        outcome.Failures.Add($"{name}: {why} (the previous export of it is still there)");
                        if (name.EndsWith(".dcm", StringComparison.OrdinalIgnoreCase)) outcome.DicomsWritten--; else outcome.JpegsWritten--;
                    }
                }
                foreach (var stale in oldOwn.Where(n => !newOwn.Contains(n)))
                    TryDeleteFile(Path.Combine(final, stale));
                return;
            }
            try
            {
                Directory.Move(temp, final);
            }
            catch
            {
                Directory.Move(old, final);       // put the previous export back
                throw;
            }
            // the user's own files (not in the old manifest) go along into the new folder; only the app's files are deleted
            foreach (var file in Directory.GetFiles(old))
            {
                string name = Path.GetFileName(file);
                if (oldOwn.Contains(name) || name == ManifestName) { TryDeleteFile(file); continue; }
                string target = Path.Combine(final, name);
                if (File.Exists(target)) target = Path.Combine(final, Path.GetFileNameWithoutExtension(name) + " (kept)" + Path.GetExtension(name));
                try { File.Move(file, target); }
                catch (Exception ex) { AppLog.Warn($"Could not move {file} into the new export folder; left in {old}", ex); }
            }
            foreach (var dir in Directory.GetDirectories(old))
            {
                try { Directory.Move(dir, Path.Combine(final, Path.GetFileName(dir))); }
                catch (Exception ex) { AppLog.Warn($"Could not move {dir}; left in {old}", ex); }
            }
            try { Directory.Delete(old, recursive: false); }
            catch (Exception ex) { AppLog.Warn($"Old export folder {old} not empty, left in place", ex); }
        }

        private static void TryDeleteFile(string file)
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch (Exception ex) { AppLog.Warn($"Could not delete {file}", ex); }
        }

        /// <summary>Removes a temporary export folder the app created (only inside the exports folder, only if it is one).</summary>
        private static void TryDeleteOwnFolder(string temp)
        {
            try
            {
                if (Directory.Exists(temp) && AppPaths.IsInside(temp, AppPaths.Exports) && Path.GetFileName(temp).Contains(".tmp-"))
                    Directory.Delete(temp, recursive: true);
            }
            catch (Exception ex) { AppLog.Warn($"Could not remove {temp}", ex); }
        }
    }
}
