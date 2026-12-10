using MyUserApp.Models;
using System.Windows;

namespace MyUserApp.ViewModels
{
    /// <summary>
    /// The main ViewModel for the application. It acts as a controller,
    /// managing which view is currently displayed (e.g., Login, Project Hub, Editor).
    /// </summary>
    public class MainViewModel : BaseViewModel
    {
        /// <summary>
        /// The currently active ViewModel, which is bound to the main window's content.
        /// </summary>
        private BaseViewModel _currentView;
        public BaseViewModel CurrentView
        {
            get => _currentView;
            set
            {
                if (ReferenceEquals(_currentView, value)) return;
                var previous = _currentView;
                _currentView = value;
                OnPropertyChanged();
                (previous as IDisposable)?.Dispose();     // L4: a closed editor frees its picture at once
            }
        }

        // Stores the currently logged-in user.
        private UserModel _currentUser;

        /// <summary>
        /// Initializes the MainViewModel and displays the login view.
        /// </summary>
        public MainViewModel()
        {
            ShowLoginView();
        }

        /// <summary>
        /// Navigates to the Login view.
        /// </summary>
        private void ShowLoginView()
        {
            _currentUser = null;
            var loginVM = new LoginViewModel(AuthenticateUser);
            loginVM.OnLoginSuccess += OnLoginSucceeded;
            CurrentView = loginVM;
        }

        /// <summary>
        /// Callback method executed upon a successful login. Navigates to the
        /// appropriate view based on the user's role (Admin or standard user).
        /// </summary>
        /// <param name="user">The successfully authenticated user.</param>
        private void OnLoginSucceeded(UserModel user)
        {
            // H8: the built-in admin, a new account or a reset password must be replaced before going on
            while (user.MustChangePassword)
            {
                string pw = NewPasswordPrompt("Choose a new password", user.Username);
                if (pw == null)
                {
                    MessageBox.Show("A new password is needed before you can continue.\nיש לבחור סיסמה חדשה כדי להמשיך.", "New password");
                    ShowLoginView();
                    return;
                }
                if (Services.UserService.Instance.SetPassword(user, pw, mustChange: false)) break;
            }
            _currentUser = user;
            if (user.IsAdmin)
            {
                var adminPanelVM = new AdminPanelViewModel(user.Username);
                adminPanelVM.OnLogoutRequested += ShowLoginView;
                CurrentView = adminPanelVM;
            }
            else
            {
                ShowProjectHub(user);
            }
        }

        /// <summary>
        /// Navigates to the Project Hub view for a given user.
        /// </summary>
        /// <param name="user">The current user.</param>
        private void ShowProjectHub(UserModel user)
        {
            if (user == null) { ShowLoginView(); return; }
            var projectHubVM = new ProjectHubViewModel(user);
            projectHubVM.OnLogoutRequested += ShowLoginView;
            projectHubVM.OnStartNewProjectRequested += ShowReportEntryScreen;
            projectHubVM.OnOpenProjectRequested += async (report, role) => await ShowImageEditorAsync(report, user, role);
            CurrentView = projectHubVM;
        }

        /// <summary>
        /// Navigates to the screen for creating a new inspection report.
        /// </summary>
        /// <param name="user">The user creating the report.</param>
        private void ShowReportEntryScreen(UserModel user)
        {
            var reportEntryVM = new ReportEntryViewModel(user);
            reportEntryVM.OnCancelled += () => ShowProjectHub(user);
            reportEntryVM.OnReportSubmitted += async (report) => await OnReportSubmissionSucceededAsync(report, user);
            reportEntryVM.OnLogoutRequested += ShowLoginView;
            CurrentView = reportEntryVM;
        }

        /// <summary>
        /// Callback executed after a new report is created. It automatically
        /// navigates to the Image Editor for the new report.
        /// </summary>
        private async Task OnReportSubmissionSucceededAsync(InspectionReportModel report, UserModel user)
        {
            // R2-L4: the creator opens the report in the role the report gives them; one who is not assigned goes to the Hub
            var role = new ProjectDisplayViewModel(report, user);
            if (Services.UserService.SameName(report.InspectorName, user.Username) || Services.UserService.SameName(report.VerifierName, user.Username))
            {
                await ShowImageEditorAsync(report, user, role.CurrentUserRole);
                return;
            }
            MessageBox.Show($"The report was created. You are not its inspector or verifier ({report.InspectorName} / {report.VerifierName}), " +
                            "so it is not opened for editing.", "Report created", MessageBoxButton.OK, MessageBoxImage.Information);
            ShowProjectHub(user);
        }

        /// <summary>
        /// Navigates to the Image Editor view for a specific report.
        /// </summary>
        /// <param name="report">The report to be edited.</param>
        /// <param name="user">The current user.</param>
        /// <param name="role">The role of the user for this specific report.</param>
        private async Task ShowImageEditorAsync(InspectionReportModel report, UserModel user, AuthorType role)
        {
            var imageEditorVM = new ImageEditorViewModel(report, user, role);
            imageEditorVM.OnFinished += () => ShowProjectHub(user);
            CurrentView = imageEditorVM;
            await imageEditorVM.InitializeAsync();
        }

        /// <summary>
        /// Performs user authentication by checking credentials.
        /// </summary>
        /// <param name="username">The username to authenticate.</param>
        /// <param name="password">The password to authenticate.</param>
        /// <returns>The UserModel if authentication is successful; otherwise, null.</returns>
        private UserModel AuthenticateUser(string username, string password) =>
            Services.UserService.Instance.Authenticate(username, password);

        /// <summary>
        /// Asks the user for a new password (title, user name) and returns it, or null when cancelled. A window by default;
        /// replaceable for tests.
        /// </summary>
        internal static Func<string, string, string> NewPasswordPrompt { get; set; } = (title, username) =>
        {
            var w = new Views.ChangePasswordWindow(title, username) { Owner = Application.Current?.MainWindow };
            return w.ShowDialog() == true ? w.NewPassword : null;
        };
    }
}