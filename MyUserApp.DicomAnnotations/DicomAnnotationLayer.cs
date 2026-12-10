using System.Globalization;
using System.Text;
using System.Xml.Linq;
using FellowOakDicom;
using FellowOakDicom.IO.Buffer;

namespace MyUserApp.DicomAnnotations
{
    /// <summary>A circle or ellipse in image pixels (origin top-left, y down), as the app and NDEX use them.</summary>
    /// <param name="Cx">Centre column.</param>
    /// <param name="Cy">Centre row, counted from the TOP.</param>
    /// <param name="Rx">Horizontal half-axis.</param>
    /// <param name="Ry">Vertical half-axis.</param>
    /// <param name="RotationDeg">Rotation in degrees, as stored in the file.</param>
    /// <param name="Color">"R G B" (0-255), as stored in the file.</param>
    /// <param name="AdjustedBy">Who moved or resized an AI circle; written as an attribute of EllipseAnnotation
    /// (readers that don't know it, NDEX and the vendor viewer, ignore it). null: no attribute (the vendor's bytes).</param>
    public sealed record ImageEllipse(double Cx, double Cy, double Rx, double Ry, double RotationDeg = 0, string Color = "0 255 0",
                                      string? AdjustedBy = null);

    /// <summary>
    /// The Carestream INDUSTREX annotation layer that the FOD DICOMs carry: private creator (0033,0010) "CSH_NDT",
    /// tag (0033,1070) VR OB holding ISO-8859-1 XML:
    /// <code>&lt;?xml version='1.0' encoding='ISO-8859-1'?&gt;&lt;AnnotationLayer version="1.0"&gt;&lt;EllipseAnnotation&gt;
    /// &lt;Color&gt;0 255 0&lt;/Color&gt;&lt;Linestyle&gt;0&lt;/Linestyle&gt;&lt;Thickness&gt;2.00&lt;/Thickness&gt;&lt;Rotation&gt;-0.00&lt;/Rotation&gt;
    /// &lt;Lock&gt;0&lt;/Lock&gt;&lt;Radii&gt;-145.94 -98.43&lt;/Radii&gt;&lt;Style&gt;1&lt;/Style&gt;&lt;AlphaChannel&gt;1.00&lt;/AlphaChannel&gt;
    /// &lt;Point&gt;1486.78 2976.95&lt;/Point&gt;&lt;/EllipseAnnotation&gt;...&lt;/AnnotationLayer&gt;</code>
    /// (no whitespace, numbers with 2 decimals, value padded with one space to an even length). Point is the centre
    /// with y counted from the BOTTOM: y_file = rows - 1 - y_image. NDEX fod/annotations.py reads exactly this.
    /// </summary>
    public static class DicomAnnotationLayer
    {
        public const ushort Group = 0x0033;
        public const string PrivateCreator = "CSH_NDT";
        public const string Header = "<?xml version='1.0' encoding='ISO-8859-1'?>";
        public const string EmptyLayer = Header + "<AnnotationLayer version=\"1.0\"></AnnotationLayer>";
        static readonly Encoding Latin1 = Encoding.Latin1;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>One EllipseAnnotation element, byte-for-byte in the vendor's layout.</summary>
        public static string EllipseXml(ImageEllipse e, int rows)
        {
            double yFile = rows - 1 - e.Cy;
            string open = e.AdjustedBy == null ? "<EllipseAnnotation>" : $"<EllipseAnnotation AdjustedBy=\"{Attr(e.AdjustedBy)}\">";
            return open +
                   $"<Color>{e.Color}</Color>" +
                   "<Linestyle>0</Linestyle>" +
                   "<Thickness>2.00</Thickness>" +
                   $"<Rotation>{F2(e.RotationDeg)}</Rotation>" +
                   "<Lock>0</Lock>" +
                   $"<Radii>{F2(e.Rx)} {F2(e.Ry)}</Radii>" +
                   "<Style>1</Style>" +
                   "<AlphaChannel>1.00</AlphaChannel>" +
                   $"<Point>{F2(e.Cx)} {F2(yFile)}</Point>" +
                   "</EllipseAnnotation>";
        }

        static string F2(double v) => v.ToString("0.00", Inv);

