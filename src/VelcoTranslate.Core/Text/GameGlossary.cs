using System.Text.RegularExpressions;

namespace VelcoTranslate.Core.Text;

public class GameGlossary
{
    private readonly Dictionary<string, string> _terms = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public IReadOnlyDictionary<string, string> Terms
    {
        get
        {
            lock (_lock) return new Dictionary<string, string>(_terms);
        }
    }

    public void AddOrUpdateTerm(string originalTerm, string preferredReplacement)
    {
        if (string.IsNullOrWhiteSpace(originalTerm)) return;
        lock (_lock)
        {
            _terms[originalTerm.Trim()] = string.IsNullOrWhiteSpace(preferredReplacement) ? originalTerm.Trim() : preferredReplacement.Trim();
        }
    }

    public void RemoveTerm(string originalTerm)
    {
        lock (_lock)
        {
            _terms.Remove(originalTerm.Trim());
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _terms.Clear();
        }
    }

    /// <summary>
    /// Replaces protected terms with indexed placeholders (e.g. [[VT_0]]) before sending to translation APIs.
    /// </summary>
    public string ProtectTerms(string input, out List<string> replacements)
    {
        replacements = new List<string>();
        if (string.IsNullOrWhiteSpace(input)) return input;

        lock (_lock)
        {
            if (_terms.Count == 0) return input;

            string result = input;
            int index = 0;

            foreach (var kvp in _terms.OrderByDescending(t => t.Key.Length))
            {
                string pattern = $@"\b{Regex.Escape(kvp.Key)}\b";
                if (Regex.IsMatch(result, pattern, RegexOptions.IgnoreCase))
                {
                    string placeholder = $"[[VT_{index}]]";
                    result = Regex.Replace(result, pattern, placeholder, RegexOptions.IgnoreCase);
                    replacements.Add(kvp.Value);
                    index++;
                }
            }

            return result;
        }
    }

    /// <summary>
    /// Restores the protected replacement terms from the translated output.
    /// </summary>
    public string RestoreTerms(string translatedText, List<string> replacements)
    {
        if (string.IsNullOrWhiteSpace(translatedText) || replacements.Count == 0)
        {
            return translatedText;
        }

        string result = translatedText;
        for (int i = 0; i < replacements.Count; i++)
        {
            string placeholder = $"[[VT_{i}]]";
            // Also tolerate minor space insertions by translators (e.g. "[[ VT_0 ]]")
            string tolerantPattern = $@"\[\[\s*VT_{i}\s*\]\]";
            result = Regex.Replace(result, tolerantPattern, replacements[i], RegexOptions.IgnoreCase);
        }

        return result;
    }
}
