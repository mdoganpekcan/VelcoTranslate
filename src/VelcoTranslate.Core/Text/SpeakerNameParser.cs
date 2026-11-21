namespace VelcoTranslate.Core.Text;

/// <summary>
/// Parses speaker prefixes like "Jason: Let's go!" or "ATREUS: Watch out!"
/// so the overlay can highlight the speaker name in a distinct accent color.
/// </summary>
public static class SpeakerNameParser
{
    public const int MaxSpeakerPrefixLength = 30;

    public static (string? Speaker, string Body) SplitSpeaker(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (null, string.Empty);
        }

        string trimmed = text.Trim();
        int colonIdx = trimmed.IndexOf(':');

        if (colonIdx <= 0 || colonIdx > MaxSpeakerPrefixLength)
        {
            return (null, trimmed);
        }

        // Require at least one space after colon (avoid timestamps like 12:30 or URLs like http://)
        if (colonIdx + 1 >= trimmed.Length || trimmed[colonIdx + 1] != ' ')
        {
            return (null, trimmed);
        }

        string candidate = trimmed[..colonIdx].Trim();
        string body = trimmed[(colonIdx + 1)..].Trim();

        if (candidate.Length < 1 || body.Length < 1)
        {
            return (null, trimmed);
        }

        // Must start with an uppercase letter (supports Unicode e.g. Turkish İ/Ş/Ö/Ü/Ç/Ğ)
        if (!char.IsUpper(candidate[0]))
        {
            return (null, trimmed);
        }

        // Speaker name should not contain sentence-ending punctuation or more than 4 words
        int wordCount = 1;
        for (int i = 0; i < candidate.Length; i++)
        {
            char c = candidate[i];
            if (c == '?' || c == '!' || c == ',' || c == ';' || c == '/')
            {
                return (null, trimmed);
            }
            if (c == ' ') wordCount++;
        }

        if (wordCount > 4)
        {
            return (null, trimmed);
        }

        return (candidate, body);
    }
}
