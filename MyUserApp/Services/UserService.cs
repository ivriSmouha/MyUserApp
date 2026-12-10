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
                users.Add(new UserModel { Username = DeletedUserUsername, IsAdmin = false });
                changed = true;
            }

            // H8: plain-text passwords from earlier versions become salted hashes, automatically; the placeholder
            // account can never log in; the built-in admin/123 must choose a new password at the next login.
            bool migrated = false;
            foreach (var u in users)
            {
                if (u.Username == DeletedUserUsername)
                {
                    if (u.Password != null || u.PasswordHash != null) { u.Password = null; u.PasswordHash = null; migrated = true; }
                    continue;
                }
                if (!string.IsNullOrEmpty(u.Password) && string.IsNullOrEmpty(u.PasswordHash))
                {
                    if (SameName(u.Username, "admin") && u.Password == "123") u.MustChangePassword = true;
                    u.PasswordHash = PasswordHasher.Hash(u.Password);
                    migrated = true;
                }
                if (u.Password != null) { u.Password = null; migrated = true; }
            }
            if (migrated)
            {
                changed = true;
                AppLog.Info("users.json: plain-text passwords replaced by salted hashes");
            }

            Users = new ObservableCollection<UserModel>(users);
            if (notes.Count > 0) DataProblems.Show(string.Join("\n\n", notes), "User accounts");
            // never overwrite a file that could not be read: it was kept as *.corrupt-<time>, and the user was told
            if (changed && (result.Found || result.Problem == null))
            {
                if (SaveUsers() && migrated) RemovePlainTextCopies();
            }
        }

        /// <summary>The built-in first account: admin / 123, which must be changed at the first login (H8).</summary>
        private static UserModel NewDefaultAdmin() =>
            new UserModel { Username = "admin", PasswordHash = PasswordHasher.Hash("123"), MustChangePassword = true, IsAdmin = true };

        /// <summary>
        /// After the passwords were hashed, the previous users.json (.bak) and the daily copies still hold them in plain
        /// text: those copies are replaced with the current (hashed) accounts, so no plain password stays on disk.
        /// </summary>
        private void RemovePlainTextCopies()
        {
            string current = System.Text.Json.JsonSerializer.Serialize(Users, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            var candidates = new List<string> { AppPaths.Users + ".bak" };
            if (System.IO.Directory.Exists(AppPaths.Backups))
                candidates.AddRange(System.IO.Directory.GetFiles(AppPaths.Backups, System.IO.Path.GetFileNameWithoutExtension(AppPaths.Users) + "-*.json"));
            foreach (var file in candidates)
            {
                try
                {
                    if (!System.IO.File.Exists(file)) continue;
                    var old = System.Text.Json.JsonSerializer.Deserialize<List<UserModel>>(System.IO.File.ReadAllText(file));
                    if (old != null && old.Any(u => !string.IsNullOrEmpty(u?.Password)))
                        System.IO.File.WriteAllText(file, current);
                }
                catch (Exception ex) { AppLog.Warn($"Could not clean the old copy {file}", ex); }
            }
        }

        /// <summary>
        /// The account for these credentials, or null. "[Deleted User]" and accounts without a password never log in;
        /// names are compared ignoring case, the password in constant time (H8).
        /// </summary>
        public UserModel Authenticate(string username, string password)
        {
            var user = Users.FirstOrDefault(u => SameName(u.Username, username));
            if (user == null || user.Username == DeletedUserUsername || string.IsNullOrEmpty(user.PasswordHash)) return null;
            return PasswordHasher.Verify(password ?? "", user.PasswordHash) ? user : null;
        }

        /// <summary>Sets a user's password (stored as a hash). Returns false, after telling the user why, if it can't.</summary>
        public bool SetPassword(UserModel user, string newPassword, bool mustChange)
        {
            if (user == null || user.Username == DeletedUserUsername) return false;
            string problem = PasswordHasher.Problem(newPassword, user.Username);
            if (problem != null) { MessageBox.Show(problem, "Password"); return false; }
            string oldHash = user.PasswordHash;
            bool oldMust = user.MustChangePassword;
            user.PasswordHash = PasswordHasher.Hash(newPassword);
            user.MustChangePassword = mustChange;
            if (SaveUsers()) return true;
            user.PasswordHash = oldHash;
            user.MustChangePassword = oldMust;
            return false;
        }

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
