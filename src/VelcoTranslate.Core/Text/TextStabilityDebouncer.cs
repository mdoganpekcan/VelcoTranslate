using System.Diagnostics;

namespace VelcoTranslate.Core.Text;

public class TextStabilityDebouncer
{
    private readonly Stopwatch _stopwatch = new();
    private string _candidateText = string.Empty;
    private string _lastEmittedText = string.Empty;
    private readonly object _lock = new();

    public int DebounceMs { get; set; }

    public TextStabilityDebouncer(int debounceMs = 140)
    {
        DebounceMs = Math.Max(50, debounceMs);
    }

    /// <summary>
    /// Processes newly recognized OCR text.
    /// Returns true and outputs stabilized text if it has stabilized and is ready for translation.
    /// </summary>
    public bool ProcessIncomingText(string? rawText, out string stabilizedText)
    {
        stabilizedText = string.Empty;
        string cleaned = CleanOcrText(rawText);

        lock (_lock)
        {
            // Empty text or same as already emitted
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                _candidateText = string.Empty;
                _stopwatch.Reset();
                return false;
            }

            if (string.Equals(cleaned, _lastEmittedText, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // If it's a completely new sentence or typewriter extension
            if (!string.Equals(cleaned, _candidateText, StringComparison.OrdinalIgnoreCase))
            {
                _candidateText = cleaned;
                _stopwatch.Restart();
                return false;
            }

            // Candidate has remained stable
            if (_stopwatch.IsRunning && _stopwatch.ElapsedMilliseconds >= DebounceMs)
            {
                _lastEmittedText = _candidateText;
                stabilizedText = _candidateText;
                _stopwatch.Reset();
                return true;
            }

            return false;
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _candidateText = string.Empty;
            _lastEmittedText = string.Empty;
            _stopwatch.Reset();
        }
    }

    public static string CleanOcrText(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        // Normalize multiple spaces and line endings
        string[] lines = input.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var cleanedLines = lines
            .Select(l => l.Trim())
            .Where(l => l.Length > 0);

        string joined = string.Join(" ", cleanedLines);
        // Clean common OCR garbage (isolated punctuation, random ticks)
        return joined.Trim(' ', '_', '~', '|', '`', '^');
    }
}
