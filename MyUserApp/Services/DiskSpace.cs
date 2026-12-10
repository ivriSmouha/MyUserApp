using System.IO;

namespace MyUserApp.Services
{
    /// <summary>Free-space warnings (R3-M2): a DICOM picture is 30 MB, and every Save writes it again into the export.</summary>
    public static class DiskSpace
    {
        /// <summary>Below this the user is warned (start-up, Submit, Save); nothing is blocked.</summary>
        public const long WarnBelowBytes = 5L * 1024 * 1024 * 1024;

        /// <summary>Tests only: replaces the free-space reading.</summary>
        internal static Func<string, long> FreeBytesOverride;

        public static long FreeBytes(string folder)
        {
            if (FreeBytesOverride != null) return FreeBytesOverride(folder);
            try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))).AvailableFreeSpace; }
            catch (Exception) { return long.MaxValue; }      // unknown (network path): no warning
        }

        /// <summary>A warning when the disk of <paramref name="folder"/> has less than 5 GB free, or null.</summary>
        public static string LowSpaceWarning(string folder)
        {
            long free = FreeBytes(folder);
            if (free >= WarnBelowBytes) return null;
            return $"Only {free / (1024.0 * 1024 * 1024):0.0} GB is free on the disk of the app's data folder ({folder}).\n" +
                   "Each DICOM picture takes about 30 MB, and each Save writes its export again. " +
                   "Free some space or archive finished reports soon.\nהמקום הפנוי בדיסק עומד להיגמר.";
        }
    }
}
