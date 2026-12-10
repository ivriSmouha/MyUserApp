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

        // Undo/redo history, one per picture (R4-M4): switching pictures keeps each picture's history, and a detection
        // that ends while another picture is open is still undoable on its own picture.
        private readonly Dictionary<string, (Stack<IUndoableCommand> Undo, Stack<IUndoableCommand> Redo)> _history = new();
        private string _historyKey = "";        // the picture whose history Undo/Redo use (the one on screen)
        private (Stack<IUndoableCommand> Undo, Stack<IUndoableCommand> Redo) HistoryOf(string path)
        {
            path ??= "";
            if (!_history.TryGetValue(path, out var h)) _history[path] = h = (new Stack<IUndoableCommand>(), new Stack<IUndoableCommand>());
            return h;
        }
        private Stack<IUndoableCommand> UndoStack => HistoryOf(_historyKey).Undo;
        private Stack<IUndoableCommand> RedoStack => HistoryOf(_historyKey).Redo;

        // FOD detection in progress (R4-M4)
        private CancellationTokenSource _detectCts;
        private string _detectingPath;
        private System.Windows.Threading.DispatcherTimer _detectTimer;
        private DateTime _detectStarted;
        private string _detectEstimate = "";
        private readonly string _userName;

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
        /// <summary>
        /// R4-M6: circles already stored in the shown DICOM (the inspectors' circles from the vendor viewer, or an earlier
        /// export). Shown read-only in their own colour; they are the file's record, not the report's, so they are never
        /// edited, saved into the report or written twice.
        /// </summary>
        private List<MyUserApp.DicomAnnotations.ImageEllipse> _fileCircles = new();
        public int FileCircleCount => _fileCircles.Count;
        private int _loadId;                    // increases with every picture load; a stale load is dropped
        private SKPoint _interactionStartPoint;
        private SKPoint _panStartOffset;
        private AnnotationModel _previewAnnotation;

        // Canvas view transformation state
        private float _zoomScale = 1.0f;
        private float _fitScale = 1.0f;
        private SKColorFilter _filter;
        private (float, float) _filterKey = (0f, 1f);      // M11: the scale that fits the picture; zooming out may go to half of it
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
                OnPropertyChanged(nameof(IsAiOverlayVisible));
                // שימי לב: כל שאר הפונקציות שקוראות כאן (כמו LoadImageForEditingAsync) 
                // יצטרכו עכשיו להשתמש ב-_selectedImage.FilePath במקום ב-_selectedImage עצמו
                _ = LoadImageForEditingAsync();
            }
        }
        /// <summary>
        /// The currently selected annotation.
        /// </summary>
        private AnnotationModel _selectedAnnotation;
        public AnnotationModel SelectedAnnotation { get => _selectedAnnotation; private set { if (_selectedAnnotation != null) _selectedAnnotation.IsSelected = false; _selectedAnnotation = value; if (_selectedAnnotation != null) _selectedAnnotation.IsSelected = true; OnPropertyChanged(); OnPropertyChanged(nameof(SelectedAnnotationInfo)); ((RelayCommand)DeleteAnnotationCommand).RaiseCanExecuteChanged(); InvalidateCanvas(); } }

        /// <summary>
        /// About the selected circle, for the status area: an AI circle's score and, if it was moved or resized, by whom
        /// (R4-H2, R4-M2). Empty for hand-drawn circles or no selection.
        /// </summary>
        public string SelectedAnnotationInfo
        {
            get
            {
                var a = _selectedAnnotation;
                if (a == null || a.Author != AuthorType.AI) return "";
                string text = a.Score is double sc ? $"AI alarm, score {sc:0.000}" : "AI alarm";
                if (a.AdjustedBy != null) text += $" - adjusted by {a.AdjustedBy}";
                return text;
            }
        }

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
                OnPropertyChanged(nameof(IsAiOverlayVisible));
                ((RelayCommand)RunAiAnalysisCommand).RaiseCanExecuteChanged();
                ((RelayCommand)CancelDetectCommand)?.RaiseCanExecuteChanged();
            }
        }

        /// <summary>The "detecting" overlay covers only the picture being analysed; the others stay usable (R4-M4).</summary>
        public bool IsAiOverlayVisible => IsAiLoading && _detectingPath != null && SelectedImage?.FilePath == _detectingPath;

        /// <summary>"Detecting FOD in L7.dcm... 12 s (about 90 s on the CPU)" while a detection runs.</summary>
        private string _aiProgressText = "";
        public string AiProgressText
        {
            get => _aiProgressText;
            private set { if (_aiProgressText == value) return; _aiProgressText = value; OnPropertyChanged(); }
        }

        /// <summary>Text of the Detect button: says when the detector is not installed correctly (it still retries on click).</summary>
        public string DetectButtonText => FodDetectionService.Instance.Problem != null ? "Detect FOD (unavailable)" : "Detect FOD";
        public string DetectButtonToolTip => FodDetectionService.Instance.Problem ??
            "Run the NDEX FOD detector on the picture on screen (DICOM only). Alarms are drawn as red AI circles; select one to see its score. " +
            "A new run replaces the AI circles you have not moved or resized.";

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
        // R2-H3: who inspects and who verifies is set when the report is created and changed only by the administrator
        // (Admin Panel, Report Assignments); in the editor it is shown, not editable, so no assignee can make themselves both.
        public string ReportInspectorName => _report.InspectorName;
        public string ReportVerifierName => _report.VerifierName;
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

        public ICommand UndoCommand { get; }
        public ICommand RedoCommand { get; }
        public ICommand DeleteAnnotationCommand { get; }
        public ICommand ResetViewCommand { get; }
        public ICommand RunAiAnalysisCommand { get; }
        public ICommand CancelDetectCommand { get; }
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
        /// Initializes the Image Editor ViewModel with a specific report and user role.
        /// </summary>
        public ImageEditorViewModel(InspectionReportModel report, UserModel user, AuthorType role)
        {
            _saved = report ?? throw new ArgumentNullException(nameof(report));
            _currentUserRole = role;
            _userName = user?.Username ?? "";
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
            TestDates = new ObservableCollection<string>(options.TestDates);
            ExportSelectedImagesCommand = new RelayCommand(async _ => await ExportSelectedImagesAsync());

            UndoCommand = new RelayCommand(Undo, CanUndo);
            RedoCommand = new RelayCommand(Redo, CanRedo);
            DeleteAnnotationCommand = new RelayCommand(DeleteSelectedAnnotation, _ => SelectedAnnotation != null);
            ResetViewCommand = new RelayCommand(ResetView);
            RunAiAnalysisCommand = new RelayCommand(async _ => await RunAiAnalysis(), _ => !IsAiLoading && SelectedImage != null);
            CancelDetectCommand = new RelayCommand(_ => CancelDetection(), _ => IsAiLoading);
            RotateLeftCommand = new RelayCommand(_ => Rotate(-90));
            RotateRightCommand = new RelayCommand(_ => Rotate(90));
            AddImagesCommand = new RelayCommand(AddImages);
            DeleteImageCommand = new RelayCommand(async _ => await DeleteSelectedImageAsync(), _ => SelectedImage != null); ResetBrightnessCommand = new RelayCommand(_ => BrightnessValue = 0f, _ => SelectedImage != null);
            ResetContrastCommand = new RelayCommand(_ => ContrastValue = 1f, _ => SelectedImage != null);
            SwitchRoleCommand = new RelayCommand(SwitchActiveRole, _ => IsDualRoleUser);
            FinishEditingCommand = new RelayCommand(async _ => await HandleFinishEditingAsync());
            SaveOnlyCommand = new RelayCommand(async _ => await SaveAndExportFullReportAsync());
            SaveCommand = new RelayCommand(async _ => await SaveAndExportFullReportAsync());

            ExportSingleImageCommand = new RelayCommand(ExportSingleImage);
            // ADDED: Call the new method to initialize cursors.
            InitializeCursors();
        }

        #region Core Logic
        /// <summary>
        /// Asynchronously initializes the ViewModel, loading the first image.
        /// </summary>
        private string _missingSummary;

        public async Task InitializeAsync()
        {
            // R3-H1: say once which pictures can't be found (the first one shown also says so itself when it loads)
            var missing = _report.ImagePaths.Where(p => !AppPaths.LocalFileExists(p)).ToList();
            _missingSummary = missing.Count == 0 ? null
                : $"{missing.Count} picture(s) of this report can't be found (their circles and status are kept):\n" +
                  string.Join("\n", missing.Take(5)) + (missing.Count > 5 ? $"\n... and {missing.Count - 5} more" : "");
            if (_missingSummary != null && !missing.Contains(ImageThumbnails.FirstOrDefault()?.FilePath)) StatusNotice = _missingSummary;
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
            s.AiNotesByImage = s.AiNotesByImage.Where(kv => s.ImagePaths.Contains(kv.Key) && kv.Value?.Count > 0)
                                               .ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
            return s;
        }

        /// <summary>What "unsaved changes" compares: the saved content, without the save time.</summary>
        private static string Fingerprint(InspectionReportModel snapshot)
        {
            // the save's own records (time, who changed a status, app version) are not "unsaved changes"
            var c = snapshot.Clone();
            c.LastModifiedDate = default;
            c.StatusChangedBy = null;
            c.AppVersion = null;
            c.SchemaVersion = 0;
            c.PictureOrientation = 0;
            return System.Text.Json.JsonSerializer.Serialize(c);
        }

        /// <summary>Recomputes <see cref="IsDirty"/>: true exactly when the editor's content differs from the last save.</summary>
        private void RefreshDirty()
        {
            IsDirty = Fingerprint(BuildSnapshot()) != _savedFingerprint;
        }

        /// <summary>
        /// Loads the selected image and its circles into the editor. Each call gets a number; when a newer selection
        /// was made while this picture decoded, the result is dropped (and freed) instead of shown, so the picture on
        /// screen is always the selected one and the detector is always handed that picture (R4-H4, H4).
        /// </summary>
        private async Task LoadImageForEditingAsync()
        {
            int loadId = ++_loadId;
            string path = SelectedImage?.FilePath;     // captured: the worker never reads SelectedImage again

            // nothing of the previous picture stays on screen under the new picture's circles
            _currentBitmap?.Dispose();
            _currentBitmap = null;
            _loadedDicom = null;
            _fileCircles = new();
            InvalidateCanvas();

            SKBitmap bitmap = null;
            DicomFile dicom = null;
            List<MyUserApp.DicomAnnotations.ImageEllipse> fileCircles = null;
            string problem = null;
            if (path != null)
            {
                try
                {
                    (bitmap, dicom, fileCircles) = await Task.Run(() =>
                    {
                        var bmp = PictureRenderer.Load(path, out var file, PictureRenderer.EditorMaxPhotoSide);   // R2-M8
                        return (bmp, file, ReadFileCircles(file, path));
                    });
                }
                catch (PictureException ex) { problem = ex.Message; }
                catch (Exception ex)
                {
                    AppLog.Error($"Loading {path} failed", ex);
                    problem = ex.Message;
                }
            }

            if (loadId != _loadId)                     // a newer selection won while this one decoded
            {
                bitmap?.Dispose();
                return;
            }

            _currentBitmap = bitmap;
            _loadedDicom = dicom != null ? (path, dicom) : null;
            _fileCircles = fileCircles ?? new();
            OnPropertyChanged(nameof(FileCircleCount));
            if (problem != null)
            {
                AppLog.Warn($"Picture not shown: {path}: {problem}");
                StatusNotice = $"{Path.GetFileName(path)} can't be shown: {problem}. Its circles and status are kept.\n{path}" +
                               (_missingSummary != null && _report.ImagePaths.Count(p => !AppPaths.LocalFileExists(p)) > 1 ? "\n\n" + _missingSummary : "");
            }

            if (path == null)
            {
                CurrentAnnotations = new ObservableCollection<AnnotationModel>();
            }
            else
            {
                if (!_sessionAnnotations.TryGetValue(path, out var existingAnnotations))
                {
                    existingAnnotations = new ObservableCollection<AnnotationModel>();
                    _sessionAnnotations[path] = existingAnnotations;
                }
                CurrentAnnotations = existingAnnotations;
            }

            SelectedAnnotation = null;
            _historyKey = path ?? "";
            UpdateCommandStates();
            if (!IsAiLoading) ShowAiNotesOf(path);
            ResetView(null);
            OnPropertyChanged(nameof(BrightnessValue));
            OnPropertyChanged(nameof(ContrastValue));
            OnPropertyChanged(nameof(CurrentAnnotations));
            InvalidateCanvas();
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
                // G-12: who changed each status, and when
                var changes = new List<string>();
                foreach (var (path, status) in snapshot.ImageStatuses)
                {
                    _saved.ImageStatuses.TryGetValue(path, out var was);
                    if (was == status) continue;
                    snapshot.StatusChangedBy[path] = $"{_userName} · {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC";
                    if (was != null || status != ImageItemModel.NotReviewed) changes.Add($"{Path.GetFileName(path)}: {was ?? "-"} → {status}");
                }
                var before = _saved.Clone();
                _saved.CopyFrom(snapshot);
                if (!ReportService.Instance.UpdateReport(_saved))
                {
                    _saved.CopyFrom(before);      // the report other screens see stays what is on disk
                    return false;
                }
                _report.StatusChangedBy = new Dictionary<string, string>(snapshot.StatusChangedBy);
                // G-5: the save and every status change go to the audit log
                AuditLog.Write(_userName, "report saved", _saved.ReportId,
                               $"{snapshot.ImagePaths.Count} picture(s), {snapshot.AnnotationsByImage.Values.Sum(l => l.Count)} circle(s)");
                foreach (var c in changes) AuditLog.Write(_userName, "status changed", _saved.ReportId, c);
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
            if (IsAiLoading)
            {
                var stop = MessageBox.Show($"זיהוי FOD עדיין רץ על {Path.GetFileName(_detectingPath)}. לעצור אותו ולסגור?\n" +
                                           $"FOD detection is still running on {Path.GetFileName(_detectingPath)}. Stop it and close?\n(No: keep working; its circles will be added when it ends.)",
                                           "Detection running", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (stop != MessageBoxResult.Yes) return false;
                CancelDetection();
            }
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

            // R2-M8 / L4: one colour filter until brightness or contrast change (not a new native object per repaint)
            if (_filterKey != (BrightnessValue, ContrastValue))
            {
                _filter?.Dispose();
                _filter = PictureRenderer.CreateColorFilter(BrightnessValue, ContrastValue);
                _filterKey = (BrightnessValue, ContrastValue);
            }
            using (var bitmapPaint = new SKPaint { ColorFilter = _filter })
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

                // R4-M6: the file's own circles first (underneath), thin and in the colour stored with them
                paint.PathEffect = null;
                foreach (var e in _fileCircles)
                {
                    paint.Color = ParseRgb(e.Color);
                    paint.StrokeWidth = 1.5f / _zoomScale;
                    canvas.DrawOval((float)(e.Cx - _currentBitmap.Width / 2.0), (float)(e.Cy - _currentBitmap.Height / 2.0),
                                    (float)e.Rx, (float)e.Ry, paint);
                }

                foreach (var annotation in annotationsToDraw)
                {
                    bool isPreview = annotation == _previewAnnotation;
                    paint.Color = isPreview ? SKColors.White : GetAnnotationSKColor(annotation);
                    paint.StrokeWidth = isPreview || annotation.IsSelected ? (4 / _zoomScale) : (2 / _zoomScale);
                    paint.PathEffect?.Dispose();
                    paint.PathEffect = isPreview ? SKPathEffect.CreateDash(new float[] { 10 / _zoomScale, 10 / _zoomScale }, 0)
                                     : annotation.AdjustedBy != null ? SKPathEffect.CreateDash(new float[] { 12 / _zoomScale, 5 / _zoomScale }, 0)   // R4-M2: an adjusted AI circle
                                     : null;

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

                    // M1: the circle passes through the pointer in every direction (pixels; Radius is a fraction of the width)
                    _previewAnnotation.Radius = PixelDistance(new SKPoint(clampedX, clampedY), _interactionStartPoint.X, _interactionStartPoint.Y)
                                                / _currentBitmap.Width;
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
                    ExecuteCommand(new ChangeAnnotationGeometryCommand(a, _editBefore, after, _userName));   // undoable
                _editTarget = null;
            }
            if (_currentMode == InteractionMode.Drawing && _previewAnnotation != null)
            {
                if (_currentBitmap != null && _previewAnnotation.Radius * _currentBitmap.Width > EditorInteraction.MinDrawnRadiusPx)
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
            // M11: the lower limit follows the picture (a large DICOM fits below 0.1), and zooming out never enlarges
            float min = Math.Min(0.1f, _fitScale * 0.5f);
            _zoomScale = Math.Clamp(_zoomScale * factor, min, 10.0f);
            if (factor < 1f) _zoomScale = Math.Min(_zoomScale, oldScale);
            if (factor > 1f) _zoomScale = Math.Max(_zoomScale, oldScale);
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
                AppLog.Warn("Custom cursors not loaded; standard cursors are used", ex);
                _defaultCursor = Cursors.Arrow;
                _drawCursor = Cursors.Cross; // A good fallback for drawing.
                _panCursor = Cursors.SizeAll; // A good fallback for panning.
                CurrentCanvasCursor = _defaultCursor;
            }
        }

        /// <summary>Called after every change: "unsaved changes" is recomputed by comparing with the last save.</summary>
        private void SetDirty() => RefreshDirty();

        private static readonly List<string> CustomOrder = new List<string>
        {
            "7", "8", "9", "10", "11", "11A", "12", "12A", "13", "14", "15", "16",
            "17H", "18H", "17", "18", "19", "20", "21H", "22H", "21", "22"
        };

        private static string ReportImagesRoot => AppPaths.ReportImages;     // M14: the data folder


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
            _report.AiNotesByImage.Remove(imageToDelete);
            _history.Remove(imageToDelete);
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
            UndoStack.Push(command);
            RedoStack.Clear();
            SetDirty();
            InvalidateCanvas();
            UpdateCommandStates();
        }

        /// <summary>Executes a command on a picture that may not be on screen; it goes into that picture's history.</summary>
        private void ExecuteOn(string path, IUndoableCommand command)
        {
            command.Execute();
            var h = HistoryOf(path);
            h.Undo.Push(command);
            h.Redo.Clear();
            SetDirty();
            InvalidateCanvas();
            UpdateCommandStates();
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
            _fitScale = _zoomScale;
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

        public void DeleteSelectedAnnotation(object _ = null)
        {
            if (SelectedAnnotation == null || !IsAnnotationEditable(SelectedAnnotation)) return;
            if (CurrentAnnotations == null || !CurrentAnnotations.Contains(SelectedAnnotation))     // R2-L1: a ghost selection
            {
                SelectedAnnotation = null;
                return;
            }
            ExecuteCommand(new DeleteAnnotationCommand(CurrentAnnotations, SelectedAnnotation));
            SelectedAnnotation = null;
        }

        private void Undo(object _ = null)
        {
            if (!CanUndo()) return;
            var command = UndoStack.Pop();
            command.UnExecute();
            RedoStack.Push(command);
            DropGhostSelection();
            InvalidateCanvas();
            UpdateCommandStates();
            RefreshDirty();       // H6: compared with the last save, not "is anything left to undo"
        }

        private void Redo(object _ = null)
        {
            if (!CanRedo()) return;
            var command = RedoStack.Pop();
            command.Execute();
            UndoStack.Push(command);
            DropGhostSelection();
            InvalidateCanvas();
            UpdateCommandStates();
            SetDirty();
        }

        /// <summary>R2-L1: a circle that Undo/Redo took away is no longer selected (Delete would push an empty command).</summary>
        private void DropGhostSelection()
        {
            if (SelectedAnnotation != null && (CurrentAnnotations == null || !CurrentAnnotations.Contains(SelectedAnnotation)))
                SelectedAnnotation = null;
        }

        private bool CanUndo(object _ = null) => UndoStack.Any();
        private bool CanRedo(object _ = null) => RedoStack.Any();

        private void ClearHistory()
        {
            _history.Clear();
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
            if (annotation.IsSelected) return SKColors.LimeGreen;     // on screen only; exports use the author colour (M3)
            return PictureRenderer.ColorOf(annotation.Author);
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
                // R4-M3 / M2: measured in image pixels, so the grab band is the same all round (it was 23 % wider above
                // and below on a 3520 x 4318 picture); 5 screen pixels outside the line still grab it
                double rPx = annotation.Radius * _currentBitmap.Width;
                if (PixelDistance(relativePoint, annotation.CenterX, annotation.CenterY) <= rPx + EditorInteraction.GrabBandScreenPx / _zoomScale) return annotation;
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
            double rim = Math.Min(EditorInteraction.RimBandScreenPx / _zoomScale, EditorInteraction.RimMaxFraction * rPx);      // rim band, image pixels
            // R4-M3: the resize band is centred on the visible line (inside and just outside it)
            bool onRim = Math.Abs(PixelDistance(imagePoint, annotation.CenterX, annotation.CenterY) - rPx) <= rim;
            _currentMode = onRim ? InteractionMode.Resizing : InteractionMode.Moving;
            CurrentCanvasCursor = onRim ? Cursors.SizeNWSE : Cursors.SizeAll;
        }

        private void UpdateEdit(float x, float y)
        {
            if (_editTarget == null || _currentBitmap == null) return;
            if (!_editDragging)
            {
                float dxs = x - _editGrabScreen.X, dys = y - _editGrabScreen.Y;
                if (dxs * dxs + dys * dys < EditorInteraction.ClickScreenPx * EditorInteraction.ClickScreenPx) return;   // still a click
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
                _editTarget.Radius = Math.Max(rPx, EditorInteraction.MinResizedRadiusPx) / _currentBitmap.Width;
            }
            InvalidateCanvas();
        }

        /// <summary>Distance in image pixels between a relative point and a relative centre.</summary>
        private double PixelDistance(SKPoint p, double centerX, double centerY)
        {
            double dx = (p.X - centerX) * _currentBitmap.Width, dy = (p.Y - centerY) * _currentBitmap.Height;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static bool IsDicomFile(string path) => PictureRenderer.IsDicom(path);

        /// <summary>R4-M6: the circles stored in a DICOM's annotation layer (image pixels), or none. Never throws.</summary>
        private static List<MyUserApp.DicomAnnotations.ImageEllipse> ReadFileCircles(DicomFile file, string path)
        {
            if (file == null) return new();
            try { return MyUserApp.DicomAnnotations.DicomAnnotationLayer.ReadEllipses(file.Dataset); }
            catch (Exception ex)
            {
                AppLog.Warn($"The annotation layer of {path} could not be read", ex);
                return new();
            }
        }

        private static SKColor ParseRgb(string rgb)
        {
            var p = (rgb ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return p.Length >= 3 && byte.TryParse(p[0], out var r) && byte.TryParse(p[1], out var g) && byte.TryParse(p[2], out var b)
                ? new SKColor(r, g, b) : SKColors.LimeGreen;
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
            _loadId++;                       // a load still running is dropped (and frees its bitmap) when it ends
            _detectCts?.Cancel();             // a detection still running stops; its result goes nowhere
            _currentBitmap?.Dispose();
            _currentBitmap = null;
            _loadedDicom = null;
            _filter?.Dispose();
            _filter = null;
        }
        #endregion
    }


    /// <summary>The editor's pointer thresholds in one place (screen pixels are divided by the zoom; image pixels are not).</summary>
    public static class EditorInteraction
    {
        /// <summary>A press this far outside a circle's line still grabs it (R4-M3).</summary>
        public const float GrabBandScreenPx = 5;
        /// <summary>Half-width of the resize band centred on the line, at most this fraction of the radius.</summary>
        public const float RimBandScreenPx = 10;
        public const double RimMaxFraction = 0.35;
        /// <summary>A press that moves less than this is a click (selects only).</summary>
        public const float ClickScreenPx = 3;
        /// <summary>Smallest radius a resize leaves, and the smallest drawn circle that is kept (image pixels).</summary>
        public const double MinResizedRadiusPx = 6, MinDrawnRadiusPx = 5;
    }

    public class ImageItemModel : BaseViewModel
    {
        public string FilePath { get; set; }

        /// <summary>M5: the three statuses. A picture starts "not reviewed" until someone marks it.</summary>
        public const string Serviceable = "שמיש", Unserviceable = "גו\"ז", NotReviewed = "לא נבדק";

        private string _status = NotReviewed;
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

        /// <summary>R2-L10: what a screen reader says for a thumbnail.</summary>
        public override string ToString() => $"{Path.GetFileName(FilePath)}, {Status}";

        public ImageItemModel(string path, Action setDirtyAction)
        {
            FilePath = path;
            ToggleStatusCommand = new RelayCommand(_ =>
            {
                Status = Status == Serviceable ? Unserviceable : Serviceable;     // not reviewed → serviceable → unserviceable → ...
                setDirtyAction?.Invoke();
            });
        }
    }
}