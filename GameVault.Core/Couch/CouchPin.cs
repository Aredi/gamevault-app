using System.Security.Cryptography;

namespace GameVault.Core.Couch
{
    /// <summary>
    /// The code of a profile on the living-room mode's login screen, kept as a salted hash. It keeps the children out of
    /// their parents' games; it is no safe: whoever uses this PC's desktop goes round it.
    /// </summary>
    public static class CouchPin
    {
        public const int Length = 4;
        private const int Rounds = 10_000;

        private static byte[] Hash(string code, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(code, salt, Rounds, HashAlgorithmName.SHA256, 32);

        /// <summary>What is kept of a code: "salt:hash".</summary>
        public static string Make(string code)
        {
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            return $"{Convert.ToHexString(salt)}:{Convert.ToHexString(Hash(code, salt))}";
        }

        public static bool Matches(string kept, string code)
        {
            try
            {
                string[] parts = kept.Split(':');
                return parts.Length == 2 && CryptographicOperations.FixedTimeEquals(Convert.FromHexString(parts[1]), Hash(code, Convert.FromHexString(parts[0])));
            }
            catch (FormatException) { return false; }
        }
    }
}