        /// <summary>
        /// An XML attribute value that survives the layer's ISO-8859-1 encoding: markup characters escaped, characters
        /// outside Latin-1 (Hebrew names) as numeric references.
        /// </summary>
        static string Attr(string text)
        {
            var sb = new StringBuilder();
            foreach (char ch in text)
            {
                switch (ch)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    default:
                        if (ch > 0xFF || ch < 0x20) sb.Append("&#x").Append(((int)ch).ToString("X")).Append(';');
                        else sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// The new layer text: the existing layer's elements kept verbatim (inspector circles drawn in the vendor
        /// viewer, other annotation types), followed by the given ellipses.
        /// </summary>
        public static string BuildLayer(string? existingXml, IEnumerable<ImageEllipse> add, int rows)
        {
            string body = string.Concat(add.Select(e => EllipseXml(e, rows)));
            string baseXml = existingXml?.TrimEnd('\0', ' ', '\r', '\n', '\t') ?? "";
            const string close = "</AnnotationLayer>";
            int at = baseXml.LastIndexOf(close, StringComparison.Ordinal);
            if (at >= 0 && baseXml.Contains("<AnnotationLayer", StringComparison.Ordinal))
                return baseXml.Substring(0, at) + body + baseXml.Substring(at);
            // an empty-element layer (<AnnotationLayer version="1.0"/>) or nothing usable: start a new layer
            if (baseXml.Contains("<AnnotationLayer", StringComparison.Ordinal) && baseXml.EndsWith("/>", StringComparison.Ordinal))
            {
                int open = baseXml.LastIndexOf("/>", StringComparison.Ordinal);
                return baseXml.Substring(0, open) + ">" + body + close;
            }
            return Header + "<AnnotationLayer version=\"1.0\">" + body + close;
        }

        /// <summary>Latin-1 bytes padded with one space to an even length, as the vendor stores them.</summary>
        public static byte[] Encode(string xml)
        {
            var b = Latin1.GetBytes(xml);
            if (b.Length % 2 == 1) { Array.Resize(ref b, b.Length + 1); b[^1] = (byte)' '; }
            return b;
        }

        /// <summary>Element number of the CSH_NDT private block in group 0033 (normally 0x10), or -1.</summary>
        public static int FindBlock(DicomDataset ds)
        {
            for (ushort e = 0x10; e <= 0xFF; e++)
            {
                var t = new DicomTag(Group, e);
                if (ds.Contains(t) && ds.GetString(t)?.Trim() == PrivateCreator) return e;
            }
            return -1;
        }

        /// <summary>
        /// The element (group 0033, given element number) whatever private creator fo-dicom attached to its tag:
        /// read from a file it is keyed "(0033,1070:CSH_NDT)", built in memory it may be plain "(0033,1070)".
        /// </summary>
        static DicomItem? FindItem(DicomDataset ds, ushort element) =>
            ds.FirstOrDefault(i => i.Tag.Group == Group && i.Tag.Element == element);

        static string? ItemText(DicomItem? item)
        {
            if (item is not DicomElement el) return null;
            if (el is DicomStringElement se) return se.Get<string>();      // some writers store it as text
            var bytes = el.Buffer?.Data;
            return bytes is { Length: > 0 } ? Latin1.GetString(bytes).Split('\0')[0] : null;
        }

        /// <summary>The annotation XML stored in the dataset, or null.</summary>
        public static string? ReadXml(DicomDataset ds)
        {
            int block = FindBlock(ds);
            if (block < 0) block = 0x10;        // NDEX reads (0033,1070) whatever the creator says
            return ItemText(FindItem(ds, (ushort)((block << 8) | 0x70)))?.Trim();
        }

        /// <summary>
        /// Reads the ellipses of the layer, in image coordinates (y from the top), like NDEX fod/annotations.py
        /// read_annotations: radii as absolute values, rotation in degrees as stored.
        /// </summary>
        public static List<ImageEllipse> ReadEllipses(DicomDataset ds)
        {
            int rows = ds.GetSingleValue<ushort>(DicomTag.Rows);
            return ParseEllipses(ReadXml(ds), rows);
        }

        public static List<ImageEllipse> ParseEllipses(string? xml, int rows)
        {
            var res = new List<ImageEllipse>();
            if (string.IsNullOrWhiteSpace(xml)) return res;
            int lt = xml.IndexOf('<');
            if (lt < 0) return res;
            var root = XDocument.Parse(xml.Substring(lt)).Root;
            if (root == null) return res;
            foreach (var el in root.Elements("EllipseAnnotation"))
            {
                var pt = (el.Element("Point")?.Value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var rad = (el.Element("Radii")?.Value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (pt.Length < 2 || rad.Length < 2) continue;
                double.TryParse(el.Element("Rotation")?.Value, NumberStyles.Float, Inv, out double rot);
                res.Add(new ImageEllipse(
                    double.Parse(pt[0], Inv), rows - 1 - double.Parse(pt[1], Inv),
                    Math.Abs(double.Parse(rad[0], Inv)), Math.Abs(double.Parse(rad[1], Inv)),
                    rot, el.Element("Color")?.Value ?? "", (string?)el.Attribute("AdjustedBy")));
            }
            return res;
        }

        /// <summary>
        /// Adds the ellipses to the dataset's annotation layer (keeping what is already there) and stores it in
        /// (0033,1070) under private creator CSH_NDT, adding the creator if the file has none.
        /// Returns a warning when the layer could not go to (0033,1070) itself, or null.
        /// </summary>
        public static string? AddEllipses(DicomDataset ds, IEnumerable<ImageEllipse> ellipses)
        {
            int rows = ds.GetSingleValue<ushort>(DicomTag.Rows);
            string? warning = null;
            int block = FindBlock(ds);
            if (block < 0)
            {
                var c10 = new DicomTag(Group, 0x0010);
                if (!ds.Contains(c10)) block = 0x10;
                else
                {
                    for (ushort e = 0x11; e <= 0xFF && block < 0; e++)
                        if (!ds.Contains(new DicomTag(Group, e))) block = e;
                    if (block < 0) throw new InvalidOperationException("No free private block in group 0033.");
                    warning = $"(0033,0010) belongs to another private creator; the circles were written to block 0x{block:X2} " +
                              "(the vendor viewer finds them, NDEX's reader only looks at (0033,1070)).";
                }
                ds.AddOrUpdate(new DicomLongString(new DicomTag(Group, (ushort)block), PrivateCreator));
            }
            ushort element = (ushort)((block << 8) | 0x70);
            var existingItem = FindItem(ds, element);
            string? existingXml = ItemText(existingItem);
            // R4-M6: a circle the layer already has (re-saving an exported .dcm, or a report circle drawn on a stored one)
            // is not written a second time; the stored element stays byte-for-byte as it is
            var stored = SafeParse(existingXml, rows);
            var add = ellipses.Where(e => !stored.Any(s => SameCircle(s, e))).ToList();
            string xml = BuildLayer(existingXml, add, rows);
            if (existingItem != null) ds.Remove(existingItem.Tag);
            ds.Add(new DicomOtherByte(new DicomTag(Group, element, PrivateCreator), new MemoryByteBuffer(Encode(xml))));
            return warning;
        }

        /// <summary>Equal within half a pixel in centre and radii (the file stores 2 decimals).</summary>
        public static bool SameCircle(ImageEllipse a, ImageEllipse b) =>
            Math.Abs(a.Cx - b.Cx) <= 0.5 && Math.Abs(a.Cy - b.Cy) <= 0.5 &&
            Math.Abs(a.Rx - b.Rx) <= 0.5 && Math.Abs(a.Ry - b.Ry) <= 0.5;

        static List<ImageEllipse> SafeParse(string? xml, int rows)
        {
            try { return ParseEllipses(xml, rows); }
            catch (System.Xml.XmlException) { return new List<ImageEllipse>(); }    // unreadable layer: kept verbatim, nothing de-duplicated
        }

        /// <summary>
        /// Writes a copy of a DICOM file with the ellipses added to its annotation layer. Every other element,
        /// the pixel data included, is written back unchanged.
        /// </summary>
        public static string? WriteAnnotatedCopy(string sourcePath, string destinationPath, IEnumerable<ImageEllipse> ellipses)
            => WriteAnnotatedCopy(sourcePath, destinationPath, (_, _) => ellipses);

        /// <param name="makeEllipses">Gets (columns, rows) of the picture and returns the ellipses in image pixels.</param>
        public static string? WriteAnnotatedCopy(string sourcePath, string destinationPath, Func<int, int, IEnumerable<ImageEllipse>> makeEllipses)
        {
            if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destinationPath), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The annotated copy must not overwrite the source picture.", nameof(destinationPath));
            var file = DicomFile.Open(sourcePath, FileReadOption.ReadAll);
            int cols = file.Dataset.GetSingleValue<ushort>(DicomTag.Columns);
            int rows = file.Dataset.GetSingleValue<ushort>(DicomTag.Rows);
            string? warning = AddEllipses(file.Dataset, makeEllipses(cols, rows).ToList());
            string tmp = destinationPath + ".tmp";
            // explicit-length sequences and items, as the vendor files have them: NDEX's minimal reader (fod/dcm.py,
            // used by predict_fod.py) stops at undefined lengths, fo-dicom's default
            file.Save(tmp, new FellowOakDicom.IO.Writer.DicomWriteOptions { ExplicitLengthSequences = true, ExplicitLengthSequenceItems = true });
            File.Move(tmp, destinationPath, overwrite: true);
            return warning;
        }
    }
}
