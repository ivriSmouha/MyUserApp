using Microsoft.Win32;
using MyUserApp.Models;
using MyUserApp.Services;
using MyUserApp.ViewModels.Commands;
using SkiaSharp;
using System.Collections.ObjectModel;
using System.IO;
using ClosedXML.Excel; // לעריכת האקסל
using Spire.Xls;       // להמרה ל-PDF
using System.Diagnostics; // לפתיחת הקובץ במחשב
using System.Windows;
using FellowOakDicom;
using MyUserApp.Models;
using FellowOakDicom.Imaging;
using MyUserApp.DicomAnnotations;

using System.Windows.Input; // Added for Cursor support

namespace MyUserApp.ViewModels
{

    /// <summary> 
    /// ViewModel for the main image editing screen. It manages the state and logic for
    /// viewing images, drawing annotations, adjusting image properties, and saving reports.
    /// </summary>
    public class ImageEditorViewModel : BaseViewModel, IDisposable
    {
        #region Private Fields
        // Core data and state
        // The editor never changes the report object other screens hold: it works on a deep copy (_report) and copies
        // it back only on Save. "Unsaved changes" means "differs from what was last saved" (R4-H1, H3, H6).
        private readonly InspectionReportModel _saved;      // the report as last saved (the object ReportService holds)
        private InspectionReportModel _report;              // the working copy this editor changes
        private string _savedFingerprint;                   // Fingerprint(BuildSnapshot()) at the last save
        private readonly List<string> _pendingFileRemovals = new List<string>();   // app copies to recycle on Save
        private readonly List<string> _copiedThisSession = new List<string>();     // Add Images copies not saved yet
        private bool _isSaving;
        private readonly AuthorType _currentUserRole;
        private SKBitmap _currentBitmap;

        public float LastCanvasWidth => _lastCanvasInfo.Width;
        public float LastCanvasHeight => _lastCanvasInfo.Height;

        // Undo/Redo stacks
        private readonly Stack<IUndoableCommand> _undoStack = new Stack<IUndoableCommand>();
        private readonly Stack<IUndoableCommand> _redoStack = new Stack<IUndoableCommand>();

        // In-memory collections for the current editing session (copies, see above)
        private readonly Dictionary<string, ObservableCollection<AnnotationModel>> _sessionAnnotations = new Dictionary<string, ObservableCollection<AnnotationModel>>();
        private readonly Dictionary<string, ImageAdjustmentModel> _sessionAdjustments = new Dictionary<string, ImageAdjustmentModel>();

        // User interaction state
        private enum InteractionMode { None, Drawing, Panning, Moving, Resizing }
        private InteractionMode _currentMode = InteractionMode.None;

        // moving / resizing a circle: the circle, its geometry when the drag started, where it was grabbed
        private AnnotationModel _editTarget;
        private (double X, double Y, double R) _editBefore;
        private SKPoint _editGrab;              // relative image point
        private SKPoint _editGrabScreen;        // canvas point, for the drag threshold
        private bool _editDragging;

        // the DICOM picture on screen as the loader opened it (handed to the FOD detector)
        private (string Path, DicomFile File)? _loadedDicom;
        private SKPoint _interactionStartPoint;
        private SKPoint _panStartOffset;
        private AnnotationModel _previewAnnotation;

        // Canvas view transformation state
        private float _zoomScale = 1.0f;
        private SKPoint _panOffset = SKPoint.Empty;
        private float _rotationDegrees = 0f;
        private SKImageInfo _lastCanvasInfo;

        // Annotation filter state
        private bool _showInspectorAnnotations = true;
        private bool _showVerifierAnnotations = true;
        private bool _showAiAnnotations = true;

        // ADDED: Private fields to hold the loaded cursor objects.
        private Cursor _defaultCursor;
        private Cursor _drawCursor;
        private Cursor _panCursor;
        #endregion

        #region Public Properties
        public string ProjectName => _report.ProjectName;
        public ObservableCollection<ImageItemModel> ImageThumbnails { get; } = new ObservableCollection<ImageItemModel>();
        public ObservableCollection<AnnotationModel> CurrentAnnotations { get; private set; }

        /// <summary>
        /// Gets a value indicating if there are unsaved changes.
        /// </summary>
        private bool _isDirty;
        public bool IsDirty
        {
            get => _isDirty;
            private set
            {
                if (_isDirty == value) return;
                _isDirty = value;
                OnPropertyChanged();
            }
        }

      


        /// <summary>
        /// The currently selected image path for editing.
        /// </summary>
        private ImageItemModel _selectedImage; // שינוי מ-string ל-ImageItemModel
        public ImageItemModel SelectedImage
        {
            get => _selectedImage;
            set
            {
                if (_selectedImage == value) return;
                _selectedImage = value;

                OnPropertyChanged();
                // שימי לב: כל שאר הפונקציות שקוראות כאן (כמו LoadImageForEditingAsync) 
                // יצטרכו עכשיו להשתמש ב-_selectedImage.FilePath במקום ב-_selectedImage עצמו
                _ = LoadImageForEditingAsync();
            }
        }
        /// <summary>
        /// The currently selected annotation.
        /// </summary>
        private AnnotationModel _selectedAnnotation;
        public AnnotationModel SelectedAnnotation { get => _selectedAnnotation; private set { if (_selectedAnnotation != null) _selectedAnnotation.IsSelected = false; _selectedAnnotation = value; if (_selectedAnnotation != null) _selectedAnnotation.IsSelected = true; OnPropertyChanged(); ((RelayCommand)DeleteAnnotationCommand).RaiseCanExecuteChanged(); InvalidateCanvas(); } }

        #region Filter Properties
        public bool ShowInspectorAnnotations { get => _showInspectorAnnotations; set { _showInspectorAnnotations = value; OnPropertyChanged(); InvalidateCanvas(); } }
        public bool ShowVerifierAnnotations { get => _showVerifierAnnotations; set { _showVerifierAnnotations = value; OnPropertyChanged(); InvalidateCanvas(); } }
        public bool ShowAiAnnotations { get => _showAiAnnotations; set { _showAiAnnotations = value; OnPropertyChanged(); InvalidateCanvas(); } }
        #endregion

        #region Image Adjustment Properties
        public float BrightnessValue
        {
            get
            {
                if (SelectedImage == null || !_sessionAdjustments.ContainsKey(SelectedImage.FilePath)) return 0f;
                return _sessionAdjustments[SelectedImage.FilePath].Brightness;
            }
            set
            {
                if (SelectedImage == null) return;
                if (!_sessionAdjustments.ContainsKey(SelectedImage.FilePath))
                    _sessionAdjustments[SelectedImage.FilePath] = new ImageAdjustmentModel();
                _sessionAdjustments[SelectedImage.FilePath].Brightness = value;
                OnPropertyChanged();
                InvalidateCanvas();
                SetDirty();
            }
        }


        public float ContrastValue
        {
            get
            {
                if (SelectedImage == null || !_sessionAdjustments.ContainsKey(SelectedImage.FilePath)) return 1f;
                return _sessionAdjustments[SelectedImage.FilePath].Contrast;
            }
            set
            {
                if (SelectedImage == null) return;
                if (!_sessionAdjustments.ContainsKey(SelectedImage.FilePath))
                    _sessionAdjustments[SelectedImage.FilePath] = new ImageAdjustmentModel();
                _sessionAdjustments[SelectedImage.FilePath].Contrast = value;
                OnPropertyChanged();
                InvalidateCanvas();
                SetDirty();
            }
        }
        #endregion

        #region Dropdown Sources
        public ObservableCollection<string> AircraftTypes { get; }
        public ObservableCollection<string> TailNumbers { get; }
        public ObservableCollection<string> AircraftSides { get; }
        public ObservableCollection<string> Reasons { get; }
        public ObservableCollection<string> Usernames { get; }
        public ObservableCollection<string> TestDates { get; }
        #endregion

        private bool _isAiLoading;
        public bool IsAiLoading
        {
            get => _isAiLoading;
            set
            {
                if (_isAiLoading == value) return;
                _isAiLoading = value;
                OnPropertyChanged();
                ((RelayCommand)RunAiAnalysisCommand).RaiseCanExecuteChanged();
            }
        }

        /// <summary>A short, non-blocking note for the inspector (for example where a removed image's file was left).</summary>
        private string _statusNotice = "";
        public string StatusNotice
        {
            get => _statusNotice;
            private set { value ??= ""; if (_statusNotice == value) return; _statusNotice = value; OnPropertyChanged(); }
        }

        /// <summary>Result line of the last FOD detection (count, time, warnings), shown next to the Detect button.</summary>
        private string _aiStatusText = "";
        public string AiStatusText
        {
            get => _aiStatusText;
            private set { if (_aiStatusText == value) return; _aiStatusText = value; OnPropertyChanged(); }
        }
        #region Report Detail Properties
        public string ReportAircraftType { get => _report.AircraftType; set { if (_report.AircraftType == value) return; _report.AircraftType = value; UpdateProjectNameAndSetDirty(); OnPropertyChanged(); } }
        public string ReportTailNumber { get => _report.TailNumber; set { if (_report.TailNumber == value) return; _report.TailNumber = value; UpdateProjectNameAndSetDirty(); OnPropertyChanged(); } }
        public string ReportAircraftSide { get => _report.AircraftSide; set { if (_report.AircraftSide == value) return; _report.AircraftSide = value; UpdateProjectNameAndSetDirty(); OnPropertyChanged(); } }
        public string ReportReason { get => _report.Reason; set { if (_report.Reason == value) return; _report.Reason = value; SetDirty(); OnPropertyChanged(); } }
        public string ReportInspectorName { get => _report.InspectorName; set { if (_report.InspectorName == value) return; _report.InspectorName = value; SetDirty(); OnPropertyChanged(); } }
        public string ReportVerifierName { get => _report.VerifierName; set { if (_report.VerifierName == value) return; _report.VerifierName = value; SetDirty(); OnPropertyChanged(); } }
        public string ReportTestDate
        {
            get => _report.TestDate;
            set
            {
                if (_report.TestDate == value) return;
                _report.TestDate = value;
                SetDirty();
                OnPropertyChanged();
            }
        }
        /// <summary>
        /// Updates the project's display name and marks the report as dirty.
        /// </summary>
        private void UpdateProjectNameAndSetDirty()
        {
            _report.ProjectName = InspectionReportModel.BuildProjectName(_report.AircraftType, _report.TailNumber, _report.AircraftSide);   // M7
            OnPropertyChanged(nameof(ProjectName));
            SetDirty();
        }
        #endregion

