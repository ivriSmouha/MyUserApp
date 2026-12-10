using System.IO;
using System.Text;
using System.Text.Json;

namespace MyUserApp.Services
{
    /// <summary>
    /// G-5: an append-only record of who did what: one JSON line per event (UTC time, user, action, report, detail) in
    /// <c>&lt;DataRoot&gt;\audit\audit-yyyy.jsonl</c>. Lines are only ever added; a failure to write never stops the user.
    /// </summary>
    public static class AuditLog
    {
        private static readonly object Gate = new();

        public static string Folder => Path.Combine(AppPaths.DataRoot, "audit");
        public static string CurrentFile => Path.Combine(Folder, $"audit-{DateTime.UtcNow:yyyy}.jsonl");

        public static void Write(string user, string action, Guid? reportId = null, string? detail = null)
        {
            try
            {
                string line = JsonSerializer.Serialize(new
                {
                    utc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                    user = user ?? "",
                    action,
                    report = reportId?.ToString(),
                    detail
                }) + "\n";
                lock (Gate)
                {
                    Directory.CreateDirectory(Folder);
                    using var fs = new FileStream(CurrentFile, FileMode.Append, FileAccess.Write, FileShare.Read);
                    var bytes = new UTF8Encoding(false).GetBytes(line);
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(flushToDisk: true);
                }
            }
            catch (Exception ex) { AppLog.Warn($"Audit line not written: {action}", ex); }
        }
    }
}
