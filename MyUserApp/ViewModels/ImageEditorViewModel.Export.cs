using Microsoft.Win32;
using MyUserApp.Fod;
using MyUserApp.Models;
using MyUserApp.Services;
using MyUserApp.ViewModels.Commands;
using SkiaSharp;
using System.Collections.ObjectModel;
using System.IO;
using System.Diagnostics; // לפתיחת הקובץ במחשב
using System.Windows;
using FellowOakDicom;
using MyUserApp.DicomAnnotations;

using System.Windows.Input; // Added for Cursor support

namespace MyUserApp.ViewModels
{
    /// <summary>Exporting: the report folder, Export Selected and the single-picture export.</summary>
    public partial class ImageEditorViewModel
    {
        private async Task ExportSelectedImagesAsync()
        {
            // מנקה פוקוס כדי שה-CheckBox האחרון שעליו לחצת יעדכן את הערך שלו מיד
            Keyboard.ClearFocus();

            // סינון רק של התמונות שסומנו ב-V
            var selected = ImageThumbnails.Where(img => img.IsSelectedForExport).Select(img => img.FilePath).ToList();
            if (!selected.Any())
            {
                MessageBox.Show("לא נבחרו תמונות לייצוא. אנא סמני לפחות תמונה אחת עם V.", "שגיאה", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // בחירת תיקיית יעד
            var folderDialog = new Microsoft.Win32.OpenFolderDialog { Title = "בחר תיקייה לשמירת התמונות המסומנות" };
            if (folderDialog.ShowDialog() != true) return;
            string outputDirectory = folderDialog.FolderName;

            // what is on screen now, copied before the worker starts (edits during the export can't change it)
            var snapshot = BuildSnapshot();
            var outcome = new ExportOutcome { Folder = outputDirectory };
            await Task.Run(() => ReportExporter.ExportPictures(selected, snapshot.AnnotationsByImage, snapshot.AdjustmentsByImage,
                                                              outputDirectory, withDicom: true, outcome));
            MessageBox.Show(outcome.Message("ייצוא הושלם / Export finished"), "ייצוא הושלם", MessageBoxButton.OK,
                            outcome.Failures.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        /// <summary>
        /// Exports every picture of a saved snapshot into the report's own export folder (R2-H1, R2-H2, R3-M1) and says
        /// what was exported where, and what was not and why (L8, H7, R2-M1).
        /// </summary>
        private async Task ExportReportAsync(InspectionReportModel snapshot)
        {
            if (!snapshot.ImagePaths.Any())
            {
                MessageBox.Show("הדוח נשמר. אין תמונות לייצוא.\nReport saved. No images to export.", "Save Complete");
                return;
            }
            var outcome = await Task.Run(() => ReportExporter.ExportReport(snapshot));
            // M5: say (without asking) how many pictures nobody has marked yet
            int notReviewed = snapshot.ImagePaths.Count(p => !snapshot.ImageStatuses.TryGetValue(p, out var st) || st == ImageItemModel.NotReviewed);
            string title = "הדוח נשמר / Report saved" + (notReviewed > 0
                ? $"\n{notReviewed} picture(s) are still \"{ImageItemModel.NotReviewed}\" (not reviewed)." : "");
            MessageBox.Show(outcome.Message(title), "Save Complete", MessageBoxButton.OK,
                            outcome.Fatal == null && outcome.Failures.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        private async void ExportSingleImage(object obj)
        {
            try { await ExportSingleImageAsync(obj as ImageItemModel ?? SelectedImage); }
            catch (Exception ex)     // async void: nothing may escape
            {
                AppLog.Error("Single-image export failed", ex);
                MessageBox.Show($"שגיאה בייצוא התמונה: {ReportExporter.Plain(ex)}", "שגיאה", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task ExportSingleImageAsync(ImageItemModel item)
        {
            if (item == null || string.IsNullOrEmpty(item.FilePath) || !File.Exists(item.FilePath))
            {
                MessageBox.Show("הקובץ לא נמצא.", "שגיאה", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            bool isDicom = PictureRenderer.IsDicom(item.FilePath);
            var saveFileDialog = new SaveFileDialog
            {
                Filter = isDicom
                    ? "JPEG Image (*.jpg;*.jpeg)|*.jpg;*.jpeg|DICOM with circles (*.dcm)|*.dcm"
                    : "JPEG Image (*.jpg;*.jpeg)|*.jpg;*.jpeg",
                DefaultExt = ".jpg",
                FileName = Path.GetFileNameWithoutExtension(item.FilePath) + ".jpg"
            };
            if (saveFileDialog.ShowDialog() != true) return;

            string destinationPath = saveFileDialog.FileName;
            string imagePath = item.FilePath;
            var snapshot = BuildSnapshot();
            snapshot.AnnotationsByImage.TryGetValue(imagePath, out var circles);
            circles ??= new List<AnnotationModel>();
            snapshot.AdjustmentsByImage.TryGetValue(imagePath, out var adjustments);

            // DICOM: the original picture with every circle in its annotation layer (0033,1070)
            if (isDicom && string.Equals(Path.GetExtension(destinationPath), ".dcm", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string warn = await Task.Run(() => SaveDicomWithCircles(imagePath, destinationPath, circles));
                    MessageBox.Show($"קובץ ה-DICOM נשמר עם {circles.Count} סימונים.\nDICOM saved with {circles.Count} circle(s)." + (warn != null ? "\n\n" + warn : ""),
                                    "הצלחה", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    AppLog.Error($"DICOM export of {imagePath} failed", ex);
                    MessageBox.Show($"שגיאה בשמירת ה-DICOM: {ReportExporter.Plain(ex)}", "שגיאה", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return;
            }

            // R4-L2: success only when the file was really written
            string failure = await Task.Run(() =>
            {
                try
                {
                    using var bmp = PictureRenderer.Load(imagePath);
                    using var jpeg = PictureRenderer.ComposeJpeg(bmp, circles, adjustments);
                    PictureRenderer.WriteFileAtomic(destinationPath, ExifCopy.WithSourceExif(imagePath, jpeg.AsSpan()));   // R3-L3
                    return null;
                }
                catch (Exception ex)
                {
                    AppLog.Error($"JPEG export of {imagePath} failed", ex);
                    return ReportExporter.Plain(ex);
                }
            });
            if (failure == null && File.Exists(destinationPath))
                MessageBox.Show("התמונה עם הסימונים יוצאה בהצלחה ל-JPEG!", "הצלחה", MessageBoxButton.OK, MessageBoxImage.Information);
            else
                MessageBox.Show($"התמונה לא יוצאה / The picture was not exported:\n{Path.GetFileName(imagePath)}: {failure ?? "no file was written"}",
                                "שגיאה", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        /// <summary>
        /// Writes a copy of a DICOM picture with the circles (all authors) added to its Carestream annotation layer,
        /// tag (0033,1070), in the format of the original FOD files (y counted from the bottom). The circles already
        /// in the original file are kept; the pixel data is not touched. Returns a warning or null.
        /// </summary>
        private static string SaveDicomWithCircles(string sourcePath, string destinationPath, IReadOnlyList<AnnotationModel> annotations)
        {
            return DicomAnnotationLayer.WriteAnnotatedCopy(sourcePath, destinationPath,
                (width, height) => FodDetectionService.ToEllipses(annotations, width, height));
        }
    }
}
