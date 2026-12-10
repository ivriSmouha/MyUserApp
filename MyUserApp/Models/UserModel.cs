using System.Text.Json.Serialization;

namespace MyUserApp.Models
{
    /// <summary>
    /// Represents a user account in the application.
    /// </summary>
    public class UserModel
    {
        /// <summary>
        /// The user's unique login name.
        /// </summary>
        public string Username { get; set; }

        /// <summary>
        /// Only read from users.json files written by earlier versions (plain text). On load it is turned into
        /// <see cref="PasswordHash"/> and cleared, so it is never written again (H8).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Password { get; set; }

        /// <summary>Salted PBKDF2 hash of the password (<see cref="Services.PasswordHasher"/>); null = can't log in.</summary>
        public string PasswordHash { get; set; }

        /// <summary>The user must choose a new password at the next login (default admin, new accounts, after a reset).</summary>
        public bool MustChangePassword { get; set; }

        /// <summary>
        /// A flag indicating whether the user has administrative privileges.
        /// </summary>
        public bool IsAdmin { get; set; }

        /// <summary>
        /// G-8: "Delete user" disables the account instead of removing it, so past reports keep the real name. A disabled
        /// user can't log in and is not offered for new assignments; the administrator can enable the account again.
        /// </summary>
        public bool IsActive { get; set; } = true;
    }
}
