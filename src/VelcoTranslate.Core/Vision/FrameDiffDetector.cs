namespace VelcoTranslate.Core.Vision;

public class FrameDiffDetector
{
    private byte[]? _previousMask;
    private readonly object _lock = new();

    public double ChangeThresholdPercent { get; set; } = 0.15; // 0.15% changed pixels triggers OCR

    /// <summary>
    /// Compares the current binary mask against the previous mask.
    /// Returns true if a significant change is detected (indicating subtitle appearance/change).
    /// </summary>
    public bool HasSignificantChange(ReadOnlySpan<byte> currentMask)
    {
        if (currentMask.IsEmpty) return false;

        lock (_lock)
        {
            if (_previousMask == null || _previousMask.Length != currentMask.Length)
            {
                _previousMask = currentMask.ToArray();
                // Check if the initial mask has any active subtitle pixels at all
                int activePixels = 0;
                for (int i = 0; i < currentMask.Length; i++)
                {
                    if (currentMask[i] > 0) activePixels++;
                }
                double activePercent = ((double)activePixels / currentMask.Length) * 100.0;
                return activePercent >= ChangeThresholdPercent;
            }

            int diffCount = 0;
            int total = currentMask.Length;

            for (int i = 0; i < total; i++)
            {
                if (currentMask[i] != _previousMask[i])
                {
                    diffCount++;
                }
            }

            double diffPercent = ((double)diffCount / total) * 100.0;
            bool changed = diffPercent >= ChangeThresholdPercent;

            if (changed)
            {
                currentMask.CopyTo(_previousMask);
            }

            return changed;
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _previousMask = null;
        }
    }
}
