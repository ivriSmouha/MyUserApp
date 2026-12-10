using MyUserApp.Models;
using System.Collections.ObjectModel;
using System.Windows;

namespace MyUserApp.Services
{
    /// <summary>
    /// Singleton service that is the single source of truth for user accounts (users.json).
    /// Loading never throws: a damaged file falls back to its backup (<see cref="JsonStore"/>), and the loaded accounts are
    /// checked (H5, R2-M5): entries without a name are dropped, "[Deleted User]" is never an admin, and there is always at
    /// least one real admin. A save that fails tells the user and returns false instead of crashing.
    /// </summary>
    public class UserService
    {
        public const string DeletedUserUsername = "[Deleted User]";

        private static readonly Lazy<UserService> _instance = new Lazy<UserService>(() => new UserService());
        public static UserService Instance => _instance.Value;

        /// <summary>
        /// The list of users is an ObservableCollection so that the UI can update automatically
        /// anywhere it is used (e.g., in the admin panel).
        /// </summary>
        public ObservableCollection<UserModel> Users { get; private set; } = new ObservableCollection<UserModel>();

        private UserService()
        {
            Reload();
        }

        /// <summary>User names are unique regardless of case, so they are compared that way everywhere (L9).</summary>
        public static bool SameName(string a, string b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

        internal void Reload()
        {
            var result = JsonStore.Load<List<UserModel>>(AppPaths.Users);
            var notes = new List<string>();
            if (result.Problem != null) notes.Add(result.Problem);
            var users = result.Value ?? new List<UserModel>();
            bool changed = !result.Found && result.Problem == null;     // a new installation: write the defaults

            int dropped = users.RemoveAll(u => u == null || string.IsNullOrWhiteSpace(u.Username));
            if (dropped > 0) { notes.Add($"{dropped} account(s) without a user name were ignored."); changed = true; }
            var duplicates = users.GroupBy(u => u.Username.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList();
            foreach (var g in duplicates)
            {
                foreach (var extra in g.Skip(1)) users.Remove(extra);
                notes.Add($"Account \"{g.Key}\" was listed {g.Count()} times; the first one is used.");
                changed = true;
            }
            foreach (var u in users.Where(u => u.Username == DeletedUserUsername && u.IsAdmin))
            {
                u.IsAdmin = false;
                notes.Add($"\"{DeletedUserUsername}\" is a placeholder and can't be an administrator; admin rights removed.");
                changed = true;
            }
            if (!users.Any(u => u.IsAdmin && u.Username != DeletedUserUsername))
            {
                if (result.Found || result.Problem != null)
                    notes.Add("No administrator account was found, so the default \"admin\" account was added.");
                var admin = users.FirstOrDefault(u => SameName(u.Username, "admin"));
                if (admin != null) admin.IsAdmin = true;
                else users.Insert(0, NewDefaultAdmin());
                changed = true;
            }
            if (!users.Any(u => u.Username == DeletedUserUsername))
            {
                users.Add(new UserModel { Username = DeletedUserUsername, Password = "000", IsAdmin = false });
                changed = true;
            }

            Users = new ObservableCollection<UserModel>(users);
            if (notes.Count > 0) DataProblems.Show(string.Join("\n\n", notes), "User accounts");
            // never overwrite a file that could not be read: it was kept as *.corrupt-<time>, and the user was told
            if (changed && (result.Found || result.Problem == null)) SaveUsers();
        }

        private static UserModel NewDefaultAdmin() => new UserModel { Username = "admin", Password = "123", IsAdmin = true };

        private bool SaveUsers()
        {
            try
            {
                JsonStore.Save(AppPaths.Users, Users);
                return true;
            }
            catch (DataSaveException ex)
            {
                DataProblems.Show(ex.Message, "User accounts not saved");
                return false;
            }
        }

        /// <summary>Adds a user. Returns false (after telling the user why) when the name is taken or reserved.</summary>
        public bool AddUser(UserModel newUser)
        {
            if (newUser == null || string.IsNullOrWhiteSpace(newUser.Username)) return false;
            if (Users.Any(u => SameName(u.Username, newUser.Username)))
            {
                MessageBox.Show("Username already exists.");
                return false;
            }

            if (SameName(newUser.Username, DeletedUserUsername))
            {
                MessageBox.Show($"'{DeletedUserUsername}' is a reserved username and cannot be created.", "Reserved Username");
                return false;
            }
            Users.Add(newUser);
            return SaveUsers();
        }

        /// <summary>
        /// Deletes a user after reassigning their projects to the special "[Deleted User]" account.
        /// </summary>
        public bool DeleteUserAndReassignProjects(UserModel userToDelete)
        {
            if (userToDelete == null || SameName(userToDelete.Username, "admin") || userToDelete.Username == DeletedUserUsername)
            {
                // This is a safety check. The UI should prevent this.
                MessageBox.Show("This user cannot be deleted.", "Deletion Not Allowed");
                return false;
            }

            // Step 1: Reassign projects.
            if (!ReportService.Instance.ReassignProjects(userToDelete.Username, DeletedUserUsername)) return false;

            // Step 2: Remove the user from the collection.
            Users.Remove(userToDelete);

            // Step 3: Save the updated user list.
            return SaveUsers();
        }
    }
}
