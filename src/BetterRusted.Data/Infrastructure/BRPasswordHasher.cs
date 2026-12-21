using System;

namespace BetterRusted.Data.Infrastructure
{
    /// <summary>
    /// bcrypt password hashing (work factor 12) with SHA-384 pre-hashing so passwords longer than bcrypt's 72-byte limit
    /// are not silently truncated.
    /// </summary>
    public static class BRPasswordHasher
    {
        /// <summary>bcrypt cost.</summary>
        public const int WorkFactor = 12;

        /// <summary>Maximum accepted password length in characters.</summary>
        public const int MaxLength = 128;

        /// <summary>Hashes a password.</summary>
        public static string Hash(string password)
        {
            if (password == null || password.Length == 0 || password.Length > MaxLength)
            {
                throw new ArgumentException("Password must be 1-" + MaxLength + " characters");
            }
            return BCrypt.Net.BCrypt.EnhancedHashPassword(password, BCrypt.Net.HashType.SHA384, WorkFactor);
        }

        /// <summary>Verifies a password in constant time relative to the hash. Returns false for malformed hashes.</summary>
        public static bool Verify(string password, string hash)
        {
            if (string.IsNullOrEmpty(password) || password.Length > MaxLength || string.IsNullOrEmpty(hash))
            {
                return false;
            }
            try
            {
                return BCrypt.Net.BCrypt.EnhancedVerify(password, hash, BCrypt.Net.HashType.SHA384);
            }
            catch (BCrypt.Net.SaltParseException)
            {
                return false;
            }
        }

        /// <summary>True when the hash uses a lower work factor than <see cref="WorkFactor"/> and should be replaced at next login.</summary>
        public static bool NeedsRehash(string hash) => BCrypt.Net.BCrypt.PasswordNeedsRehash(hash, WorkFactor);

        /// <summary>
        /// Checks password policy. Returns null when acceptable, otherwise the reason.
        /// </summary>
        public static string? CheckPolicy(string password, string username)
        {
            if (password == null || password.Length < 12)
            {
                return "Password must be at least 12 characters";
            }
            if (password.Length > MaxLength)
            {
                return "Password must be at most " + MaxLength + " characters";
            }
            if (string.Equals(password, username, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(password, "admin", StringComparison.OrdinalIgnoreCase) ||
                password.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "Password is too easy to guess";
            }
            var distinct = 0;
            var seen = new System.Collections.Generic.HashSet<char>();
            foreach (var c in password)
            {
                if (seen.Add(c))
                {
                    distinct++;
                }
            }
            return distinct < 5 ? "Password needs more distinct characters" : null;
        }
    }
}
