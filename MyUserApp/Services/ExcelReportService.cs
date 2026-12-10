using ClosedXML.Excel;
using Microsoft.Win32;
using MyUserApp.Models;
using System.IO;

namespace MyUserApp.Services
{
    /// <summary>
    /// The combined L+R Excel/PDF report (M12, M13, D1): one cell map and lookup (the editor and the Hub each had a copy,
    /// one case-sensitive), the header fields filled, the pictures that have no cell listed, and a PDF that can be made
    /// with or without Excel.
    /// </summary>
    public static class ExcelReportService
    {
        public static string TemplatePath => Path.Combine(AppContext.BaseDirectory, "Templates", "מDEX_EXCEL_דוח גוז.xlsx");

        /// <summary>Picture name (L7, R11A, ...) → the cell of its status in the template. Case is ignored.</summary>
        public static readonly IReadOnlyDictionary<string, string> CellMap = BuildMap();

        private static Dictionary<string, string> BuildMap()
        {
            string[] parts = { "7", "8", "9", "10", "11", "11A", "12", "12A", "13", "14", "15", "16", "17H", "18H", "17", "18", "19", "20", "21H", "22H", "21", "22" };
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < parts.Length; i++)
            {
                map["L" + parts[i]] = "I" + (13 + i);
                map["R" + parts[i]] = "D" + (13 + i);
            }
            return map;
        }

        /// <summary>Writes each picture's status into its cell. Returns the pictures that have no cell in the template.</summary>
        public static List<string> FillStatuses(IXLWorksheet ws, InspectionReportModel report)
        {
            var unmapped = new List<string>();
            if (report?.ImageStatuses == null) return unmapped;
            foreach (var path in report.ImagePaths)
            {
                if (!report.ImageStatuses.TryGetValue(path, out var status) || string.IsNullOrEmpty(status)) continue;
                if (status == ViewModels.ImageItemModel.NotReviewed) continue;      // M5: left empty for the inspector
                string name = Path.GetFileNameWithoutExtension(path).Trim();
                if (CellMap.TryGetValue(name, out var cell)) ws.Cell(cell).Value = status;
                else unmapped.Add(Path.GetFileName(path));
            }
            return unmapped;
        }

        /// <summary>
        /// The header (M12): the template's label cells end with a line break and the value goes after it (tail number in
        /// C9, reason in I9). The location of the shot (F9) is not recorded by the app and stays for the inspector.
        /// </summary>
        public static void FillHeader(IXLWorksheet ws, InspectionReportModel report)
        {
            if (report == null) return;
            if (!string.IsNullOrWhiteSpace(report.TailNumber)) ws.Cell("C9").Value = Label(ws, "C9") + "\n" + report.TailNumber;
            if (!string.IsNullOrWhiteSpace(report.Reason)) ws.Cell("I9").Value = Label(ws, "I9") + "\n" + report.Reason;
        }

        private static string Label(IXLWorksheet ws, string cell) =>
            (ws.Cell(cell).GetString() ?? "").Split('\n')[0].TrimEnd();

        /// <summary>The filled workbook of a left and a right report, in a new temp file. Returns its path and the pictures not mapped.</summary>
        public static (string Path, List<string> Unmapped) BuildCombined(InspectionReportModel left, InspectionReportModel right)
        {
            if (!File.Exists(TemplatePath)) throw new FileNotFoundException("The Excel template is missing: " + TemplatePath, TemplatePath);
            string temp = Path.Combine(Path.GetTempPath(), $"CombinedReport_{Guid.NewGuid():N}.xlsx");
            File.Copy(TemplatePath, temp, true);
            var unmapped = new List<string>();
            using (var wb = new XLWorkbook(temp))
            {
                var ws = wb.Worksheet(1);
                FillHeader(ws, left ?? right);
                unmapped.AddRange(FillStatuses(ws, left));
                unmapped.AddRange(FillStatuses(ws, right));
                wb.Save();
            }
            return (temp, unmapped);
        }

        /// <summary>The workbook as a PDF (FreeSpire.XLS, no Excel needed). Call off the UI thread.</summary>
        public static void SaveAsPdf(string xlsxPath, string pdfPath)
        {
            var book = new Spire.Xls.Workbook();
            book.LoadFromFile(xlsxPath);
            string tmp = pdfPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            try
            {
                book.SaveToFile(tmp, Spire.Xls.FileFormat.PDF);
                File.Move(tmp, pdfPath, overwrite: true);
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { } }
        }

        /// <summary>Tests only: replaces the Excel check.</summary>
        internal static Func<bool> ExcelInstalledOverride;

        /// <summary>True when Excel (or another program for .xlsx files) is installed to edit the workbook (M13).</summary>
        public static bool ExcelInstalled()
        {
            if (ExcelInstalledOverride != null) return ExcelInstalledOverride();
            try
            {
                using var excel = Registry.ClassesRoot.OpenSubKey(@"Excel.Application\CLSID");
                if (excel != null) return true;
                using var ext = Registry.ClassesRoot.OpenSubKey(".xlsx");
                string progId = ext?.GetValue("") as string;
                if (string.IsNullOrEmpty(progId)) return false;
                using var open = Registry.ClassesRoot.OpenSubKey(progId + @"\shell\open\command");
                return open?.GetValue("") is string cmd && cmd.Length > 0;
            }
            catch (Exception) { return false; }
        }
    }
}
