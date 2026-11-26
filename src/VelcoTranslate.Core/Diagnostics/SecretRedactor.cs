using System.Text.RegularExpressions;

namespace VelcoTranslate.Core.Diagnostics;

/// <summary>
/// Masks API keys, bearer tokens, and auth query parameters before messages are written to logs.
/// </summary>
public static partial class SecretRedactor
{
    [GeneratedRegex(@"([?&](?:key|api_key|apikey|token|auth_key|access_token)=)[^&\s""'<>]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuerySecretRegex();

    [GeneratedRegex(@"((?:Authorization|x-goog-api-key|DeepL-Auth-Key|api-key)\s*[:=]\s*(?:Bearer\s+|DeepL-Auth-Key\s+)?)[^\r\n\s""',;]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeaderSecretRegex();

    [GeneratedRegex(@"\b(?:AIza[0-9A-Za-z_-]{20,}|sk-(?:proj-)?[0-9A-Za-z_-]{16,}|(?:ghp|gho|ghu|ghs|ghr)_[0-9A-Za-z]{20,}|github_pat_[0-9A-Za-z_]{20,})\b", RegexOptions.CultureInvariant)]
    private static partial Regex KnownKeyPrefixRegex();

    public static string Redact(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return string.Empty;
        }

        string redacted = QuerySecretRegex().Replace(message, "$1[REDACTED]");
        redacted = HeaderSecretRegex().Replace(redacted, "$1[REDACTED]");
        redacted = KnownKeyPrefixRegex().Replace(redacted, "[REDACTED_KEY]");
        return redacted;
    }
}
