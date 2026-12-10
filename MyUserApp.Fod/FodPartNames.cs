using System.Text.RegularExpressions;

namespace MyUserApp.Fod
{
    /// <summary>
    /// Maps a picture's file name to the NDEX part id (deploy.json validated_parts: "7L", "11AL", "17HR", ...).
    /// <list type="bullet">
    /// <item>MyUserApp names: side first, "L7", "R11A", "L17H" -> "7L", "11AR", "17HL".</item>
    /// <item>NDEX / F-15 names: part first, "15R_982_BF", "11AL" -> "15R", "11AL".</item>
    /// <item>F-15I names: "I&lt;shot&gt;&lt;side&gt;_...", shots mapped to F-15 parts as in NDEX AGENTS.md
    /// (1-6 -> 7-12, 7 -> 11A, 8 -> 12A, 9-18 -> 13-22; 19-23 are not F-15 parts).</item>
    /// </list>
    /// </summary>
    internal static class FodPartNames
    {
        static readonly Regex AppStyle = new(@"^(?<side>[LR])(?<num>\d{1,2})(?<suf>[AH])?(?=$|[_\s\-.])", RegexOptions.IgnoreCase);
        static readonly Regex NdexStyle = new(@"^(?<num>\d{1,2})(?<suf>[AH])?(?<side>[LR])(?=$|[_\s\-.])", RegexOptions.IgnoreCase);
        static readonly Regex F15iStyle = new(@"^I(?<shot>\d{1,2})(?<side>[LR])(?=$|[_\s\-.])", RegexOptions.IgnoreCase);

        public sealed record PartInfo(string? Part, string? Note);

        public static PartInfo FromFileName(string pathOrName)
        {
            string name = Path.GetFileNameWithoutExtension(pathOrName).Trim();
            Match m;
            if ((m = F15iStyle.Match(name)).Success)
            {
                int shot = int.Parse(m.Groups["shot"].Value);
                string side = m.Groups["side"].Value.ToUpperInvariant();
                string? p = shot switch
                {
                    >= 1 and <= 6 => (shot + 6).ToString(),
                    7 => "11A",
                    8 => "12A",
                    >= 9 and <= 18 => (shot + 4).ToString(),
                    _ => null
                };
                return p == null
                    ? new PartInfo(null, $"F-15I shot {shot} is not an F-15 part (out of the detector's tested scope).")
                    : new PartInfo(p + side, $"F-15I shot {shot}{side} read as F-15 part {p}{side}.");
            }
            if ((m = AppStyle.Match(name)).Success || (m = NdexStyle.Match(name)).Success)
                return new PartInfo(m.Groups["num"].Value + m.Groups["suf"].Value.ToUpperInvariant() + m.Groups["side"].Value.ToUpperInvariant(), null);
            return new PartInfo(null, null);
        }
    }
}
