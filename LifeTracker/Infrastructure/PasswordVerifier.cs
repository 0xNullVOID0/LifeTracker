using System.Security.Cryptography;
using System.Text;

namespace LifeTracker.Infrastructure;

internal static class PasswordVerifier
{
    // Hash both sides first so the fixed time compare depends only on content, never on string length, and cannot short-circuit on the first differing byte
    public static bool Matches(string provided, string expected)
    {
        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(providedHash, expectedHash);
    }
}
