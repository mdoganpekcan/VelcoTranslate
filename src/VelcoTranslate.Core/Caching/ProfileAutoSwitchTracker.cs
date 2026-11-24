using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Caching;

/// <summary>
/// Pure, testable state machine that evaluates foreground process changes and determines
/// whether VelcoTranslate should automatically switch to a bound <see cref="GameProfile"/>.
/// Enforces self-process exclusion, deduplication, and a 15-second manual-override cooldown.
/// </summary>
public sealed class ProfileAutoSwitchTracker
{
    public static readonly TimeSpan DefaultManualOverrideCooldown = TimeSpan.FromSeconds(15);

    private readonly Func<DateTimeOffset> _clock;
    private readonly string _selfProcessName;
    private string? _lastMatchedProcessName;
    private DateTimeOffset _manualOverrideUntil = DateTimeOffset.MinValue;

    public ProfileAutoSwitchTracker(
        Func<DateTimeOffset>? clock = null,
        TimeSpan? manualOverrideCooldown = null,
        string? selfProcessName = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        ManualOverrideCooldown = manualOverrideCooldown ?? DefaultManualOverrideCooldown;
        _selfProcessName = GameProfileManager.NormalizeProcessName(
            string.IsNullOrWhiteSpace(selfProcessName) ? "VelcoTranslate.App" : selfProcessName);
    }

    public bool IsEnabled { get; set; } = true;

    public TimeSpan ManualOverrideCooldown { get; }

    public string? LastMatchedProcessName => _lastMatchedProcessName;

    public bool IsInManualCooldown => _clock() < _manualOverrideUntil;

    /// <summary>
    /// Called when the user manually selects a profile so auto-switching yields for the cooldown window.
    /// </summary>
    public void NotifyManualProfileSelection()
    {
        _manualOverrideUntil = _clock() + ManualOverrideCooldown;
        _lastMatchedProcessName = null;
    }

    /// <summary>
    /// Resets deduplication and cooldown state.
    /// </summary>
    public void Reset()
    {
        _lastMatchedProcessName = null;
        _manualOverrideUntil = DateTimeOffset.MinValue;
    }

    /// <summary>
    /// Evaluates the currently focused process and returns the target <see cref="GameProfile"/>
    /// to switch to, or <c>null</c> if no switch should occur.
    /// </summary>
    public GameProfile? EvaluateForegroundProcess(
        string? processName,
        GameProfile? currentProfile,
        IReadOnlyList<GameProfile>? profiles)
    {
        if (!IsEnabled || string.IsNullOrWhiteSpace(processName) || profiles == null || profiles.Count == 0)
            return null;

        string normalized = GameProfileManager.NormalizeProcessName(processName);
        if (normalized.Equals("All", StringComparison.OrdinalIgnoreCase))
            return null;

        // Ignore VelcoTranslate's own window so focusing the app never triggers or disrupts profile state.
        if (normalized.Equals(_selfProcessName, StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("VelcoTranslate", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (IsInManualCooldown)
            return null;

        // Deduplicate consecutive ticks on the same foreground process.
        if (string.Equals(normalized, _lastMatchedProcessName, StringComparison.OrdinalIgnoreCase))
            return null;

        _lastMatchedProcessName = normalized;

        var matched = GameProfileManager.FindMatchingProfileForProcess(normalized, profiles);
        if (matched == null)
            return null;

        if (currentProfile != null &&
            string.Equals(matched.Id, currentProfile.Id, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return matched;
    }
}
