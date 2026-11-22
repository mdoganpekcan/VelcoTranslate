using System;
using System.Security.Cryptography;
using System.Text;

namespace VelcoTranslate.Core.Caching;

/// <summary>
/// Provider-scoped DPAPI encryption for at-rest secrets.
/// Uses Windows Data Protection API (CurrentUser scope) so only the
//   logged-in Windows user can decrypt. Never throws on unprotect failure —
/// callers check the `failed` out parameter and treat it as "key must be re-entered".
/// </summary>
public static class SecretProtector
{
    private const string DapiPrefix = "dpapi:";

    /// <summary>
    /// Encrypts plaintext with DPAPI. Empty string stays empty. Already-DPAPI
    /// ciphertexts are returned as-is (idempotent).
    /// </summary>
    public static string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return string.Empty;

        if (plaintext.StartsWith(DapiPrefix, StringComparison.Ordinal))
        {
            return plaintext;
        }

        byte[] encrypted = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(plaintext),
            optionalEntropy: null,
            scope: DataProtectionScope.CurrentUser);

        return DapiPrefix + Convert.ToBase64String(encrypted);
    }

    /// <summary>
    /// Decrypts stored text. Non-DPAPI values are returned as plaintext
    /// (legacy migration path). DPAPI failures set `failed = true` and return
    /// empty string — never throw.
    /// </summary>
    public static string Unprotect(string stored, out bool failed)
    {
        failed = false;

        if (string.IsNullOrEmpty(stored)) return string.Empty;

        if (!stored.StartsWith(DapiPrefix, StringComparison.Ordinal))
        {
            return stored;
        }

        string base64 = stored[DapiPrefix.Length..];
        byte[] encrypted;
        try
        {
            encrypted = Convert.FromBase64String(base64);
        }
        catch
        {
            failed = true;
            return string.Empty;
        }

        try
        {
            byte[] decrypted = ProtectedData.Unprotect(
                encrypted,
                optionalEntropy: null,
                scope: DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(decrypted);
        }
        catch
        {
            failed = true;
            return string.Empty;
        }
    }
}
