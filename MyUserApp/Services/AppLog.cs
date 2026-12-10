using System.IO;
using System.Text;

namespace MyUserApp.Services
{
    /// <summary>
    /// A small text log of errors the app handled or could not handle, in &lt;DataRoot&gt;\logs\app-YYYY-MM.log.
    /// Logging never throws: a log that can't be written is skipped.
    /// </summary>
    public static class AppLog
    {
        private static readonly object Gate = new object();

        public static void Error(string what, Exception? ex = null) => Write("ERROR", what, ex);
        public static void Warn(string what, Exception? ex = null) => Write("WARN", what, ex);
        public static void Info(string what) => Write("INFO", what, null);

        /// <summary>The current log file (for messages that tell the user where the details are).</summary>
        public static string CurrentFile
        {
            get
            {
                try { return Path.Combine(AppPaths.Logs, $"app-{DateTime.Now:yyyy-MM}.log"); }
                catch (Exception) { return null; }
            }
        }

        private static void Write(string level, string what, Exception ex)
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz")).Append(' ').Append(level).Append(' ').Append(what);
                if (ex != null) sb.AppendLine().Append("    ").Append(ex.ToString().Replace("\n", "\n    "));
                sb.AppendLine();
                lock (Gate)
                {
                    string file = CurrentFile;
                    if (file == null) return;
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    File.AppendAllText(file, sb.ToString(), new UTF8Encoding(false));
                }
            }
            catch (Exception) { /* the log must never break the app */ }
        }
    }
}
