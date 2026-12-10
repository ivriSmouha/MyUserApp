using MyUserApp.Models;
using MyUserApp.Services;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;

namespace MyUserApp.ViewModels
{
    /// <summary>
    /// ViewModel for the Admin Panel view. It handles all administrative logic,
    /// including user management and management of dropdown options.
    /// </summary>
    public class AdminPanelViewModel : BaseViewModel
    {
        #region User Management Properties
        /// <summary>
        /// A view collection of users that supports filtering.
        /// </summary>
        public ICollectionView UsersView { get; }

        /// <summary>
        /// Text used to filter the list of users.
        /// </summary>
        private string _userFilterText;
        public string UserFilterText
        {
            get => _userFilterText;
            set
            {
                _userFilterText = value;
                OnPropertyChanged();
                UsersView.Refresh(); // Refresh the filter when text changes.
            }
        }

        /// <summary>
        /// The username for a new user being created.
        /// </summary>
        private string _newUsername;
        public string NewUsername { get => _newUsername; set { _newUsername = value; OnPropertyChanged(); ((RelayCommand)AddUserCommand).RaiseCanExecuteChanged(); } }

        /// <summary>
        /// The password for a new user being created.
        /// </summary>
        private string _newPassword;
        public string NewPassword { get => _newPassword; set { _newPassword = value; OnPropertyChanged(); ((RelayCommand)AddUserCommand).RaiseCanExecuteChanged(); } }

        /// <summary>
        /// Flag indicating if the new user should be an admin.
        /// </summary>
        private bool _newUserIsAdmin;
        public bool NewUserIsAdmin { get => _newUserIsAdmin; set { _newUserIsAdmin = value; OnPropertyChanged(); } }
        #endregion

        #region Options Management Properties
        /// <summary>
        /// Provides access to the application's global options for binding.
        /// </summary>
        public AppOptionsModel AppOptions => OptionsService.Instance.Options;

        /// <summary>
        /// The name of a new aircraft type to add.
        /// </summary>
        private string _newAircraftType;
        public string NewAircraftType { get => _newAircraftType; set { _newAircraftType = value; OnPropertyChanged(); ((RelayCommand)AddAircraftTypeCommand).RaiseCanExecuteChanged(); } }

        /// <summary>
        /// The name of a new aircraft side to add.
        /// </summary>
        private string _newAircraftSide;
        public string NewAircraftSide { get => _newAircraftSide; set { _newAircraftSide = value; OnPropertyChanged(); ((RelayCommand)AddAircraftSideCommand).RaiseCanExecuteChanged(); } }

        /// <summary>
        /// The name of a new inspection reason to add.
        /// </summary>
        private string _newReason;
        public string NewReason { get => _newReason; set { _newReason = value; OnPropertyChanged(); ((RelayCommand)AddReasonCommand).RaiseCanExecuteChanged(); } }

        /// <summary>
        /// A new tail number to add.
        /// </summary>
        private string _newTailNumber;
        public string NewTailNumber { get => _newTailNumber; set { _newTailNumber = value; OnPropertyChanged(); ((RelayCommand)AddTailNumberCommand).RaiseCanExecuteChanged(); } }

        private string _newTestDate;
        public string NewTestDate
        {
            get => _newTestDate;
            set
            {
                _newTestDate = value;
                OnPropertyChanged();
                ((RelayCommand)AddTestDateCommand).RaiseCanExecuteChanged();
            }
        }
        #endregion

        #region Commands
        public ICommand AddUserCommand { get; }
        public ICommand DeleteUserCommand { get; }
        public ICommand ResetPasswordCommand { get; }
        public ICommand SaveAssignmentsCommand { get; }

        /// <summary>
        /// Report assignments (R2-H3): the editor no longer lets an assignee change Inspector/Verifier; the admin does it
        /// here. One row per report.
        /// </summary>
        public ObservableCollection<AssignmentRow> Assignments { get; } = new ObservableCollection<AssignmentRow>();

