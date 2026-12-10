using System.Security.Cryptography;

namespace MyUserApp.Services
{
    /// <summary>
    /// Salted PBKDF2-SHA256 password hashes (H8): "pbkdf2-sha256$&lt;iterations&gt;$&lt;salt base64&gt;$&lt;hash base64&gt;".
    /// The plain password is never stored; checking compares in constant time.
    /// </summary>
    public static class PasswordHasher
    {
        public const int Iterations = 120_000;
        private const string Scheme = "pbkdf2-sha256";
        private const int SaltBytes = 16, HashBytes = 32;

        public static string Hash(string password)
        {
            ArgumentNullException.ThrowIfNull(password);
            byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
            return $"{Scheme}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
        }

        /// <summary>True when <paramref name="password"/> matches <paramref name="stored"/>; false for anything malformed.</summary>
        public static bool Verify(string password, string stored)
        {
            if (password == null || string.IsNullOrEmpty(stored)) return false;
            var parts = stored.Split('$');
            if (parts.Length != 4 || parts[0] != Scheme || !int.TryParse(parts[1], out int iterations) || iterations < 1) return false;
            try
            {
                byte[] salt = Convert.FromBase64String(parts[2]);
                byte[] want = Convert.FromBase64String(parts[3]);
                byte[] got = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, want.Length);
                return CryptographicOperations.FixedTimeEquals(got, want);
            }
            catch (FormatException) { return false; }
        }

        /// <summary>The smallest password the app accepts (kept low so no existing workflow is blocked).</summary>
        public const int MinLength = 4;

        /// <summary>Why a new password is not accepted, or null.</summary>
        public static string Problem(string password, string username)
        {
            if (string.IsNullOrEmpty(password) || password.Length < MinLength) return $"The password must have at least {MinLength} characters.";
            if (UserService.SameName(password, username)) return "The password can't be the user name.";
            if (password == "123" || password == "000") return "Choose a password other than the built-in default.";
            return null;
        }
    }
}
