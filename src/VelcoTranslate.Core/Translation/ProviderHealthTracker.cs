using System;
using System.Collections.Generic;
using System.Linq;

namespace VelcoTranslate.Core.Translation;

public enum ProviderHealthStatus
{
    Healthy = 0,
    Degraded = 1,
    Cooldown = 2,
    Unavailable = 3
}

public sealed record ProviderHealthSnapshot(
    string ProviderName,
    ProviderHealthStatus Status,
    double AverageLatencyMs,
    double SuccessRate,
    int ConsecutiveFailures,
    int SampleCount);

/// <summary>
/// Thread-safe rolling-window health tracker for translation providers.
/// Computes average latency, success rate, and automatic cooldown gating for smart auto-routing.
/// </summary>
public sealed class ProviderHealthTracker
{
    private sealed class ProviderWindow
    {
        public readonly Queue<(bool Success, long LatencyMs)> Samples = new();
        public int ConsecutiveFailures;
        public DateTimeOffset CooldownUntilUtc = DateTimeOffset.MinValue;
    }

    public static readonly TimeSpan DefaultCooldownDuration = TimeSpan.FromSeconds(30);

    private readonly int _windowSize;
    private readonly int _failureCooldownThreshold;
    private readonly TimeSpan _cooldownDuration;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _lock = new();
    private readonly Dictionary<string, ProviderWindow> _windows = new(StringComparer.OrdinalIgnoreCase);

    public ProviderHealthTracker(
        int windowSize = 10,
        int failureCooldownThreshold = 3,
        TimeSpan? cooldownDuration = null,
        Func<DateTimeOffset>? clock = null)
    {
        if (windowSize < 1)
            throw new ArgumentOutOfRangeException(nameof(windowSize), "Window size must be at least 1.");
        if (failureCooldownThreshold < 1)
            throw new ArgumentOutOfRangeException(nameof(failureCooldownThreshold), "Failure threshold must be at least 1.");

        _windowSize = windowSize;
        _failureCooldownThreshold = failureCooldownThreshold;
        _cooldownDuration = cooldownDuration ?? DefaultCooldownDuration;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public void RecordSuccess(string providerName, long latencyMs)
    {
        if (string.IsNullOrWhiteSpace(providerName)) return;

        lock (_lock)
        {
            var win = GetOrCreateWindowLocked(providerName);
            win.ConsecutiveFailures = 0;
            win.CooldownUntilUtc = DateTimeOffset.MinValue;
            EnqueueSampleLocked(win, true, Math.Max(0, latencyMs));
        }
    }

    public void RecordFailure(string providerName, long latencyMs = 0)
    {
        if (string.IsNullOrWhiteSpace(providerName)) return;

        lock (_lock)
        {
            var win = GetOrCreateWindowLocked(providerName);
            win.ConsecutiveFailures++;
            EnqueueSampleLocked(win, false, Math.Max(0, latencyMs));

            if (win.ConsecutiveFailures >= _failureCooldownThreshold)
            {
                win.CooldownUntilUtc = _clock() + _cooldownDuration;
            }
        }
    }

    public bool ShouldSkipProvider(string providerName)
    {
        if (string.IsNullOrWhiteSpace(providerName)) return false;

        lock (_lock)
        {
            if (!_windows.TryGetValue(providerName, out var win))
                return false;

            return _clock() < win.CooldownUntilUtc;
        }
    }

    public ProviderHealthSnapshot GetSnapshot(string providerName)
    {
        if (string.IsNullOrWhiteSpace(providerName))
            return new ProviderHealthSnapshot(string.Empty, ProviderHealthStatus.Unavailable, 0, 0, 0, 0);

        lock (_lock)
        {
            if (!_windows.TryGetValue(providerName, out var win) || win.Samples.Count == 0)
            {
                return new ProviderHealthSnapshot(providerName, ProviderHealthStatus.Healthy, 0, 1.0, 0, 0);
            }

            return BuildSnapshotLocked(providerName, win, _clock());
        }
    }

    public IReadOnlyList<ProviderHealthSnapshot> GetAllSnapshots()
    {
        lock (_lock)
        {
            DateTimeOffset now = _clock();
            return _windows
                .Select(kv => BuildSnapshotLocked(kv.Key, kv.Value, now))
                .OrderBy(s => s.ProviderName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _windows.Clear();
        }
    }

    private ProviderWindow GetOrCreateWindowLocked(string providerName)
    {
        if (!_windows.TryGetValue(providerName, out var win))
        {
            win = new ProviderWindow();
            _windows[providerName] = win;
        }
        return win;
    }

    private void EnqueueSampleLocked(ProviderWindow win, bool success, long latencyMs)
    {
        win.Samples.Enqueue((success, latencyMs));
        while (win.Samples.Count > _windowSize)
        {
            win.Samples.Dequeue();
        }
    }

    private static ProviderHealthSnapshot BuildSnapshotLocked(string name, ProviderWindow win, DateTimeOffset now)
    {
        int count = win.Samples.Count;
        int successes = 0;
        long totalLatency = 0;
        int latencySamples = 0;

        foreach (var (ok, lat) in win.Samples)
        {
            if (ok)
            {
                successes++;
                totalLatency += lat;
                latencySamples++;
            }
        }

        double successRate = count > 0 ? (double)successes / count : 1.0;
        double avgLatency = latencySamples > 0 ? (double)totalLatency / latencySamples : 0.0;

        ProviderHealthStatus status;
        if (now < win.CooldownUntilUtc)
        {
            status = ProviderHealthStatus.Cooldown;
        }
        else if (win.ConsecutiveFailures >= 2 || successRate < 0.6 || avgLatency > 2000.0)
        {
            status = ProviderHealthStatus.Degraded;
        }
        else
        {
            status = ProviderHealthStatus.Healthy;
        }

        return new ProviderHealthSnapshot(name, status, Math.Round(avgLatency, 1), Math.Round(successRate, 2), win.ConsecutiveFailures, count);
    }
}