        /// <summary>Who can be assigned: real accounts (not the "[Deleted User]" placeholder, not administrators).</summary>
        public ObservableCollection<string> AssignableUsers { get; } = new ObservableCollection<string>();
        public ICommand LogoutCommand { get; }
        public ICommand SwitchThemeCommand { get; }
        public ICommand AddAircraftTypeCommand { get; }
        public ICommand DeleteAircraftTypeCommand { get; }
        public ICommand AddAircraftSideCommand { get; }
        public ICommand DeleteAircraftSideCommand { get; }
        public ICommand AddReasonCommand { get; }
        public ICommand DeleteReasonCommand { get; }
        public ICommand AddTailNumberCommand { get; }
        public ICommand DeleteTailNumberCommand { get; }
        public ICommand AddTestDateCommand { get; }
        public ICommand DeleteTestDateCommand { get; }
        #endregion

        /// <summary>
        /// Event triggered to request a logout action from the main view.
        /// </summary>
        public event Action OnLogoutRequested;

        /// <summary>
        /// Initializes a new instance of the AdminPanelViewModel.
        /// Sets up data views and commands.
        /// </summary>
        private readonly string _adminName;

        /// <summary>G-6: reports deleted from the Hub (hidden, restorable).</summary>
        public ObservableCollection<InspectionReportModel> DeletedReports { get; } = new ObservableCollection<InspectionReportModel>();
        public ICommand RestoreReportCommand { get; }
        public ICommand PurgeReportCommand { get; }

