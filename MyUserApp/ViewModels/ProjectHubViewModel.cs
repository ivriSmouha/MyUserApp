using Microsoft.Win32;
using MyUserApp.Models;
using MyUserApp.Services;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace MyUserApp.ViewModels
{
    /// <summary>
    /// ViewModel for the Project Hub view. This screen displays a list of projects
    /// assigned to the current user and allows them to open, filter, or create new projects.
    /// </summary>
    public class ProjectHubViewModel : BaseViewModel
    {
       
        // A placeholder image URI used when no project image is available.
        //private const string DefaultImagePath = "C:\\Users\\User\\Source\\Repos\\MyUserApp\\MyUserApp\\Assets\\1.PNG";
       
        // The underlying collection of projects.
        private readonly ObservableCollection<ProjectDisplayViewModel> _recentProjects;

        /// <summary>
        /// A view of the project collection that supports filtering and sorting.
        /// </summary>
        public ICollectionView ProjectsView { get; }

        /// <summary>
        /// A welcome message personalized for the logged-in user.
        /// </summary>
        public string WelcomeMessage { get; }

        // State for the image previewer.
        private int _currentImageIndex;
        private BitmapSource _previewImageSource;
        public BitmapSource PreviewImageSource { get => _previewImageSource; private set { _previewImageSource = value; OnPropertyChanged(); } }
        
        private string _imageCounterText;
        public string ImageCounterText { get => _imageCounterText; private set { _imageCounterText = value; OnPropertyChanged(); } }
        
        /// <summary>  
        /// The currently selected project in the list.
        /// </summary>
        private ProjectDisplayViewModel _selectedProject;
        public ProjectDisplayViewModel SelectedProject
        {
            get => _selectedProject;
            set
            {
                _selectedProject = value;
                OnPropertyChanged();
                _currentImageIndex = 0;
                // Reset image index on new selection.
                UpdateImageDisplay();
                ((RelayCommand)OpenProjectCommand).RaiseCanExecuteChanged();
            }
        }

        /// <summary>
        /// The text used to filter the project list.
        /// </summary>
        private string _filterText;
        public string FilterText
        {
            get => _filterText;
            set
            {
                _filterText = value;
                OnPropertyChanged();
                ProjectsView.Refresh();
            }
        }

        public ICommand GenerateCombinedReportCommand { get; }
        public ICommand CreateNewFolderCommand { get; }
        public ICommand SelectProjectCommand { get; }
        public ICommand StartEditCommand { get; }
        public ICommand EndEditCommand { get; }


        public ICommand OpenProjectCommand { get; }
        public ICommand StartNewProjectCommand { get; }
        public ICommand LogoutCommand { get; }
        public ICommand SwitchThemeCommand { get; }
        public ICommand NextImageCommand { get; }
        public ICommand PreviousImageCommand { get; }
        public ICommand DeleteProjectCommand { get; }

        // Events to signal navigation requests to the MainViewModel.
        public event Action<InspectionReportModel, AuthorType> OnOpenProjectRequested;
        public event Action OnLogoutRequested;
        public event Action<UserModel> OnStartNewProjectRequested;
        private readonly UserModel _currentUser;
        /// <summary>
        /// Initializes the Project Hub, loading projects for the specified user.
        /// </summary>
        public ProjectHubViewModel(UserModel user)
        {
            _currentUser = user;
            WelcomeMessage = $"Welcome, {user.Username}!";

            // 1. טעינת הדוחות מהשירות
            var userProjects = ReportService.Instance.GetReportsForUser(user.Username);

            // 2. המרה של כל הדוחות ל-ViewModels של פרויקטים
            var allProjectsList = userProjects.Select(report => new ProjectDisplayViewModel(report, user)).ToList();

            // 3. קיבוץ לפי שם מטוס + מספר זנב + תאריך, ומיון L ואז R בתוך התיקייה
            string GetReportDateKey(ProjectDisplayViewModel p)
            {
                if (!string.IsNullOrWhiteSpace(p.Report?.TestDate))
                    return p.Report.TestDate.Trim();

                return p.Report?.CreationDate != default
                    ? p.Report.CreationDate.ToString("dd/MM/yyyy")
                    : p.CreationDate.ToString("dd/MM/yyyy");
            }

            int GetSideSortOrder(ProjectDisplayViewModel p)
            {
                string name = p.ProjectName ?? string.Empty;
                if (name.Contains("(L)", StringComparison.OrdinalIgnoreCase)) return 0;
                if (name.Contains("(R)", StringComparison.OrdinalIgnoreCase)) return 1;
                return 2;
            }

            var groups = allProjectsList
                .GroupBy(p =>
                {
                    string aircraft = !string.IsNullOrWhiteSpace(p.Report?.AircraftType)
                        ? p.Report.AircraftType.Trim()
                        : ExtractAircraftName(p.ProjectName);

                    string tail = !string.IsNullOrWhiteSpace(p.Report?.TailNumber)
                        ? p.Report.TailNumber.Trim()
                        : string.Empty;

                    string dateStr = GetReportDateKey(p);

                    return (Aircraft: aircraft, Tail: tail, Date: dateStr);
                })
                .Select(g =>
                {
                    string folderTitle = string.IsNullOrWhiteSpace(g.Key.Tail)
                        ? $"{g.Key.Aircraft} - {g.Key.Date}"
                        : $"{g.Key.Aircraft} * {g.Key.Tail} - {g.Key.Date}";

                    var sortedProjects = g
                        .OrderBy(GetSideSortOrder)
                        .ThenBy(p => p.ProjectName)
                        .ToList();

                    return new AircraftFolder
                    {
                        AircraftName = folderTitle,
                        Projects = new ObservableCollection<ProjectDisplayViewModel>(sortedProjects)
                    };
                });

            GroupedProjects = new ObservableCollection<AircraftFolder>(groups);

            _recentProjects = new ObservableCollection<ProjectDisplayViewModel>(allProjectsList);
            ProjectsView = CollectionViewSource.GetDefaultView(_recentProjects);
            ProjectsView.SortDescriptions.Add(new SortDescription(nameof(ProjectDisplayViewModel.LastModifiedDate), ListSortDirection.Descending));
            ProjectsView.Filter = FilterProjects;

            NextImageCommand = new RelayCommand(ShowNextImage, _ => CanShowNextImage());
            PreviousImageCommand = new RelayCommand(ShowPreviousImage, _ => CanShowPreviousImage());
            StartNewProjectCommand = new RelayCommand(param => OnStartNewProjectRequested?.Invoke(_currentUser));
            LogoutCommand = new RelayCommand(param => OnLogoutRequested?.Invoke());
            OpenProjectCommand = new RelayCommand(OpenSelectedProject, _ => SelectedProject != null);
            SwitchThemeCommand = new RelayCommand(_ => ThemeService.Instance.SwitchTheme());
            DeleteProjectCommand = new RelayCommand(DeleteProject);
            SelectProjectCommand = new RelayCommand(obj =>
            {
                if (obj is ProjectDisplayViewModel project) SelectedProject = project;
            });
            GenerateCombinedReportCommand = new RelayCommand(GenerateCombinedReport);

            UpdateImageDisplay();
        }

        /// <summary>
        /// The combined L+R report (M12, M13): the template filled by <see cref="ExcelReportService"/> (one cell map, header
        /// fields, unmapped pictures listed). With Excel installed the workbook opens for editing first, as before; without
        /// it the PDF is made directly. The PDF is written on a worker thread; the temp workbook is removed afterwards.
        /// </summary>
        private async void GenerateCombinedReport(object obj)
        {
            try { await GenerateCombinedReportAsync(obj as AircraftFolder); }
            catch (Exception ex)        // async void: nothing may escape (M15)
            {
                AppLog.Error("Combined report failed", ex);
                MessageBox.Show($"שגיאה בהפקת הדוח / The report could not be made:\n{ex.Message}", "שגיאה", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task GenerateCombinedReportAsync(AircraftFolder folder)
        {
            if (folder == null) return;
            var rightProject = folder.Projects.Where(p => IsSide(p, "R")).ToList();
            var leftProject = folder.Projects.Where(p => IsSide(p, "L")).ToList();
            if (rightProject.Count == 0 || leftProject.Count == 0)
            {
                MessageBox.Show("חסר פרויקט ימין (R) או שמאל (L) בתיקייה זו.\nThis folder needs a right (R) and a left (L) report.", "שגיאה");
                return;
            }
            // H1 residual: two reports of one side: say which one is used instead of picking silently
            string note = "";
            if (rightProject.Count > 1 || leftProject.Count > 1)
                note = $"\n\nThis folder has more than one report for a side; the most recently changed one is used: " +
                       $"{Newest(leftProject).ProjectName}, {Newest(rightProject).ProjectName}.";
            var left = Newest(leftProject).Report;
            var right = Newest(rightProject).Report;

            var (tempExcelPath, unmapped) = await Task.Run(() => ExcelReportService.BuildCombined(left, right));
            try
            {
                string unmappedNote = unmapped.Count > 0
                    ? "\n\nPictures without a place in the template (not in the report): " + string.Join(", ", unmapped)
                    : "";
                bool edited = false;
                if (ExcelReportService.ExcelInstalled())
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(tempExcelPath) { UseShellExecute = true });
                        edited = true;
                        MessageBox.Show("הקובץ נפתח. בצעי שינויים, שמרי, ולחצי אישור לייצוא PDF.\n" +
                                        "The workbook is open: make your changes, save, then press OK to make the PDF." + unmappedNote + note,
                                        "Combined report");
                    }
                    catch (System.ComponentModel.Win32Exception ex)
                    {
                        AppLog.Warn("Opening the workbook in Excel failed; making the PDF directly", ex);
                    }
                }
                if (!edited)
                    MessageBox.Show("Excel אינו מותקן - ה-PDF יופק ישירות מהתבנית המלאה.\n" +
                                    "Excel is not installed: the PDF is made directly from the filled template." + unmappedNote + note,
                                    "Combined report");

                string safeFolderName = string.Join("_", folder.AircraftName.Split(Path.GetInvalidFileNameChars()));
                var saveFileDialog = new SaveFileDialog { Filter = "PDF Files (*.pdf)|*.pdf", FileName = $"דוח משולב {safeFolderName}.pdf" };
                if (saveFileDialog.ShowDialog() != true) return;
                string pdf = saveFileDialog.FileName;
                await Task.Run(() => ExcelReportService.SaveAsPdf(tempExcelPath, pdf));
                MessageBox.Show($"!הדוח נשמר בהצלחה\nThe report was saved:\n{pdf}", "Combined report");
            }
            finally
            {
                try { File.Delete(tempExcelPath); } catch (Exception) { }     // still open in Excel: Windows cleans %TEMP%
            }
        }

        /// <summary>The report's side from its own field (H2: also "Left"/"Right" of older option lists), else from its name.</summary>
        private static bool IsSide(ProjectDisplayViewModel p, string side)
        {
            string s = p.Report?.AircraftSide?.Trim() ?? "";
            if (s.Length > 0) return s.Equals(side, StringComparison.OrdinalIgnoreCase) ||
                                     s.Equals(side == "L" ? "Left" : "Right", StringComparison.OrdinalIgnoreCase) ||
                                     s.Equals(side == "L" ? "שמאל" : "ימין", StringComparison.OrdinalIgnoreCase);
            return p.ProjectName.Contains($"({side})", StringComparison.OrdinalIgnoreCase);
        }

        private static ProjectDisplayViewModel Newest(List<ProjectDisplayViewModel> list) =>
            list.OrderByDescending(p => p.Report?.LastModifiedDate ?? DateTime.MinValue).First();

        private string ExtractAircraftName(string projectName)
        {
            if (string.IsNullOrEmpty(projectName)) return "General";
            // בדיקה אם קיים תו הכוכבית שקבענו כמפריד
            if (projectName.Contains("*"))
            {
                // פיצול לפי כוכבית ולקיחת החלק הראשון (שם המטוס)
                return projectName.Split('*')[0].Trim();
            }
            // fallback: אם אין כוכבית (עבור דוחות ישנים), ננסה מקף או מילה ראשונה
            if (projectName.Contains("-"))
            {
                return projectName.Split('-')[0].Trim();
            }
            return projectName.Split(' ')[0].Trim();
        }

        // מחלקה חדשה לייצוג תיקיית מטוס
        /*
        public class AircraftFolder
        {
            public string AircraftName { get; set; }
            public ObservableCollection<ProjectDisplayViewModel> Projects { get; set; } = new ObservableCollection<ProjectDisplayViewModel>();
        }*/
        public class AircraftFolder : BaseViewModel // הוספנו ירושה כדי שהמסך יתעדכן
        {
            public override string ToString() => AircraftName ?? "";      // R2-L10
            private string _aircraftName;
            private bool _isEditing;
            public string AircraftName
            {
                get => _aircraftName;
                set
                {
                    _aircraftName = value;
                    OnPropertyChanged(); // מעדכן את המסך כשהשם משתנה
                }
            }
            public bool IsEditing
            {
                get => _isEditing;
                set
                {
                    _isEditing = value;
                    OnPropertyChanged(); // מעדכן את המסך כשנכנסים/יוצאים ממצב עריכה
                }
            }

            public ObservableCollection<ProjectDisplayViewModel> Projects { get; set; } = new ObservableCollection<ProjectDisplayViewModel>();
        }

        // בתוך ה-ProjectHubViewModel:
        private ObservableCollection<AircraftFolder> _groupedProjects;
        public ObservableCollection<AircraftFolder> GroupedProjects
        {
            get => _groupedProjects;
            set { _groupedProjects = value; OnPropertyChanged(); }
        }

        /// <summary>
        /// The filtering logic applied to the ProjectsView.
        /// </summary>
        private bool FilterProjects(object item)
        {
            if (string.IsNullOrWhiteSpace(FilterText)) return true;

            if (item is ProjectDisplayViewModel project)
            {
                var filter = FilterText.Trim();
                // Check if the filter text appears in any key project fields.
                return (project.ProjectName?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false) ||
                       (project.InspectorName?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false) ||
                       (project.VerifierName?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false) ||
                       (project.RoleDisplayString?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false);
            }
            return false;
        }
        private void DeleteProject(object obj)
        {
            if (obj is not ProjectDisplayViewModel project)
                return;

            var result = MessageBox.Show(
                $"Delete project '{project.ProjectName}' ?\nThe administrator can restore it (Admin Panel, Deleted Reports).",
                "Confirm Delete",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes)
                return;

            // 1. G-6: hidden and recorded, not removed: the administrator can restore it or remove it for good (L7)
            if (!ReportService.Instance.SoftDelete(project.Report, _currentUser?.Username)) return;

            // 2. עדכון הטבלה המרכזית (זה מה שהיה לך)
            _recentProjects.Remove(project);

            // 3. עדכון התיקיות בצד (זה החלק החסר)
            // אנחנו מחפשים באיזו תיקייה הפרויקט הזה נמצא ומסירים אותו ממנה
            var folderContainingProject = GroupedProjects.FirstOrDefault(f => f.Projects.Contains(project));
            if (folderContainingProject != null)
            {
                folderContainingProject.Projects.Remove(project);

                if (folderContainingProject.Projects.Count == 0)
                {
                    GroupedProjects.Remove(folderContainingProject);
                }
            }
        }

        private void CreateNewFolder(object obj)
        {
            // 1. יצירת אובייקט התיקייה החדש
            var newFolder = new AircraftFolder
            {
                AircraftName = "New Aircraft", // שם ברירת מחדל
                IsEditing = true,               // הפעלת מצב עריכה (זה יראה את ה-TextBox)
                Projects = new ObservableCollection<ProjectDisplayViewModel>()
            };

            // 2. הוספה לרשימה שמוצגת ב-TreeView
            GroupedProjects.Add(newFolder);

        }

        /// <summary>
        /// Triggers the event to open the selected project in the editor.
        /// </summary>
        private void OpenSelectedProject(object obj)
        {
            // בודק אם קיבלנו פרויקט מה-TreeView (דרך הפרמטר obj)
            // אם לא, לוקח את הפרויקט שנבחר ב-DataGrid (SelectedProject)
            var projectToOpen = (obj as ProjectDisplayViewModel) ?? SelectedProject;

            if (projectToOpen != null)
            {
                OnOpenProjectRequested?.Invoke(projectToOpen.Report, projectToOpen.CurrentUserRole);
            }
        }

        // Methods for image preview navigation.
        // R2-L5: the index never leaves the picture list (a second click or a stale button state can't go past the end)
        private void ShowNextImage(object obj) { if (CanShowNextImage()) _currentImageIndex++; UpdateImageDisplay(); }
        private bool CanShowNextImage() => _selectedProject != null && _selectedProject.Report.ImagePaths.Count > 1 && _currentImageIndex < _selectedProject.Report.ImagePaths.Count - 1;
        private void ShowPreviousImage(object obj) { if (CanShowPreviousImage()) _currentImageIndex--; UpdateImageDisplay(); }
        private bool CanShowPreviousImage() => _selectedProject != null && _currentImageIndex > 0;

        /// <summary>
        /// Asynchronously loads and displays the current preview image for the selected project.
        /// </summary>
        private int _previewToken;

        private async void UpdateImageDisplay()
        {
            int token = ++_previewToken;
            BitmapSource imageToShow = null;
            if (_selectedProject != null && _selectedProject.Report.ImagePaths.Any())
            {
                _currentImageIndex = Math.Clamp(_currentImageIndex, 0, _selectedProject.Report.ImagePaths.Count - 1);
                ImageCounterText = $"Image {_currentImageIndex + 1} of {_selectedProject.Report.ImagePaths.Count}";
                string imagePath = _selectedProject.Report.ImagePaths[_currentImageIndex];

                // background load (DICOM too, R4-M5); network paths from the file are never opened (R2-M4)
                imageToShow = await ThumbnailLoader.LoadAsync(imagePath) as BitmapSource;
                if (token != _previewToken) return;          // a newer selection is loading
            }

            // If no image could be loaded, use the default placeholder.
            if (imageToShow == null)
            {
                try
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.UriSource = new Uri("pack://application:,,,/Assets/1.PNG", UriKind.Absolute);
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    imageToShow = bitmap;
                }
                catch (Exception ex)
                {
                    AppLog.Warn("The placeholder picture could not be loaded", ex);
                    imageToShow = null;
                }
                ImageCounterText = "No Images";
            }
            PreviewImageSource = imageToShow;

            // Update the state of the navigation buttons.
            ((RelayCommand)NextImageCommand).RaiseCanExecuteChanged();
            ((RelayCommand)PreviousImageCommand).RaiseCanExecuteChanged();     
        }   
    }
}

