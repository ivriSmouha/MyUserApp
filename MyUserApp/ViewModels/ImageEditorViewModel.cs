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
    public partial class ImageEditorViewModel : BaseViewModel, IDisposable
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
            set => Adjust(a => a.Brightness = value);
        }


        public float ContrastValue
        {
            get
            {
                if (SelectedImage == null || !_sessionAdjustments.ContainsKey(SelectedImage.FilePath)) return 1f;
                return _sessionAdjustments[SelectedImage.FilePath].Contrast;
            }
            set => Adjust(a => a.Contrast = value);
        }

        /// <summary>D6: one body for the brightness and contrast setters (the selected picture's adjustments).</summary>
        private void Adjust(Action<ImageAdjustmentModel> change, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
        {
            if (SelectedImage == null) return;
            if (!_sessionAdjustments.TryGetValue(SelectedImage.FilePath, out var adj) || adj == null)
                _sessionAdjustments[SelectedImage.FilePath] = adj = new ImageAdjustmentModel();
            change(adj);
            OnPropertyChanged(property);
            InvalidateCanvas();
            SetDirty();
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
            private set => SetField(ref _aiStatusText, value);
        }
        #region Report Detail Properties
        public string ReportAircraftType { get => _report.AircraftType; set => SetReportField(_report.AircraftType, value, v => _report.AircraftType = v, renames: true); }
        public string ReportTailNumber { get => _report.TailNumber; set => SetReportField(_report.TailNumber, value, v => _report.TailNumber = v, renames: true); }
        public string ReportAircraftSide { get => _report.AircraftSide; set => SetReportField(_report.AircraftSide, value, v => _report.AircraftSide = v, renames: true); }
        public string ReportReason { get => _report.Reason; set => SetReportField(_report.Reason, value, v => _report.Reason = v); }
        // R2-H3: who inspects and who verifies is set when the report is created and changed only by the administrator
        // (Admin Panel, Report Assignments); in the editor it is shown, not editable, so no assignee can make themselves both.
        public string ReportInspectorName => _report.InspectorName;
        public string ReportVerifierName => _report.VerifierName;
        public string ReportTestDate { get => _report.TestDate; set => SetReportField(_report.TestDate, value, v => _report.TestDate = v); }

        /// <summary>D6: one body for the report detail setters: store, rename the project if the name uses it, mark unsaved, notify.</summary>
        private void SetReportField(string current, string value, Action<string> store, bool renames = false, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
        {
            if (current == value) return;
            store(value);
            if (renames) UpdateProjectNameAndSetDirty(); else SetDirty();
            OnPropertyChanged(property);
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
        public AuthorType ActiveRole { get => _activeRole; private set => SetField(ref _activeRole, value); }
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

        public event Action? OnFinished;
        public event Action? RequestCanvasInvalidation;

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

        // Drawing and pointer interaction: ImageEditorViewModel.Interaction.cs; detection: .Detection.cs; export: .Export.cs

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
                var sortedPaths = ImageOrder.Sort(allPaths.Distinct(), item => item.FilePath)     // D7: one sort order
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

        public void DeleteSelectedAnnotation(object? _ = null)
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

        private void Undo(object? _ = null)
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

        private void Redo(object? _ = null)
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

        private bool CanUndo(object? _ = null) => UndoStack.Any();
        private bool CanRedo(object? _ = null) => RedoStack.Any();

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

        /// <summary>
        /// Toggles the active role between Inspector and Verifier for dual-role users.
        /// </summary>
        private void SwitchActiveRole(object obj)
        {
            ActiveRole = (ActiveRole == AuthorType.Inspector) ? AuthorType.Verifier : AuthorType.Inspector;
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
            set => SetField(ref _status, value);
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