        #region Role Switching Properties
        public bool IsDualRoleUser { get; }
        private AuthorType _activeRole;
        public AuthorType ActiveRole { get => _activeRole; private set { _activeRole = value; OnPropertyChanged(); } }
        #endregion

        // ADDED: This new public property will be bound to the UI to control the cursor.
        private Cursor _currentCanvasCursor;
        public Cursor CurrentCanvasCursor
        {
            get => _currentCanvasCursor;
            private set
            {
                _currentCanvasCursor = value;
                OnPropertyChanged();
            }
        }
        #endregion

        #region Commands

        public ICommand GenerateExcelReportCommand { get; }
        public ICommand UndoCommand { get; }
        public ICommand RedoCommand { get; }
        public ICommand DeleteAnnotationCommand { get; }
        public ICommand ResetViewCommand { get; }
        public ICommand RunAiAnalysisCommand { get; }
        public ICommand FinishEditingCommand { get; }
        public ICommand RotateLeftCommand { get; }
        public ICommand RotateRightCommand { get; }
        public ICommand SaveCommand { get; }
        public ICommand AddImagesCommand { get; }
        public ICommand DeleteImageCommand { get; }
        public ICommand SaveOnlyCommand { get; }
        public ICommand ResetBrightnessCommand { get; }
        public ICommand ResetContrastCommand { get; }
        public ICommand SwitchRoleCommand { get; }
        public ICommand ExportSingleImageCommand { get; }
        public ICommand ExportSelectedImagesCommand { get; }
        #endregion

        public event Action OnFinished;
        public event Action RequestCanvasInvalidation;