        public AdminPanelViewModel(string adminName = "admin")
        {
            _adminName = adminName;
            RestoreReportCommand = new RelayCommand(o =>
            {
                if (o is InspectionReportModel r && ReportService.Instance.Restore(r, _adminName)) { LoadDeletedReports(); LoadAssignments(); }
            });
            PurgeReportCommand = new RelayCommand(o =>
            {
                if (o is not InspectionReportModel r) return;
                if (MessageBox.Show($"Remove '{r.ProjectName}' permanently?\nIts pictures and exports go to the Recycle Bin; a copy of the record is kept in the data folder (deleted-reports).",
                                    "Delete permanently", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                MessageBox.Show(ReportService.Instance.Purge(r, _adminName), "Delete permanently");
                LoadDeletedReports();
            });
            LoadDeletedReports();
            // Set up the user list view and its filter.
            UsersView = CollectionViewSource.GetDefaultView(UserService.Instance.Users);
            UsersView.Filter = FilterUsers;

            // Initialize all commands for user and options management.
            AddUserCommand = new RelayCommand(AddNewUser, _ => CanAddNewUser());
            DeleteUserCommand = new RelayCommand(DeleteUser);
            ResetPasswordCommand = new RelayCommand(ResetPassword, o => o is UserModel u && u.Username != UserService.DeletedUserUsername);
            SaveAssignmentsCommand = new RelayCommand(_ => SaveAssignments());
            LoadAssignments();
            LogoutCommand = new RelayCommand(param => OnLogoutRequested?.Invoke());
            SwitchThemeCommand = new RelayCommand(_ => ThemeService.Instance.SwitchTheme());

            AddAircraftTypeCommand = new RelayCommand(AddAircraftType, _ => !string.IsNullOrWhiteSpace(NewAircraftType));
            DeleteAircraftTypeCommand = new RelayCommand(DeleteAircraftType);
            AddAircraftSideCommand = new RelayCommand(AddAircraftSide, _ => !string.IsNullOrWhiteSpace(NewAircraftSide));
            DeleteAircraftSideCommand = new RelayCommand(DeleteAircraftSide);
            AddReasonCommand = new RelayCommand(AddReason, _ => !string.IsNullOrWhiteSpace(NewReason));
            DeleteReasonCommand = new RelayCommand(DeleteReason);
            AddTailNumberCommand = new RelayCommand(AddTailNumber, _ => !string.IsNullOrWhiteSpace(NewTailNumber));
            DeleteTailNumberCommand = new RelayCommand(DeleteTailNumber);
            AddTestDateCommand = new RelayCommand(AddTestDate, _ => !string.IsNullOrWhiteSpace(NewTestDate));
            DeleteTestDateCommand = new RelayCommand(DeleteTestDate);
        }

        #region Assignments and passwords
        private void LoadAssignments()
        {
            Assignments.Clear();
            foreach (var r in ReportService.Instance.GetAllReports().OrderByDescending(r => r.LastModifiedDate))
                Assignments.Add(new AssignmentRow(r));
            AssignableUsers.Clear();
            foreach (var u in UserService.Instance.Assignable)
                AssignableUsers.Add(u.Username);
        }

        private void SaveAssignments()
        {
            var changed = Assignments.Where(a => a.IsChanged).ToList();
            if (changed.Count == 0) { MessageBox.Show("No assignment was changed.", "Assignments"); return; }
            int saved = 0;
            foreach (var row in changed)
            {
                var r = row.Report;
                string before = $"{r.InspectorName} / {r.VerifierName}";
                string oldI = r.InspectorName, oldV = r.VerifierName;
                r.InspectorName = row.Inspector;
                r.VerifierName = row.Verifier;
                if (ReportService.Instance.UpdateReport(r))
                {
                    AppLog.Info($"Assignment of \"{r.ProjectName}\" ({r.ReportId}) changed by the administrator: {before} -> {row.Inspector} / {row.Verifier}");
                    AuditLog.Write(_adminName, "assignment changed", r.ReportId, $"{before} -> {row.Inspector} / {row.Verifier}");
                    row.AcceptChanges();
                    saved++;
                }
                else { r.InspectorName = oldI; r.VerifierName = oldV; }
            }
            MessageBox.Show($"{saved} report assignment(s) saved.", "Assignments");
        }

        private void ResetPassword(object obj)
        {
            if (obj is not UserModel user) return;
            string pw = MainViewModel.NewPasswordPrompt("Temporary password", user.Username);
            if (pw == null) return;
            if (UserService.Instance.SetPassword(user, pw, mustChange: true))
                MessageBox.Show($"{user.Username} must choose a new password at the next login.", "Password reset");
        }
        #endregion

        #region User Management Methods
        /// <summary>
        /// Filter logic for the UsersView. Returns true if a user should be visible.
        /// </summary>
        private bool FilterUsers(object item)
        {
            if (string.IsNullOrWhiteSpace(UserFilterText))
            {
                return true; // No filter text, so show all users.
            }
            if (item is UserModel user)
            {
                // Show user if their username contains the filter text (case-insensitive).
                return user.Username.Contains(UserFilterText, StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        /// <summary>
        /// Determines if the AddUserCommand can be executed.
        /// </summary>
        private bool CanAddNewUser() => !string.IsNullOrWhiteSpace(NewUsername) && !string.IsNullOrWhiteSpace(NewPassword);   // L5

        /// <summary>
        /// Executes the logic to add a new user.
        /// </summary>
        private void AddNewUser(object obj)
        {
            // H8: stored as a hash; the new user chooses their own password at the first login
            string problem = PasswordHasher.Problem(NewPassword, NewUsername);
            if (problem != null) { MessageBox.Show(problem, "Password"); return; }
            var newUser = new UserModel
            {
                Username = this.NewUsername?.Trim(), PasswordHash = PasswordHasher.Hash(this.NewPassword),
                MustChangePassword = true, IsAdmin = this.NewUserIsAdmin
            };
            if (!UserService.Instance.AddUser(newUser)) return;
            AuditLog.Write(_adminName, "user added", null, newUser.Username);
            // Clear input fields after adding the user.
            NewUsername = "";
            NewPassword = "";
            NewUserIsAdmin = false;
        }

        /// <summary>
        /// Executes the logic to delete a selected user after confirmation.
        /// </summary>
        /// <summary>
        /// G-8: the "Delete" button of a user disables the account (and "Enable" turns it back on). Past reports keep the
        /// name; open work can be given to someone else in Report Assignments.
        /// </summary>
        private void DeleteUser(object obj)
        {
            if (obj is not UserModel user) return;
            if (!user.IsActive)
            {
                if (UserService.Instance.SetActive(user, true, _adminName)) { UsersView.Refresh(); LoadAssignments(); }
                return;
            }
            var (inspectorCount, verifierCount) = ReportService.Instance.GetProjectCountsForUser(user.Username);
            string message = $"Disable the user '{user.Username}'?\n\n" +
                             "They can no longer log in and are not offered for new reports. Their name stays on past reports " +
                             $"({inspectorCount} as Inspector, {verifierCount} as Verifier); reassign open work in Report Assignments.\n" +
                             "You can enable the account again at any time.";
            if (MessageBox.Show(message, "Disable user", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes &&
                UserService.Instance.SetActive(user, false, _adminName))
            {
                UsersView.Refresh();
                LoadAssignments();
            }
        }

        private void LoadDeletedReports()
        {
            DeletedReports.Clear();
            foreach (var r in ReportService.Instance.GetDeletedReports()) DeletedReports.Add(r);
        }
        #endregion

        #region Options Management Methods
        /// <summary>
        /// Adds a new aircraft type to the global options.
        /// </summary>
        private void AddAircraftType(object obj)
        {
            OptionsService.Instance.AddAircraftType(NewAircraftType);
            NewAircraftType = "";
            OnPropertyChanged(nameof(AppOptions));
        }

        /// <summary>
        /// Deletes an aircraft type from the global options.
        /// </summary>
        private void DeleteAircraftType(object obj)
        {
            if (obj is string s)
            {
                OptionsService.Instance.DeleteAircraftType(s);
                OnPropertyChanged(nameof(AppOptions));
            }
        }

        /// <summary>
        /// Adds a new aircraft side to the global options.
        /// </summary>
        private void AddAircraftSide(object obj)
        {
            OptionsService.Instance.AddAircraftSide(NewAircraftSide);
            NewAircraftSide = "";
            OnPropertyChanged(nameof(AppOptions));
        }

        /// <summary>
        /// Deletes an aircraft side from the global options.
        /// </summary>
        private void DeleteAircraftSide(object obj)
        {
            if (obj is string s)
            {
                OptionsService.Instance.DeleteAircraftSide(s);
                OnPropertyChanged(nameof(AppOptions));
            }
        }

        /// <summary>
        /// Adds a new inspection reason to the global options.
        /// </summary>
        private void AddReason(object obj)
        {
            OptionsService.Instance.AddReason(NewReason);
            NewReason = "";
            OnPropertyChanged(nameof(AppOptions));
        }

        /// <summary>
        /// Deletes an inspection reason from the global options.
        /// </summary>
        private void DeleteReason(object obj)
        {
            if (obj is string s)
            {
                OptionsService.Instance.DeleteReason(s);
                OnPropertyChanged(nameof(AppOptions));
            }
        }

        /// <summary>
        /// Adds a new tail number to the global options.
        /// </summary>
        private void AddTailNumber(object obj)
        {
            OptionsService.Instance.AddTailNumber(NewTailNumber);
            NewTailNumber = "";
            OnPropertyChanged(nameof(AppOptions));
        }

        /// <summary>
        /// Deletes a tail number from the global options.
        /// </summary>
        private void DeleteTailNumber(object obj)
        {
            if (obj is string tailNumberToDelete)
            {
                OptionsService.Instance.DeleteTailNumber(tailNumberToDelete);
                OnPropertyChanged(nameof(AppOptions));
            }
        }

        /// <summary>
        /// Adds a new test date to the global options.
        /// </summary>
        /// 
        private void AddTestDate(object obj)
        {
            if (!string.IsNullOrWhiteSpace(NewTestDate))
            {
                OptionsService.Instance.AddTestDate(NewTestDate);
                NewTestDate = ""; // מרוקן את ה-TextBox לאחר הלחיצה
                OnPropertyChanged(nameof(AppOptions));
            }
        }

        /// <summary>
        /// Deletes a test date from the global options.
        /// </summary>
        private void DeleteTestDate(object obj)
        {
            if (obj is string dateToDelete)
            {
                OptionsService.Instance.DeleteTestDate(dateToDelete);
                OnPropertyChanged(nameof(AppOptions));
            }
        }
        #endregion
    }

    /// <summary>One report in the administrator's assignment list.</summary>
    public class AssignmentRow : BaseViewModel
    {
        public AssignmentRow(InspectionReportModel report)
        {
            Report = report;
            AcceptChanges();
        }

        public InspectionReportModel Report { get; }
        public string ProjectName => Report.ProjectName;
        public string TestDate => Report.TestDate;

        private string _inspector, _verifier;
        public string Inspector { get => _inspector; set { _inspector = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsChanged)); OnPropertyChanged(nameof(SamePerson)); } }
        public string Verifier { get => _verifier; set { _verifier = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsChanged)); OnPropertyChanged(nameof(SamePerson)); } }

        /// <summary>The same person inspects and verifies (allowed when the admin sets it; shown in the list).</summary>
        public bool SamePerson => UserService.SameName(Inspector, Verifier);
        public bool IsChanged => Inspector != Report.InspectorName || Verifier != Report.VerifierName;

        public void AcceptChanges()
        {
            Inspector = Report.InspectorName;
            Verifier = Report.VerifierName;
        }
    }
}
