using System.IO;

namespace MyUserApp.Services
{
    /// <summary>
    /// D7: the order of the inspection pictures (L7, L8, ... L22 / R7 ... R22), used by Report Entry, the editor and the
    /// Excel report's cell map. Names outside the list go last.
    /// </summary>
    public static class ImageOrder
    {
        /// <summary>The picture codes after the side letter, in report order.</summary>
        public static readonly IReadOnlyList<string> Codes = new[]
        {
            "7", "8", "9", "10", "11", "11A", "12", "12A", "13", "14", "15", "16",
            "17H", "18H", "17", "18", "19", "20", "21H", "22H", "21", "22"
        };

        /// <summary>The position of a picture in the report order ("R11A.dcm" → 5), or int.MaxValue.</summary>
        public static int Rank(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path ?? "").Trim().ToUpperInvariant();
            string code = name.Length > 1 ? name.Substring(1) : name;
            int i = Codes.ToList().IndexOf(code);
            return i < 0 ? int.MaxValue : i;
        }

        /// <summary>Paths in report order, then by name.</summary>
        public static IEnumerable<T> Sort<T>(IEnumerable<T> items, Func<T, string> path) =>
            items.OrderBy(x => Rank(path(x))).ThenBy(x => path(x), StringComparer.OrdinalIgnoreCase);
    }
}