        private async Task ExportSelectedImagesAsync()
        {
            // מנקה פוקוס כדי שה-CheckBox האחרון שעליו לחצת יעדכן את הערך שלו מיד
            Keyboard.ClearFocus();

            // בדיקה מדויקת של כל התמונות ברשימה והסטטוס שלהן
            foreach (var thumb in ImageThumbnails)
            {
                System.Diagnostics.Debug.WriteLine($"File: {Path.GetFileName(thumb.FilePath)} -> IsSelectedForExport = {thumb.IsSelectedForExport}");
            }

            // סינון רק של התמונות שסומנו ב-V
            var selectedImagesToExport = ImageThumbnails.Where(img => img.IsSelectedForExport).ToList();

            if (!selectedImagesToExport.Any())
            {
                MessageBox.Show("לא נבחרו תמונות לייצוא. אנא סמני לפחות תמונה אחת עם V.", "שגיאה", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // בחירת תיקיית יעד
            var folderDialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "בחר תיקייה לשמירת התמונות המסומנות"
            };

            if (folderDialog.ShowDialog() != true)
                return;

            string outputDirectory = folderDialog.FolderName;
            var circlesSnapshot = SnapshotAnnotations(selectedImagesToExport.Select(i => i.FilePath));

            try
            {
                await Task.Run(() =>
                {
                    foreach (var item in selectedImagesToExport)
                    {
                        string imagePath = item.FilePath;
                        if (!File.Exists(imagePath)) continue;

                        _sessionAdjustments.TryGetValue(imagePath, out var adjustments);

                        SKBitmap originalBitmap = null;
                        string ext = Path.GetExtension(imagePath).ToLower();

                        // DICOM pictures: also a .dcm with the circles embedded (0033,1070)
                        if (ext == ".dcm" || ext == ".dicom")
                        {
                            SaveDicomWithCircles(imagePath,
                                Path.Combine(outputDirectory, Path.GetFileNameWithoutExtension(imagePath) + ".dcm"),
                                circlesSnapshot[imagePath]);
                        }

                        // טעינת תמונה (תמיכה רגילה או DICOM)
                        if (ext == ".dcm" || ext == ".dicom")
                        {
                            var file = DicomFile.Open(imagePath);
                            var dicomImage = new DicomImage(file.Dataset);

                            using (var renderedImage = dicomImage.RenderImage())
                            using (var bitmap = renderedImage.As<System.Drawing.Bitmap>())
                            using (var stream = new MemoryStream())
                            {
                                bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                                stream.Position = 0;
                                originalBitmap = SKBitmap.Decode(stream);
                            }
                        }
                        else
                        {
                            using (var tempStream = new MemoryStream(File.ReadAllBytes(imagePath)))
                            {
                                originalBitmap = SKBitmap.Decode(tempStream);
                            }
                        }

                        if (originalBitmap == null) continue;

                        using (originalBitmap)
                        using (var exportSurface = SKSurface.Create(new SKImageInfo(originalBitmap.Width, originalBitmap.Height)))
                        {
                            var canvas = exportSurface.Canvas;

                            using (var bitmapPaint = new SKPaint { ColorFilter = CreateColorFilter(adjustments?.Brightness ?? 0f, adjustments?.Contrast ?? 1f) })
                            {
                                canvas.DrawBitmap(originalBitmap, 0, 0, bitmapPaint);
                            }

                            // ציור האנוטציות במידת وجودן
                            if (_sessionAnnotations.TryGetValue(imagePath, out var annotationsForThisImage))
                            {
                                using (var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 4 })
                                {
                                    foreach (var annotation in annotationsForThisImage)
                                    {
                                        paint.Color = GetAnnotationSKColor(annotation);
                                        canvas.DrawOval(
                                            (float)(annotation.CenterX * originalBitmap.Width),
                                            (float)(annotation.CenterY * originalBitmap.Height),
                                            (float)(annotation.Radius * originalBitmap.Width),
                                            (float)(annotation.Radius * originalBitmap.Width),
                                            paint
                                        );
                                    }
                                }
                            }

                            // שמירה אוטומטית של התמונה כ-JPG בתיקייה שנבחרה
                            string outputFileName = Path.ChangeExtension(Path.GetFileName(imagePath), ".jpg");
                            string outputFilePath = Path.Combine(outputDirectory, outputFileName);

                            using (var image = exportSurface.Snapshot())
                            using (var data = image.Encode(SKEncodedImageFormat.Jpeg, 95))
                            using (var stream = File.OpenWrite(outputFilePath))
                            {
                                data.SaveTo(stream);
                            }
                        }
                    }
                });

                MessageBox.Show($"כל {selectedImagesToExport.Count} התמונות המסומנות יוצאו בהצלחה לתיקייה:\n{outputDirectory}", "ייצוא הושלם", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"שגיאה במהלך הייצוא המרוכז: {ex.Message}", "שגיאה", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Initializes the Image Editor ViewModel with a specific report and user role.
        /// </summary>
        public ImageEditorViewModel(InspectionReportModel report, UserModel user, AuthorType role)
        {
            _saved = report ?? throw new ArgumentNullException(nameof(report));
            _currentUserRole = role;
            ActiveRole = role;

            IsDualRoleUser = !string.IsNullOrEmpty(report.InspectorName) &&
                             UserService.SameName(report.InspectorName, user.Username) &&
                             UserService.SameName(report.VerifierName, user.Username);

            LoadSessionFrom(_saved);
            var options = OptionsService.Instance.Options;
            AircraftTypes = new ObservableCollection<string>(options.AircraftTypes);
            TailNumbers = new ObservableCollection<string>(options.TailNumbers);
            AircraftSides = new ObservableCollection<string>(options.AircraftSides);
            Reasons = new ObservableCollection<string>(options.Reasons);
            Usernames = new ObservableCollection<string>(UserService.Instance.Users.Select(u => u.Username));
            TestDates = new ObservableCollection<string>(options.TestDates);
            ExportSelectedImagesCommand = new RelayCommand(async _ => await ExportSelectedImagesAsync());

            UndoCommand = new RelayCommand(Undo, CanUndo);
            RedoCommand = new RelayCommand(Redo, CanRedo);
            DeleteAnnotationCommand = new RelayCommand(DeleteSelectedAnnotation, _ => SelectedAnnotation != null);
            ResetViewCommand = new RelayCommand(ResetView);
            RunAiAnalysisCommand = new RelayCommand(async _ => await RunAiAnalysis(), _ => !IsAiLoading && SelectedImage != null);
            RotateLeftCommand = new RelayCommand(_ => Rotate(-90));
            RotateRightCommand = new RelayCommand(_ => Rotate(90));
            AddImagesCommand = new RelayCommand(AddImages);
            DeleteImageCommand = new RelayCommand(async _ => await DeleteSelectedImageAsync(), _ => SelectedImage != null); ResetBrightnessCommand = new RelayCommand(_ => BrightnessValue = 0f, _ => SelectedImage != null);
            ResetContrastCommand = new RelayCommand(_ => ContrastValue = 1f, _ => SelectedImage != null);
            SwitchRoleCommand = new RelayCommand(SwitchActiveRole, _ => IsDualRoleUser);
            FinishEditingCommand = new RelayCommand(async _ => await HandleFinishEditingAsync());
            SaveOnlyCommand = new RelayCommand(async _ => await SaveAndExportFullReportAsync());
            SaveCommand = new RelayCommand(async _ => await SaveAndExportFullReportAsync());

            GenerateExcelReportCommand = new RelayCommand(async _ => await GenerateExcelReportAsync());
            ExportSingleImageCommand = new RelayCommand(ExportSingleImage);
            // ADDED: Call the new method to initialize cursors.
            InitializeCursors();
        }

        #region Core Logic
        /// <summary>
        /// Asynchronously initializes the ViewModel, loading the first image.
        /// </summary>
        public async Task InitializeAsync()
        {
            if (ImageThumbnails.Any())
            {
                SelectedImage = ImageThumbnails.First();
            }
            else
            {
                await LoadImageForEditingAsync();
            }
            RefreshDirty();
        }

        /// <summary>
        /// (Re)builds the editor's working copy from a saved report: thumbnails with their status, copies of the circles
        /// and adjustments. Nothing the editor changes afterwards touches <paramref name="saved"/>.
        /// </summary>
        private void LoadSessionFrom(InspectionReportModel saved)
        {
            _report = saved.Clone();
            _sessionAnnotations.Clear();
            _sessionAdjustments.Clear();
            ImageThumbnails.Clear();
            foreach (var path in _report.ImagePaths)
            {
                var item = new ImageItemModel(path, SetDirty);
                if (_report.ImageStatuses.TryGetValue(path, out var status) && status != null) item.Status = status;
                ImageThumbnails.Add(item);
            }
            foreach (var entry in _report.AnnotationsByImage)
                _sessionAnnotations[entry.Key] = new ObservableCollection<AnnotationModel>(entry.Value);
            foreach (var entry in _report.AdjustmentsByImage)
                _sessionAdjustments[entry.Key] = entry.Value;
            _savedFingerprint = Fingerprint(BuildSnapshot());
        }

        /// <summary>
        /// The report as it would be saved now: metadata and image list of the working copy, the circles, statuses and
        /// adjustments of the session. All new objects, so it can be written on another thread or kept as the saved state.
        /// Empty circle lists and neutral adjustments are left out (they mean the same as none).
        /// </summary>
        private InspectionReportModel BuildSnapshot()
        {
            var s = _report.Clone();
            s.AnnotationsByImage = new Dictionary<string, List<AnnotationModel>>();
            s.AdjustmentsByImage = new Dictionary<string, ImageAdjustmentModel>();
            s.ImageStatuses = new Dictionary<string, string>();
            foreach (var path in s.ImagePaths)
            {
                if (_sessionAnnotations.TryGetValue(path, out var list) && list.Count > 0)
                    s.AnnotationsByImage[path] = list.Select(a => a.Clone()).ToList();
                if (_sessionAdjustments.TryGetValue(path, out var adj) && adj != null && !adj.IsNeutral)
                    s.AdjustmentsByImage[path] = adj.Clone();
            }
            foreach (var thumb in ImageThumbnails)
                s.ImageStatuses[thumb.FilePath] = thumb.Status;
            return s;
        }

        /// <summary>What "unsaved changes" compares: the saved content, without the save time.</summary>
        private static string Fingerprint(InspectionReportModel snapshot)
        {
            var keep = snapshot.LastModifiedDate;
            snapshot.LastModifiedDate = default;
            string json = System.Text.Json.JsonSerializer.Serialize(snapshot);
            snapshot.LastModifiedDate = keep;
            return json;
        }

        /// <summary>Recomputes <see cref="IsDirty"/>: true exactly when the editor's content differs from the last save.</summary>
        private void RefreshDirty()
        {
            IsDirty = Fingerprint(BuildSnapshot()) != _savedFingerprint;
        }

        /// <summary>
        /// Loads the currently selected image and its associated annotations into the editor.
        private async Task LoadImageForEditingAsync()
        {
            _currentBitmap?.Dispose();
            _currentBitmap = null;
            _loadedDicom = null;

            if (SelectedImage == null || !File.Exists(SelectedImage.FilePath))
            {
                CurrentAnnotations = new ObservableCollection<AnnotationModel>();
                OnPropertyChanged(nameof(CurrentAnnotations));
                InvalidateCanvas();
                return;
            }

            string ext = Path.GetExtension(SelectedImage.FilePath).ToLower();

            try
            {
                // === טעינת קובץ DICOM ===
                if (ext == ".dcm" || ext == ".dicom")
                {
                    string loadingPath = SelectedImage.FilePath;
                    DicomFile loadedFile = null;
                    _currentBitmap = await Task.Run(() =>
                    {
                        var file = DicomFile.Open(SelectedImage.FilePath);
                        loadedFile = file;
                        var dicomImage = new DicomImage(file.Dataset);
                        IImage image = dicomImage.RenderImage();

                        // חילוץ מערך הפיקסלים הגולמי מ-fo-dicom
                        byte[] pixels = image.AsBytes();

                        // יצירת SKBitmap במידות של תמונת ה-DICOM
                        var bitmap = new SKBitmap(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Premul);

                        // העתקת הפיקסלים ישירות לזיכרון של SkiaSharp
                        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);

                        return bitmap;
                    });
                    // the opened picture, handed to the FOD detector so it does not read the file again
                    _loadedDicom = loadedFile != null && SelectedImage?.FilePath == loadingPath ? (loadingPath, loadedFile) : null;
                }
                else
                {
                    using (var tempStream = new MemoryStream(await File.ReadAllBytesAsync(SelectedImage.FilePath)))
                    {
                        _currentBitmap = await Task.Run(() => SKBitmap.Decode(tempStream));
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"טעינת התמונה נכשלה: {ex.Message}", "שגיאת טעינה", MessageBoxButton.OK, MessageBoxImage.Error);
                _currentBitmap = null;
            }

            if (!_sessionAnnotations.TryGetValue(SelectedImage.FilePath, out var existingAnnotations))
            {
                existingAnnotations = new ObservableCollection<AnnotationModel>();
                _sessionAnnotations[SelectedImage.FilePath] = existingAnnotations;
            }
            CurrentAnnotations = existingAnnotations;

            SelectedAnnotation = null;
            ClearHistory();
            ResetView(null);
            OnPropertyChanged(nameof(BrightnessValue));
            OnPropertyChanged(nameof(ContrastValue));
            OnPropertyChanged(nameof(CurrentAnnotations));
            InvalidateCanvas(); // רענון הקנווס להצגת התמונה
        }

        /// <summary>
        /// Saves all changes to the report model and exports the annotated images to a folder.
        /// </summary>

        
        public async Task SaveAndExportFullReportAsync() => await SaveAsync();

        /// <summary>
        /// Saves the editor's content into the report (one deep copy, so later edits don't leak into it) and exports
        /// the pictures. Returns false when the report could not be written (the user has been told; nothing is lost
        /// and the editor stays "unsaved").
        /// </summary>
        public async Task<bool> SaveAsync()
        {
            if (_isSaving) return false;          // a second Save click while one runs
            _isSaving = true;
            try
            {
                var snapshot = BuildSnapshot();
                snapshot.LastModifiedDate = DateTime.Now;
                var before = _saved.Clone();
                _saved.CopyFrom(snapshot);
                if (!ReportService.Instance.UpdateReport(_saved))
                {
                    _saved.CopyFrom(before);      // the report other screens see stays what is on disk
                    return false;
                }
                _savedFingerprint = Fingerprint(snapshot);
                RefreshDirty();

                // images removed from the report: their app copies go to the Recycle Bin now that the report is saved
                foreach (var removed in _pendingFileRemovals.ToList())
                {
                    if (snapshot.ImagePaths.Contains(removed)) continue;   // added back
                    string note = RemoveImageFile(removed);
                    if (note != null) StatusNotice = note;
                }
                _pendingFileRemovals.Clear();
                _copiedThisSession.Clear();

                await ExportReportAsync(snapshot);
                return true;
            }
            finally
            {
                _isSaving = false;
            }
        }

        /// <summary>Exports every picture of a saved snapshot (its own copies, so edits during the export can't break it).</summary>
        private async Task ExportReportAsync(InspectionReportModel _report)
        {
            var _sessionAnnotations = _report.AnnotationsByImage.ToDictionary(e => e.Key, e => new ObservableCollection<AnnotationModel>(e.Value));
            var _sessionAdjustments = _report.AdjustmentsByImage;
            // בדיקה אם יש תמונות לייצוא
            if (!_report.ImagePaths.Any())
            {
                MessageBox.Show("Report data saved. No images to export.", "Save Complete");
                return;
            }

            // הכנת תיקיית הייצוא
            string sanitizedProjectName = string.Join("_", _report.ProjectName.Split(Path.GetInvalidFileNameChars()));
            string outputDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Exported Reports", sanitizedProjectName);

            try
            {
                DeleteExistingExportFolder();
                Directory.CreateDirectory(outputDirectory);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not clean the output directory. It may be open or in use.\n\nError: {ex.Message}", "Export Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            // ייצוא התמונות עם הציורים (Annotations) וההתאמות (Adjustments)
            // DICOM pictures are also saved as .dcm with every circle in the annotation layer (0033,1070)
            var circlesSnapshot = _report.ImagePaths.ToDictionary(p => p, p => _sessionAnnotations.TryGetValue(p, out var l) ? l.ToList() : new List<AnnotationModel>());
            var dicomProblems = new List<string>();
            await Task.Run(() =>
            {
                foreach (var imagePath in _report.ImagePaths)
                {
                    if (!File.Exists(imagePath)) continue;

                    _sessionAdjustments.TryGetValue(imagePath, out var adjustments);

                    SKBitmap originalBitmap = null;
                    string ext = Path.GetExtension(imagePath).ToLower();

                    if (ext == ".dcm" || ext == ".dicom")
                    {
                        try
                        {
                            string dcmOut = Path.Combine(outputDirectory, Path.GetFileNameWithoutExtension(imagePath) + ".dcm");
                            string warn = SaveDicomWithCircles(imagePath, dcmOut, circlesSnapshot[imagePath]);
                            if (warn != null) lock (dicomProblems) dicomProblems.Add($"{Path.GetFileName(imagePath)}: {warn}");
                        }
                        catch (Exception ex)
                        {
                            lock (dicomProblems) dicomProblems.Add($"{Path.GetFileName(imagePath)}: {ex.Message}");
                        }
                    }

                    try
                    {
                        // אם מדובר בקובץ DICOM – טוענים בעזרת fo-dicom
                        if (ext == ".dcm" || ext == ".dicom")
                        {
                            var file = DicomFile.Open(imagePath);
                            var dicomImage = new DicomImage(file.Dataset);

                            using (var renderedImage = dicomImage.RenderImage())
                            using (var bitmap = renderedImage.As<System.Drawing.Bitmap>())
                            using (var stream = new MemoryStream())
                            {
                                bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                                stream.Position = 0;
                                originalBitmap = SKBitmap.Decode(stream);
                            }
                        }
                        else // עבור תמונות רגילות (JPG, PNG וכו')
                        {
                            using (var tempStream = new MemoryStream(File.ReadAllBytes(imagePath)))
                            {
                                originalBitmap = SKBitmap.Decode(tempStream);
                            }
                        }

                        if (originalBitmap == null) continue;

                        using (originalBitmap)
                        using (var exportSurface = SKSurface.Create(new SKImageInfo(originalBitmap.Width, originalBitmap.Height)))
                        {
                            var canvas = exportSurface.Canvas;

                            using (var bitmapPaint = new SKPaint { ColorFilter = CreateColorFilter(adjustments?.Brightness ?? 0f, adjustments?.Contrast ?? 1f) })
                            {
                                canvas.DrawBitmap(originalBitmap, 0, 0, bitmapPaint);
                            }

                            // ציור האנוטציות על התמונה המיוצאת
                            if (_sessionAnnotations.TryGetValue(imagePath, out var annotationsForThisImage))
                            {
                                using (var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 4 })
                                {
                                    foreach (var annotation in annotationsForThisImage)
                                    {
                                        paint.Color = GetAnnotationSKColor(annotation);
                                        canvas.DrawOval(
                                            (float)(annotation.CenterX * originalBitmap.Width),
                                            (float)(annotation.CenterY * originalBitmap.Height),
                                            (float)(annotation.Radius * originalBitmap.Width),
                                            (float)(annotation.Radius * originalBitmap.Width),
                                            paint
                                        );
                                    }
                                }
                            }

                            // שמירת הקובץ המיוצא כתמונת JPEG
                            string outputFileName = Path.ChangeExtension(Path.GetFileName(imagePath), ".jpg");
                            string outputFilePath = Path.Combine(outputDirectory, outputFileName);
                            using (var image = exportSurface.Snapshot())
                            using (var data = image.Encode(SKEncodedImageFormat.Jpeg, 95))
                            using (var stream = File.OpenWrite(outputFilePath))
                            {
                                data.SaveTo(stream);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        // טיפול בלוג/שגיאות במידה ותמונה ספציפית נכשלה בייצוא
                        System.Diagnostics.Debug.WriteLine($"Export failed for {imagePath}: {ex.Message}");
                    }
                }
            });

            if (dicomProblems.Any())
            {
                MessageBox.Show("DICOM files with circles could not be saved for:\n" + string.Join("\n", dicomProblems),
                                "DICOM Export", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            MessageBox.Show($"? תרצה לשמור את כל {_report.ImagePaths.Count} תמונות בפרויקט ");
           // MessageBox.Show($"Report saved and all {_report.ImagePaths.Count} images exported to:\n{outputDirectory}", "Export Complete");
        }

        // מילון המיקומים )
        private readonly Dictionary<string, string> _imageCellMapping = new Dictionary<string, string>
        {
        
        { "L7", "I13" },
        { "L8", "I14" },
        { "L9", "I15" },
        { "L10", "I16" },
        { "L11", "I17" },
        { "L11A", "I18" },
        { "L12", "I19" },
        { "L12A", "I20" },
        { "L13", "I21" },
        { "L14", "I22" },
        { "L15", "I23" },
        { "L16", "I24" },
        { "L17H", "I25" },
        { "L18H", "I26" },
        { "L17", "I27" },
        { "L18", "I28" },
        { "L19", "I29" },
        { "L20", "I30" },
        { "L21H", "I31" },
        { "L22H", "I32" },
        { "L21", "I33" },
        { "L22", "I34" },

        

        
        { "R7", "D13" },
        { "R8", "D14" },
        { "R9", "D15" },
        { "R10", "D16" },
        { "R11", "D17" },
        { "R11A", "D18" },
        { "R12", "D19" },
        { "R12A", "D20" },
        { "R13", "D21" },
        { "R14", "D22" },
        { "R15", "D23" },
        { "R16", "D24" },
        { "R17H", "D25" },
        { "R18H", "D26" },
        { "R17", "D27" },
        { "R18", "D28" },
        { "R19", "D29" },
        { "R20", "D30" },
        { "R21H", "D31" },
        { "R22H", "D32" },
        { "R21", "D33" },
        { "R22", "D34" }
        };

        private async Task GenerateExcelReportAsync()
        {
            try
            {
                // 1. הגדרת נתיבים
                string templatePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Templates", "מDEX_EXCEL_דוח גוז.xlsx");
                if (!File.Exists(templatePath))
                {
                    MessageBox.Show("קובץ תבנית האקסל לא נמצא בתיקיית Templates!");
                    return;
                }

                // יצירת עותק עבודה זמני
                string tempExcelPath = Path.Combine(Path.GetTempPath(), $"Report_{Guid.NewGuid()}.xlsx");
                File.Copy(templatePath, tempExcelPath, true);

                // 2. מילוי נתונים ראשוני עם ClosedXML
                using (var workbook = new XLWorkbook(tempExcelPath))
                {
                    var worksheet = workbook.Worksheet(1); // הגיליון הראשון

                    foreach (var img in ImageThumbnails)
                    {
                        string fileName = Path.GetFileNameWithoutExtension(img.FilePath);
                        if (_imageCellMapping.ContainsKey(fileName))
                        {
                            string cellAddress = _imageCellMapping[fileName];
                            worksheet.Cell(cellAddress).Value = img.Status;
                        }
                    }
                    workbook.Save();
                }

                // 3. פתיחת הקובץ כדי שהמשתמש יוכל לערוך
                // זה יפתח את האקסל המותקן במחשב (או כל תוכנה אחרת שפותחת .xlsx)
                Process.Start(new ProcessStartInfo(tempExcelPath) { UseShellExecute = true });

                // 4. הודעה למשתמש לחכות לסיום העריכה
                MessageBox.Show("קובץ האקסל נפתח.\n" +
                                "אנא בצעי את השינויים הרצויים, שמרי את הקובץ (Ctrl+S) באקסל,\n" +
                                "ורק אז לחצי כאן על אישור כדי להפיק PDF.",
                                "המתנה לעריכה", MessageBoxButton.OK, MessageBoxImage.Information);

                // 5. המרה ל-PDF באמצעות FreeSpire.XLS
                SaveFileDialog saveFileDialog = new SaveFileDialog
                {
                    Filter = "PDF Files (*.pdf)|*.pdf",
                    FileName = "דוח_מסקנות_סופי.pdf"
                };

                if (saveFileDialog.ShowDialog() == true)
                {
                    Spire.Xls.Workbook spireWorkbook = new Spire.Xls.Workbook();
                    spireWorkbook.LoadFromFile(tempExcelPath);
                    spireWorkbook.SaveToFile(saveFileDialog.FileName, Spire.Xls.FileFormat.PDF);

                    MessageBox.Show("הדוח נשמר בהצלחה!", "סיום", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"שגיאה בתהליך: {ex.Message}");
            }
        }

        private async void ExportSingleImage(object obj)
        {
            var item = obj as ImageItemModel ?? SelectedImage;
            if (item == null || string.IsNullOrEmpty(item.FilePath) || !File.Exists(item.FilePath))
            {
                MessageBox.Show("הקובץ לא נמצא.", "שגיאה", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            bool isDicom = IsDicomFile(item.FilePath);
            var saveFileDialog = new SaveFileDialog
            {
                Filter = isDicom
                    ? "JPEG Image (*.jpg;*.jpeg)|*.jpg;*.jpeg|DICOM with circles (*.dcm)|*.dcm"
                    : "JPEG Image (*.jpg;*.jpeg)|*.jpg;*.jpeg",
                DefaultExt = ".jpg",
                FileName = Path.GetFileNameWithoutExtension(item.FilePath) + ".jpg"
            };

            if (saveFileDialog.ShowDialog() != true)
                return;

            string destinationPath = saveFileDialog.FileName;
            string imagePath = item.FilePath;

            // DICOM: the original picture with every circle in its annotation layer (0033,1070)
            if (isDicom && string.Equals(Path.GetExtension(destinationPath), ".dcm", StringComparison.OrdinalIgnoreCase))
            {
                var circles = SnapshotAnnotations(new[] { imagePath })[imagePath];
                try
                {
                    string warn = await Task.Run(() => SaveDicomWithCircles(imagePath, destinationPath, circles));
                    MessageBox.Show($"קובץ ה-DICOM נשמר עם {circles.Count} סימונים.\nDICOM saved with {circles.Count} circle(s)." + (warn != null ? "\n\n" + warn : ""),
                                    "הצלחה", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"שגיאה בשמירת ה-DICOM: {ex.Message}", "שגיאה", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return;
            }

            try
            {
                await Task.Run(() =>
                {
                    _sessionAdjustments.TryGetValue(imagePath, out var adjustments);

                    SKBitmap originalBitmap = null;
                    string ext = Path.GetExtension(imagePath).ToLower();

                    // 1. טעינת התמונה (תמיכה ב-DICOM ותמונות רגילות)
                    if (ext == ".dcm" || ext == ".dicom")
                    {
                        var file = DicomFile.Open(imagePath);
                        var dicomImage = new DicomImage(file.Dataset);

                        using (var renderedImage = dicomImage.RenderImage())
                        using (var bitmap = renderedImage.As<System.Drawing.Bitmap>())
                        using (var stream = new MemoryStream())
                        {
                            bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                            stream.Position = 0;
                            originalBitmap = SKBitmap.Decode(stream);
                        }
                    }
                    else
                    {
                        using (var tempStream = new MemoryStream(File.ReadAllBytes(imagePath)))
                        {
                            originalBitmap = SKBitmap.Decode(tempStream);
                        }
                    }

                    if (originalBitmap == null) return;

                    // 2. יצירת פני השטח לציור התמונה יחד עם האנוטציות
                    using (originalBitmap)
                    using (var exportSurface = SKSurface.Create(new SKImageInfo(originalBitmap.Width, originalBitmap.Height)))
                    {
                        var canvas = exportSurface.Canvas;

                        // החלת בהירות וניגודיות
                        using (var bitmapPaint = new SKPaint { ColorFilter = CreateColorFilter(adjustments?.Brightness ?? 0f, adjustments?.Contrast ?? 1f) })
                        {
                            canvas.DrawBitmap(originalBitmap, 0, 0, bitmapPaint);
                        }

                        // 3. ציור העיגולים (Annotations) על גבי התמונה
                        if (_sessionAnnotations.TryGetValue(imagePath, out var annotationsForThisImage))
                        {
                            using (var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 4 })
                            {
                                foreach (var annotation in annotationsForThisImage)
                                {
                                    paint.Color = GetAnnotationSKColor(annotation);
                                    canvas.DrawOval(
                                        (float)(annotation.CenterX * originalBitmap.Width),
                                        (float)(annotation.CenterY * originalBitmap.Height),
                                        (float)(annotation.Radius * originalBitmap.Width),
                                        (float)(annotation.Radius * originalBitmap.Width),
                                        paint
                                    );
                                }
                            }
                        }

                        // 4. שמירה סופית כקובץ JPEG באיכות גבוהה
                        using (var image = exportSurface.Snapshot())
                        using (var data = image.Encode(SKEncodedImageFormat.Jpeg, 95))
                        using (var stream = File.OpenWrite(destinationPath))
                        {
                            data.SaveTo(stream);
                        }
                    }
                });

                MessageBox.Show("התמונה עם הסימונים יוצאה בהצלחה ל-JPEG!", "הצלחה", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"שגיאה בייצוא התמונה: {ex.Message}", "שגיאה", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// "No, don't save": the editor goes back to exactly what was last saved (positions, sizes, adjustments, added and
        /// removed images, metadata). Copies made by Add Images that were never saved go to the Recycle Bin.
        /// </summary>
        private void RevertUnsavedChanges()
        {
            foreach (var copy in _copiedThisSession.Where(c => !_saved.ImagePaths.Contains(c)).ToList())
                RemoveImageFile(copy);
            _copiedThisSession.Clear();
            _pendingFileRemovals.Clear();
            string selected = SelectedImage?.FilePath;
            _selectedImage = null;
            LoadSessionFrom(_saved);
            ClearHistory();
            OnPropertyChanged(nameof(ProjectName));
            OnPropertyChanged(nameof(ReportAircraftType)); OnPropertyChanged(nameof(ReportTailNumber)); OnPropertyChanged(nameof(ReportAircraftSide));
            OnPropertyChanged(nameof(ReportReason)); OnPropertyChanged(nameof(ReportTestDate));
            OnPropertyChanged(nameof(ReportInspectorName)); OnPropertyChanged(nameof(ReportVerifierName));
            SelectedImage = ImageThumbnails.FirstOrDefault(t => t.FilePath == selected) ?? ImageThumbnails.FirstOrDefault();
            if (SelectedImage == null) { CurrentAnnotations = new ObservableCollection<AnnotationModel>(); OnPropertyChanged(nameof(CurrentAnnotations)); }
            RefreshDirty();
        }

        private const string UnsavedPrompt = "? עשית שינויים תרצה לשמור מצב נוכחי\nYou have unsaved changes. Save them?";

        /// <summary>
        /// Handles the logic for finishing the editing session, prompting to save if needed.
        /// </summary>
        private async Task HandleFinishEditingAsync()
        {
            if (await CanCloseAsync()) OnFinished?.Invoke();
        }

        /// <summary>
        /// Checks if the view can be closed, prompting to save if there are changes. "No" discards them; a failed save
        /// keeps the editor open.
        /// </summary>
        public async Task<bool> CanCloseAsync()
        {
            if (!IsDirty) return true;

            var result = MessageBox.Show(UnsavedPrompt, "Unsaved Changes", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
            if (result == MessageBoxResult.Yes)
                return await SaveAsync();
            if (result == MessageBoxResult.No)
            {
                RevertUnsavedChanges();
                return true;
            }
            return false;
        }

        #endregion

        #region User Interaction and Drawing
        /// <summary>
        /// Main drawing method called by the SkiaSharp canvas view to render the scene.
        /// </summary>
        public void Draw(SKSurface surface, SKImageInfo info)
        {
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Black);
            if (_currentBitmap == null) return;

            if (_lastCanvasInfo.Width != info.Width || _lastCanvasInfo.Height != info.Height)
            {
                _lastCanvasInfo = info;
                FitImageToView();
            }

            canvas.Save();
            canvas.Translate(info.Width / 2f, info.Height / 2f);
            canvas.Translate(_panOffset.X, _panOffset.Y);
            canvas.RotateDegrees(_rotationDegrees);
            canvas.Scale(_zoomScale);

            using (var bitmapPaint = new SKPaint { ColorFilter = CreateColorFilter(BrightnessValue, ContrastValue) })
            {
                canvas.DrawBitmap(_currentBitmap, -_currentBitmap.Width / 2f, -_currentBitmap.Height / 2f, bitmapPaint);
            }

            using (var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke })
            {
                var annotationsToDraw = (CurrentAnnotations ?? Enumerable.Empty<AnnotationModel>()).Where(ShouldShowAnnotation).ToList();
                if (_previewAnnotation != null)
                {
                    annotationsToDraw.Add(_previewAnnotation);
                }

                foreach (var annotation in annotationsToDraw)
                {
                    bool isPreview = annotation == _previewAnnotation;
                    paint.Color = isPreview ? SKColors.White : GetAnnotationSKColor(annotation);
                    paint.StrokeWidth = isPreview || annotation.IsSelected ? (4 / _zoomScale) : (2 / _zoomScale);
                    paint.PathEffect = isPreview ? SKPathEffect.CreateDash(new float[] { 10 / _zoomScale, 10 / _zoomScale }, 0) : null;

                    float circleX = (float)((annotation.CenterX - 0.5) * _currentBitmap.Width);
                    float circleY = (float)((annotation.CenterY - 0.5) * _currentBitmap.Height);
                    float circleR = (float)(annotation.Radius * _currentBitmap.Width);
                    canvas.DrawOval(circleX, circleY, circleR, circleR, paint);
                }
            }
            canvas.Restore();
        }

        /// <summary>
        /// Initiates a drawing or selection action based on user input.
        /// </summary>
        public void StartInteraction(float x, float y, bool isRightClick)
        {
            // שמירת נקודת ההתחלה של האינטראקציה (במונחי מסך)
            _interactionStartPoint = new SKPoint(x, y);

            if (isRightClick)
            {
                // --- מצב גרירה (Panning) ---
                _currentMode = InteractionMode.Panning;
                _panStartOffset = _panOffset; // שמירת האופסט הנוכחי כבסיס לגרירה
                CurrentCanvasCursor = _panCursor;
            }
            else
            {
                // --- מצב ציור/בחירה (לחיצה שמאלית) ---
                // כאן אנחנו משתמשים בלוגיקה שכבר קיימת אצלך ב-StartDrawing המקורי

                SKPoint? imagePoint = ScreenToImageCoordinates(new SKPoint(x, y));

                if (imagePoint == null || imagePoint.Value.X < 0 || imagePoint.Value.X > 1 || imagePoint.Value.Y < 0 || imagePoint.Value.Y > 1)
                {
                    _currentMode = InteractionMode.None;
                    return;
                }

                // בדיקה אם לחצו על עיגול קיים
                AnnotationModel clickedAnnotation = CheckForAnnotationHit(imagePoint.Value);

                if (clickedAnnotation != null)
                {
                    // אם זה שייך לתפקיד השני - מאפשר לצייר עיגול בתוכו (Nesting)
                    bool isNestablePair = (clickedAnnotation.Author == AuthorType.Inspector && ActiveRole == AuthorType.Verifier) ||
                                          (clickedAnnotation.Author == AuthorType.Verifier && ActiveRole == AuthorType.Inspector);

                    if (isNestablePair)
                    {
                        _currentMode = InteractionMode.Drawing;
                        _interactionStartPoint = new SKPoint((float)clickedAnnotation.CenterX, (float)clickedAnnotation.CenterY);
                        _previewAnnotation = new AnnotationModel { Author = ActiveRole, CenterX = clickedAnnotation.CenterX, CenterY = clickedAnnotation.CenterY, Radius = 0 };
                    }
                    else if (IsAnnotationEditable(clickedAnnotation))
                    {
                        // בחירת עיגול קיים; גרירה מזיזה אותו, גרירה מהשפה משנה את גודלו
                        // select an existing circle; dragging it moves it, dragging its rim resizes it
                        SelectedAnnotation = clickedAnnotation;
                        BeginEdit(clickedAnnotation, imagePoint.Value, new SKPoint(x, y));
                    }
                }
                else
                {
                    // ציור עיגול חדש לגמרי
                    SelectedAnnotation = null;
                    _currentMode = InteractionMode.Drawing;
                    _interactionStartPoint = imagePoint.Value; // כאן משתמשים בנקודת התמונה
                    _previewAnnotation = new AnnotationModel { Author = ActiveRole, CenterX = imagePoint.Value.X, CenterY = imagePoint.Value.Y, Radius = 0 };
                    CurrentCanvasCursor = _drawCursor;
                }
            }

            InvalidateCanvas();
        }

        /// <summary>
        /// Updates the view based on mouse movement during panning or drawing.
        /// </summary>
        public void UpdateInteraction(float x, float y)
        {
            switch (_currentMode)
            {
                case InteractionMode.Panning:
                    _panOffset = new SKPoint(_panStartOffset.X + (x - _interactionStartPoint.X), _panStartOffset.Y + (y - _interactionStartPoint.Y));
                    InvalidateCanvas();
                    break;
                case InteractionMode.Moving:
                case InteractionMode.Resizing:
                    UpdateEdit(x, y);
                    break;
                case InteractionMode.Drawing:
                    SKPoint? currentImagePoint = ScreenToImageCoordinates(new SKPoint(x, y));
                    if (currentImagePoint == null || _previewAnnotation == null) return;

                    float clampedX = Math.Max(0f, Math.Min(1f, currentImagePoint.Value.X));
                    float clampedY = Math.Max(0f, Math.Min(1f, currentImagePoint.Value.Y));

                    double dx = clampedX - _interactionStartPoint.X;
                    double dy = clampedY - _interactionStartPoint.Y;
                    _previewAnnotation.Radius = Math.Sqrt(dx * dx + dy * dy);
                    InvalidateCanvas();
                    break;
            }
        }

        /// <summary>
        /// Finalizes an interaction, creating an annotation if one was being drawn.
        /// </summary>
        public void EndInteraction(float x, float y)
        {
            // MODIFIED: Reset the cursor to the default arrow.
            CurrentCanvasCursor = _defaultCursor;

            if (_editTarget != null)       // a move or resize ends (also if a right press turned the drag into panning)
            {
                var a = _editTarget;
                var after = (a.CenterX, a.CenterY, a.Radius);
                if (after != _editBefore)
                    ExecuteCommand(new ChangeAnnotationGeometryCommand(a, _editBefore, after));   // undoable
                _editTarget = null;
            }
            if (_currentMode == InteractionMode.Drawing && _previewAnnotation != null)
            {
                if (_currentBitmap != null && _previewAnnotation.Radius * _currentBitmap.Width > 5)
                {
                    ExecuteCommand(new AddAnnotationCommand(CurrentAnnotations, _previewAnnotation));
                    SelectedAnnotation = _previewAnnotation;
                }
            }
            _currentMode = InteractionMode.None;
            _previewAnnotation = null;
            InvalidateCanvas();
        }

        /// <summary>
        /// Zooms the canvas view in or out, centered on the mouse cursor position.
        /// </summary>
        public void Zoom(float factor, float anchorX, float anchorY)
        {
            if (_lastCanvasInfo.Width == 0) return;

            float oldScale = _zoomScale;
            _zoomScale = Math.Clamp(_zoomScale * factor, 0.1f, 10.0f);
            float scaleRatio = _zoomScale / oldScale;

            float canvasCenterX = _lastCanvasInfo.Width / 2f;
            float canvasCenterY = _lastCanvasInfo.Height / 2f;
            _panOffset = new SKPoint(
                (anchorX - canvasCenterX) - scaleRatio * (anchorX - canvasCenterX - _panOffset.X),
                (anchorY - canvasCenterY) - scaleRatio * (anchorY - canvasCenterY - _panOffset.Y)
            );
            InvalidateCanvas();
        }

        /// <summary>
        /// Initiates a pan operation.
        /// </summary>
        public void StartPan(float x, float y)
        {
            // MODIFIED: Set the cursor to the panning cursor.
            CurrentCanvasCursor = _panCursor;

            _currentMode = InteractionMode.Panning;
            _interactionStartPoint = new SKPoint(x, y);
            _panStartOffset = _panOffset;
        }
        #endregion

        #region Helper Methods
        /// <summary>
        /// Loads custom cursors from the embedded project resources.
        /// </summary>
        private void InitializeCursors()
        {
            try
            {
                // The default cursor is just the standard arrow.
                _defaultCursor = Cursors.Arrow;

                // Load the custom cursors using the file names you provided.
                var drawCursorUri = new Uri("Cursors/handwriting.cur", UriKind.Relative);
                var panCursorUri = new Uri("Cursors/move.cur", UriKind.Relative);

                _drawCursor = new Cursor(Application.GetResourceStream(drawCursorUri).Stream);
                _panCursor = new Cursor(Application.GetResourceStream(panCursorUri).Stream);

                // Set the initial cursor state.
                CurrentCanvasCursor = _defaultCursor;
            }
            catch (Exception ex)
            {
                // If the cursors fail to load, fall back to default cursors to prevent a crash.
                Console.WriteLine($"Error loading custom cursors: {ex.Message}");
                _defaultCursor = Cursors.Arrow;
                _drawCursor = Cursors.Cross; // A good fallback for drawing.
                _panCursor = Cursors.SizeAll; // A good fallback for panning.
                CurrentCanvasCursor = _defaultCursor;
            }
        }

        /// <summary>Called after every change: "unsaved changes" is recomputed by comparing with the last save.</summary>
        private void SetDirty() => RefreshDirty();

        /// <summary>
        /// Creates an SKColorFilter to apply brightness and contrast adjustments.
        /// </summary>
        private SKColorFilter CreateColorFilter(float brightness, float contrast)
        {
            if (brightness == 0f && contrast == 1f) return null;

            float b = brightness;
            var brightnessMatrix = new float[] { 1, 0, 0, 0, b, 0, 1, 0, 0, b, 0, 0, 1, 0, b, 0, 0, 0, 1, 0 };

            float c = contrast;
            float t = (1f - c) / 2f;
            var contrastMatrix = new float[] { c, 0, 0, 0, t, 0, c, 0, 0, t, 0, 0, c, 0, t, 0, 0, 0, 1, 0 };

            return SKColorFilter.CreateCompose(
                SKColorFilter.CreateColorMatrix(brightnessMatrix),
                SKColorFilter.CreateColorMatrix(contrastMatrix)
            );
        }

        private static readonly List<string> CustomOrder = new List<string>
        {
            "7", "8", "9", "10", "11", "11A", "12", "12A", "13", "14", "15", "16",
            "17H", "18H", "17", "18", "19", "20", "21H", "22H", "21", "22"
        };

        private static readonly string ReportImagesRoot =
    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ReportImages");


        /// <summary>
        /// Deletes the file of an image removed from the report, if it is the app's own copy (inside ReportImages):
        /// it goes to the Recycle Bin. Any other file is left on disk. Returns a short note for the status line, or null.
        /// </summary>
        internal static string RemoveImageFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (!AppPaths.IsInside(path, ReportImagesRoot))     // a malformed path is never the app's copy
                return File.Exists(path) ? $"Removed from the report; original file left in place: {path}" : null;
            string problem = RecycleBin.Send(path);
            return problem == null ? null : $"Removed from the report; the file could not be moved to the Recycle Bin ({problem}): {path}";
        }

        private string GetReportImageFolder()
        {
            string? existing = _report.ImagePaths
                .Select(Path.GetDirectoryName)
                .FirstOrDefault(d => d != null && AppPaths.IsInside(d, ReportImagesRoot));
            string folder = existing ?? Path.Combine(ReportImagesRoot, _report.ReportId.ToString());
            Directory.CreateDirectory(folder);
            return folder;
        }

        /// <summary>
        /// Opens a file dialog to add new images to the report.
        /// </summary>
        private void AddImages(object obj)
        {
            var openFileDialog = new OpenFileDialog
            {
                Multiselect = true,
                Filter = "Image & DICOM Files|*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.dcm;*.dicom|All Files (*.*)|*.*"
            };

            if (openFileDialog.ShowDialog() == true)
            {
                // 1. איסוף כל הנתיבים (הקיימים והחדשים שנבחרו)
                var allPaths = ImageThumbnails.ToList();

                // 1. בדיקה שאין כפילויות של שמות קבצים שכבר קיימים בדוח
                var existingNames = new HashSet<string>(
                    ImageThumbnails.Select(i => Path.GetFileName(i.FilePath)), StringComparer.OrdinalIgnoreCase);

                var skipped = new List<string>();
                var picked = new List<string>();

                foreach (var file in openFileDialog.FileNames)
                {
                    if (existingNames.Add(Path.GetFileName(file)))
                        picked.Add(file);
                    else
                        skipped.Add(Path.GetFileName(file));
                }

                if (skipped.Any())
                {
                    MessageBox.Show("Already in the report, not added again:\n" + string.Join("\n", skipped));
                }

                if (!picked.Any()) return;

                // 2. העתקת הקבצים הנבחרים לתיקיית הגיבוי הפנימית (הגנה על קבצי המקור של המשתמש)
                string folder = GetReportImageFolder();
                var newItems = new List<ImageItemModel>();

                foreach (var source in picked)
                {
                    string destination = Path.Combine(folder, Path.GetFileName(source));
                    try
                    {
                        if (_pendingFileRemovals.Remove(destination))
                            File.Copy(source, destination, overwrite: true);   // removed earlier in this session, now added again
                        else
                        {
                            File.Copy(source, destination, overwrite: false);
                            _copiedThisSession.Add(destination);
                        }
                        newItems.Add(new ImageItemModel(destination, SetDirty));
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Could not copy {Path.GetFileName(source)}:\n{ex.Message}");
                    }
                }

                // 3. הוספת העותקים לרשימת הנתיבים להמשך המיון
                 allPaths = ImageThumbnails.ToList();
                allPaths.AddRange(newItems);

                // 2. ביצוע המיון לפי הלוגיקה שלך
                var sortedPaths = allPaths.Distinct().OrderBy(path =>
                {
                    string fileName = Path.GetFileNameWithoutExtension(path.FilePath).ToUpper();

                    // חילוץ הקוד (החלק שאחרי ה-L או ה-R)
                    // אם השם הוא "R11A", הקוד יהיה "11A"
                    string code = fileName.Length > 1 ? fileName.Substring(1) : fileName;

                    // חיפוש האינדקס ברשימה המוגדרת
                    int index = CustomOrder.IndexOf(code);

                    // אם לא נמצא (index == -1), נחזיר ערך גבוה מאוד כדי שיעבור לסוף
                    return index == -1 ? int.MaxValue : index;
                })
                .ThenBy(item => item.FilePath, StringComparer.OrdinalIgnoreCase) // התיקון: השוואת מחרוזת נתיב הקובץ בצורה בטוחה
                .ToList();

                // 3. עדכון ה-ObservableCollection והמודל של הדו"ח
                ImageThumbnails.Clear();
                _report.ImagePaths.Clear();

                foreach (var item in sortedPaths)
                {
                    // 1. הוספה לרשימת התצוגה (היא כבר מכילה אובייקטים, אז פשוט מוסיפים)
                    ImageThumbnails.Add(item);

                    // 2. הוספת נתיב הטקסט בלבד לרשימת הנתיבים של הדו"ח
                    _report.ImagePaths.Add(item.FilePath);
                }

               
                if (SelectedImage == null && ImageThumbnails.Any())
                {
                    SelectedImage = ImageThumbnails.First();
                }

                SetDirty(); 
            }
        }

        /// <summary>
        /// Deletes the currently selected image and its data from the report.
        /// </summary>
        /// 
        private async Task DeleteSelectedImageAsync()
        {
            
            string imageToDelete = SelectedImage?.FilePath;
            if (string.IsNullOrEmpty(imageToDelete)) return;
            var result = MessageBox.Show("Remove this image and all its annotations from the report?\n(The app's own copy goes to the Recycle Bin; a file outside the app's folder is left in place.)",
                                         "Confirm Deletion", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes) return;

            var itemToRemove = ImageThumbnails.FirstOrDefault(x => x.FilePath == imageToDelete);
            int deletedImageIndex = itemToRemove != null ? ImageThumbnails.IndexOf(itemToRemove) : -1;
            string nextSelection = (ImageThumbnails.Count > 1 && deletedImageIndex >= 0)
                ? (deletedImageIndex == 0 ? ImageThumbnails[1].FilePath : ImageThumbnails[deletedImageIndex - 1].FilePath)
                : null;

            SelectedImage = null;
            await Task.Yield();
            _report.ImagePaths.Remove(imageToDelete);
            _sessionAnnotations.Remove(imageToDelete);
            _sessionAdjustments.Remove(imageToDelete);
            if (itemToRemove != null) ImageThumbnails.Remove(itemToRemove);

            // C2: the image always leaves the report. Its file is deleted only if it is the app's own copy (inside
            // ReportImages), to the Recycle Bin, and only when the report is saved (R2-M3: Delete no longer saves the
            // other pending edits; "No, don't save" brings the image back). A file anywhere else stays where it is.
            if (AppPaths.IsInside(imageToDelete, ReportImagesRoot)) _pendingFileRemovals.Add(imageToDelete);
            else StatusNotice = RemoveImageFile(imageToDelete);
            SetDirty();

            SelectedImage = ImageThumbnails.FirstOrDefault(x => x.FilePath == nextSelection);
        }

        /// <summary>
        /// Executes an undoable command and manages the undo/redo stacks.
        /// </summary>
        private void ExecuteCommand(IUndoableCommand command)
        {
            command.Execute();
            _undoStack.Push(command);
            _redoStack.Clear();
            SetDirty();
            InvalidateCanvas();
            UpdateCommandStates();
        }

        /// <summary>
        /// Deletes the old export folder to ensure a clean export.
        /// </summary>
        private void DeleteExistingExportFolder()
        {
            try
            {
                string sanitizedProjectName = string.Join("_", _report.ProjectName.Split(Path.GetInvalidFileNameChars()));
                string outputDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Exported Reports", sanitizedProjectName);
                if (Directory.Exists(outputDirectory))
                {
                    Directory.Delete(outputDirectory, true);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Could not delete old export folder: {ex.Message}");
            }
        }

        /// <summary>
        /// Gets or creates the dedicated folder for storing this report's images.
        /// </summary>
        private string GetOrCreateReportImageFolder()
        {
            string folderPath;
            if (_report.ImagePaths.Any())
            {
                folderPath = Path.GetDirectoryName(_report.ImagePaths.First());
            }
            else
            {
                string reportImagesRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ReportImages");
                folderPath = Path.Combine(reportImagesRoot, _report.ReportId.ToString());
            }
            Directory.CreateDirectory(folderPath);
            return folderPath;
        }

        /// <summary>
        /// Resets the view to fit the image within the canvas.
        /// </summary>
        private void FitImageToView()
        {
            if (_currentBitmap == null || _lastCanvasInfo.Width == 0) return;
            var widthScale = (float)_lastCanvasInfo.Width / _currentBitmap.Width;
            var heightScale = (float)_lastCanvasInfo.Height / _currentBitmap.Height;
            _zoomScale = Math.Min(widthScale, heightScale);
            _panOffset = SKPoint.Empty;
            _rotationDegrees = 0f;
            InvalidateCanvas();
        }

        private void ResetView(object _ = null)
        {
            FitImageToView();
        }

        /// <summary>
        /// Rotates the image by a specified angle.
        /// </summary>
        private void Rotate(float angle)
        {
            _rotationDegrees = (_rotationDegrees + angle) % 360;   // a view setting, not saved (L3): not an unsaved change
            InvalidateCanvas();
        }

        /// <summary>
        /// Runs the FOD detector (NDEX models, in process) on the image on screen and draws its alarms as AI circles.
        /// The result goes to the image that was analysed, even if another image is selected by the time it ends;
        /// a new run replaces that image's previous AI circles (one undo step). One run at a time.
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

            IsAiLoading = true; // מפעיל את ה-ProgressBar ומציג את מסך הטעינה
            var service = FodDetectionService.Instance;
            AiStatusText = $"Detecting FOD in {Path.GetFileName(path)}...";
            try
            {
                var loaded = _loadedDicom is { } l && l.Path == path ? l.File : null;
                var detection = await service.DetectForEditorAsync(path, loaded);
                var aiAnnotations = detection.Annotations;

                // the image may have been removed from the report while the detector ran
                if (!_report.ImagePaths.Contains(path) && !ImageThumbnails.Any(t => t.FilePath == path))
                {
                    AiStatusText = "";
                    return;
                }

                var command = new ReplaceAiAnnotationsCommand(target, aiAnnotations);
                if (command.ChangesSomething)
                {
                    if (SelectedAnnotation != null && SelectedAnnotation.Author == AuthorType.AI && target.Contains(SelectedAnnotation))
                        SelectedAnnotation = null;
                    bool onScreen = SelectedImage?.FilePath == path && ReferenceEquals(CurrentAnnotations, target);
                    if (onScreen)
                    {
                        ExecuteCommand(command);           // undoable
                    }
                    else
                    {
                        command.Execute();                 // another image is open: its undo history is not this one's
                        SetDirty();
                    }
                }

                string where = SelectedImage?.FilePath == path ? "" : $" ({Path.GetFileName(path)})";
                AiStatusText = $"Detected {aiAnnotations.Count}{where} in {detection.Seconds:0.0} s ({detection.Device})";
            }
            catch (Exception ex)
            {
                AiStatusText = "FOD detection failed: " + ex.Message;
                MessageBox.Show($"שגיאה בזיהוי FOD: {ex.Message}", "שגיאה", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                IsAiLoading = false; // מבטיח שה-ProgressBar תמיד ייעלם בסיום (גם אם תהיה שגיאה)
            }
        }

        public void DeleteSelectedAnnotation(object _ = null)
        {
            if (SelectedAnnotation == null || !IsAnnotationEditable(SelectedAnnotation)) return;
            ExecuteCommand(new DeleteAnnotationCommand(CurrentAnnotations, SelectedAnnotation));
            SelectedAnnotation = null;
        }

        private void Undo(object _ = null)
        {
            if (!CanUndo()) return;
            var command = _undoStack.Pop();
            command.UnExecute();
            _redoStack.Push(command);
            InvalidateCanvas();
            UpdateCommandStates();
            RefreshDirty();       // H6: compared with the last save, not "is anything left to undo"
        }

        private void Redo(object _ = null)
        {
            if (!CanRedo()) return;
            var command = _redoStack.Pop();
            command.Execute();
            _undoStack.Push(command);
            InvalidateCanvas();
            UpdateCommandStates();
            SetDirty();
        }

        private bool CanUndo(object _ = null) => _undoStack.Any();
        private bool CanRedo(object _ = null) => _redoStack.Any();

        private void ClearHistory()
        {
            _undoStack.Clear();
            _redoStack.Clear();
            UpdateCommandStates();
        }  

        private void UpdateCommandStates()
        {
            ((RelayCommand)UndoCommand).RaiseCanExecuteChanged();
            ((RelayCommand)RedoCommand).RaiseCanExecuteChanged();
        }

        private void InvalidateCanvas() => RequestCanvasInvalidation?.Invoke();

        private bool ShouldShowAnnotation(AnnotationModel annotation)
        {
            return annotation.Author switch
            {
                AuthorType.Inspector => ShowInspectorAnnotations,
                AuthorType.Verifier => ShowVerifierAnnotations,
                AuthorType.AI => ShowAiAnnotations,
                _ => true
            };
        }

        /// <summary>Copy (on the UI thread) of the circles of each image, for writing files on a worker thread.</summary>
        private Dictionary<string, List<AnnotationModel>> SnapshotAnnotations(IEnumerable<string> imagePaths)
        {
            var snapshot = new Dictionary<string, List<AnnotationModel>>();
            foreach (var p in imagePaths)
                snapshot[p] = _sessionAnnotations.TryGetValue(p, out var list) ? list.ToList() : new List<AnnotationModel>();
            return snapshot;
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

        private SKColor GetAnnotationSKColor(AnnotationModel annotation)
        {
            if (annotation.IsSelected) return SKColors.LimeGreen;
            return annotation.Author switch
            {
                AuthorType.Inspector => SKColors.DodgerBlue,
                AuthorType.Verifier => SKColors.Yellow,
                AuthorType.AI => SKColors.Red,
                _ => SKColors.White
            };
        }

        /// <summary>
        /// Converts screen coordinates (from the UI) to relative image coordinates (0-1).
        /// </summary>
        private SKPoint? ScreenToImageCoordinates(SKPoint screenPoint)
        {
            if (_currentBitmap == null || _lastCanvasInfo.Width == 0) return null;

            var matrix = SKMatrix.CreateIdentity();
            SKMatrix.PostConcat(ref matrix, SKMatrix.CreateTranslation(-_currentBitmap.Width / 2f, -_currentBitmap.Height / 2f));
            SKMatrix.PostConcat(ref matrix, SKMatrix.CreateScale(_zoomScale, _zoomScale));
            SKMatrix.PostConcat(ref matrix, SKMatrix.CreateRotationDegrees(_rotationDegrees));
            SKMatrix.PostConcat(ref matrix, SKMatrix.CreateTranslation(_panOffset.X, _panOffset.Y));
            SKMatrix.PostConcat(ref matrix, SKMatrix.CreateTranslation(_lastCanvasInfo.Width / 2f, _lastCanvasInfo.Height / 2f));

            if (!matrix.TryInvert(out var invertedMatrix)) return null;

            SKPoint imagePixelPoint = invertedMatrix.MapPoint(screenPoint);
            return new SKPoint(imagePixelPoint.X / _currentBitmap.Width, imagePixelPoint.Y / _currentBitmap.Height);
        }



        /// <summary>
        /// Checks if a click at a given point hits any existing annotation.
        /// </summary>
        private AnnotationModel CheckForAnnotationHit(SKPoint relativePoint)
        {
            if (_currentBitmap == null || CurrentAnnotations == null) return null;
            for (int i = CurrentAnnotations.Count - 1; i >= 0; i--)
            {
                var annotation = CurrentAnnotations[i];
                double dist = Math.Sqrt(Math.Pow(relativePoint.X - annotation.CenterX, 2) + Math.Pow(relativePoint.Y - annotation.CenterY, 2));
                double relativeHitRadius = annotation.Radius + (5 / (_currentBitmap.Width * _zoomScale));
                if (dist <= relativeHitRadius) return annotation;
            }
            return null;
        }


        /// <summary>
        /// Toggles the active role between Inspector and Verifier for dual-role users.
        /// </summary>
        private void SwitchActiveRole(object obj)
        {
            ActiveRole = (ActiveRole == AuthorType.Inspector) ? AuthorType.Verifier : AuthorType.Inspector;
        }

        /// <summary>
        /// Starts moving or resizing a circle the user may edit: a press near its rim resizes, elsewhere inside moves.
        /// Nothing changes until the pointer has moved a few pixels, so a click only selects.
        /// </summary>
        private void BeginEdit(AnnotationModel annotation, SKPoint imagePoint, SKPoint screenPoint)
        {
            if (_currentBitmap == null) { _currentMode = InteractionMode.None; return; }
            _editTarget = annotation;
            _editBefore = (annotation.CenterX, annotation.CenterY, annotation.Radius);
            _editGrab = imagePoint;
            _editGrabScreen = screenPoint;
            _editDragging = false;
            double rPx = annotation.Radius * _currentBitmap.Width;
            double rim = Math.Min(10 / _zoomScale, 0.35 * rPx);      // rim band, image pixels
            bool onRim = PixelDistance(imagePoint, annotation.CenterX, annotation.CenterY) >= rPx - rim;
            _currentMode = onRim ? InteractionMode.Resizing : InteractionMode.Moving;
            CurrentCanvasCursor = onRim ? Cursors.SizeNWSE : Cursors.SizeAll;
        }

        private void UpdateEdit(float x, float y)
        {
            if (_editTarget == null || _currentBitmap == null) return;
            if (!_editDragging)
            {
                float dxs = x - _editGrabScreen.X, dys = y - _editGrabScreen.Y;
                if (dxs * dxs + dys * dys < 9) return;              // under 3 px: still a click
                _editDragging = true;
            }
            SKPoint? p = ScreenToImageCoordinates(new SKPoint(x, y));
            if (p == null) return;
            if (_currentMode == InteractionMode.Moving)
            {
                _editTarget.CenterX = Math.Clamp(_editBefore.X + (p.Value.X - _editGrab.X), 0.0, 1.0);
                _editTarget.CenterY = Math.Clamp(_editBefore.Y + (p.Value.Y - _editGrab.Y), 0.0, 1.0);
            }
            else
            {
                // radius = distance from the centre to the pointer (at least 6 px, as small as a drawn circle may be)
                double rPx = PixelDistance(p.Value, _editTarget.CenterX, _editTarget.CenterY);
                _editTarget.Radius = Math.Max(rPx, 6) / _currentBitmap.Width;
            }
            InvalidateCanvas();
        }

        /// <summary>Distance in image pixels between a relative point and a relative centre.</summary>
        private double PixelDistance(SKPoint p, double centerX, double centerY)
        {
            double dx = (p.X - centerX) * _currentBitmap.Width, dy = (p.Y - centerY) * _currentBitmap.Height;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static bool IsDicomFile(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".dcm" || ext == ".dicom";
        }

        /// <summary>
        /// Determines if the current user is allowed to edit a given annotation.
        /// </summary>
        private bool IsAnnotationEditable(AnnotationModel annotation)
        {
            if (annotation == null) return false;

            // *** השינוי החדש: אם העיגול נוצר על ידי ה-AI, הוא תמיד ניתן לבחירה ומחיקה ***
            if (annotation.Author == AuthorType.AI) return true;

            if (IsDualRoleUser)
            {
                return annotation.Author == AuthorType.Inspector || annotation.Author == AuthorType.Verifier;
            }
            return annotation.Author == _currentUserRole;
        }



        /// <summary>
        /// Releases the SKBitmap resource.
        /// </summary>
        public void Dispose()
        {
            _currentBitmap?.Dispose();
        } 
        #endregion
    }


    public class ImageItemModel : BaseViewModel
    {
        public string FilePath { get; set; }

        private string _status = "שמיש";
        public string Status
        {
            get => _status;
            set { _status = value; OnPropertyChanged(); }
        }

        // המאפיין חייב להיות ציבורי (public) ולקרוא ל-OnPropertyChanged
        private bool _isSelectedForExport;
        public bool IsSelectedForExport
        {
            get => _isSelectedForExport;
            set
            {
                if (_isSelectedForExport == value) return;
                _isSelectedForExport = value;
                OnPropertyChanged();
            }
        }



        public ICommand ToggleStatusCommand { get; }

        public ImageItemModel(string path, Action setDirtyAction)
        {
            FilePath = path;
            ToggleStatusCommand = new RelayCommand(_ =>
            {
                Status = Status == "שמיש" ? "גו\"ז" : "שמיש";
                setDirtyAction?.Invoke();
            });
        }
    }
}