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
    /// <summary>FOD detection: running the detector, its notes and its progress.</summary>
    public partial class ImageEditorViewModel
    {
        /// <summary>
        /// Runs the FOD detector (NDEX models, in process) on the image on screen and draws its alarms as AI circles.
        /// While it runs the other pictures stay usable, the status shows progress and a Cancel button (R4-M4). The
        /// result goes to the image that was analysed, as one undo step in that image's history, even if another image
        /// is on screen by then. A new run replaces that image's untouched AI circles; circles the inspector moved or
        /// resized are kept (R4-M1). The detector's warnings and a move to the CPU are shown, and kept with the report
        /// (R4-H2). One run at a time.
        /// </summary>
        private async Task RunAiAnalysis()
        {
            if (IsAiLoading) return;                       // re-entry guard (double click)
            var item = SelectedImage;
            if (item == null)
            {
                MessageBox.Show("Please select an image before running FOD detection.", "No Image Selected");
                return;
            }
            string path = item.FilePath;
            if (!IsDicomFile(path))
            {
                MessageBox.Show("זיהוי FOD פועל רק על תמונות DICOM (.dcm) המקוריות.\nFOD detection works on the original DICOM (.dcm) X-ray pictures only.",
                                "FOD Detection", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // the annotation collection of the analysed image, captured before the await
            if (!_sessionAnnotations.TryGetValue(path, out var target))
            {
                target = new ObservableCollection<AnnotationModel>();
                _sessionAnnotations[path] = target;
            }

            var cts = new CancellationTokenSource();
            _detectCts = cts;
            _detectingPath = path;
            IsAiLoading = true;
            StartProgress(path);
            try
            {
                var loaded = _loadedDicom is { } l && l.Path == path ? l.File : null;
                var detection = await FodDetectionService.Instance.DetectForEditorAsync(path, loaded, cts.Token);

                // the image may have been removed from the report while the detector ran
                if (!_report.ImagePaths.Contains(path) && !ImageThumbnails.Any(t => t.FilePath == path))
                {
                    AiStatusText = "";
                    return;
                }

                var command = new ReplaceAiAnnotationsCommand(target, detection.Annotations, detection.Width > 0 ? (double)detection.Height / detection.Width : 1.0);
                if (command.ChangesSomething)
                {
                    if (SelectedAnnotation != null && SelectedAnnotation.Author == AuthorType.AI && target.Contains(SelectedAnnotation))
                        SelectedAnnotation = null;
                    ExecuteOn(path, command);               // undoable on its own picture
                }

                var notes = new List<string> { Summary(detection, command, path) };
                notes.AddRange(detection.Warnings.Select(w => "⚠ " + w));
                if (detection.Device == "CPU" && detection.ProviderNote != null)
                    notes.Add("⚠ The GPU could not be used; detection runs on the CPU and takes about 90 s per picture.");
                else if (detection.ProviderNote != null)
                    notes.Add("⚠ " + detection.ProviderNote);
                if (detection.ProviderNote != null) AppLog.Warn("FOD detector: " + detection.ProviderNote);
                notes.Add($"Detector: {FodDetectionService.DetectorVersion}; app {ReportService.CurrentAppVersion}");   // G-24
                _report.AiNotesByImage[path] = notes;
                RefreshDirty();
                if (detection.SwitchedToCpu)                 // said once, in plain words, when it happens
                    StatusNotice = "The GPU stopped working for FOD detection; the detector now uses the CPU (about 90 s per picture) until the app is restarted.";

                if (SelectedImage?.FilePath == path) ShowAiNotesOf(path);
                else AiStatusText = $"{Path.GetFileName(path)}: " + string.Join("\n", notes);
            }
            catch (OperationCanceledException)
            {
                AiStatusText = $"Detection on {Path.GetFileName(path)} cancelled. Nothing was changed.";
            }
            catch (FodSetupException ex)
            {
                AppLog.Error("FOD detector setup", ex);
                AiStatusText = ex.UserMessage;
                MessageBox.Show("גלאי ה-FOD אינו מותקן כראוי. הבדיקה הידנית אינה מושפעת. פנה לתמיכה.\n" + ex.UserMessage + "\n\n(Details: " + AppLog.CurrentFile + ")",
                                "FOD detector unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex) when (ex is FodInputException or NotSupportedException)
            {
                AppLog.Warn($"FOD detection not possible on {path}: {ex.Message}");
                AiStatusText = $"{Path.GetFileName(path)}: {ex.Message}";
                MessageBox.Show($"לא ניתן להריץ זיהוי FOD על התמונה הזו.\n{ex.Message}", "FOD Detection", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                AppLog.Error($"FOD detection on {path} failed", ex);
                AiStatusText = "FOD detection failed: " + ex.Message;
                MessageBox.Show($"שגיאה בזיהוי FOD / FOD detection failed:\n{ex.Message}\n\n(Details: {AppLog.CurrentFile})", "שגיאה", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                StopProgress();
                if (ReferenceEquals(_detectCts, cts)) _detectCts = null;
                cts.Dispose();
                _detectingPath = null;
                IsAiLoading = false;
                OnPropertyChanged(nameof(DetectButtonText));
                OnPropertyChanged(nameof(DetectButtonToolTip));
            }
        }

        private static string Summary(EditorDetection d, ReplaceAiAnnotationsCommand c, string path)
        {
            string text = $"Detected {d.Annotations.Count} in {d.Seconds:0.0} s ({d.Device})";
            if (c.KeptCount > 0)
                text += $"; {c.KeptCount} AI circle(s) you adjusted kept, {c.AddedCount} new";
            return text;
        }

        /// <summary>Shows what the last detection of this picture said (kept with the report), or nothing.</summary>
        private void ShowAiNotesOf(string path)
        {
            AiStatusText = path != null && _report.AiNotesByImage.TryGetValue(path, out var notes) && notes?.Count > 0
                ? string.Join("\n", notes)
                : "";
        }

        private void CancelDetection()
        {
            try { _detectCts?.Cancel(); } catch (ObjectDisposedException) { }
            if (IsAiLoading) AiProgressText = "Stopping the detection...";
        }

        private void StartProgress(string path)
        {
            string device = FodDetectionService.Instance.Device;
            _detectEstimate = device switch
            {
                "GPU" => "a few seconds on the GPU",
                "CPU" => "about 90 s on the CPU",
                _ => "loading the detector first; up to a minute"
            };
            _detectStarted = DateTime.Now;
            string name = Path.GetFileName(path);
            AiProgressText = $"Detecting FOD in {name}... ({_detectEstimate})";
            _detectTimer?.Stop();
            _detectTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _detectTimer.Tick += (_, _) =>
            {
                if (_detectCts?.IsCancellationRequested == true) return;
                AiProgressText = $"Detecting FOD in {name}... {(DateTime.Now - _detectStarted).TotalSeconds:0} s ({_detectEstimate})";
            };
            _detectTimer.Start();
        }

        private void StopProgress()
        {
            _detectTimer?.Stop();
            _detectTimer = null;
            AiProgressText = "";
        }
    }
}
