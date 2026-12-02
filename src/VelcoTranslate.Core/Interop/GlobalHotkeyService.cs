using System.Diagnostics;
using System.Runtime.InteropServices;
using VelcoTranslate.Core.Diagnostics;

namespace VelcoTranslate.Core.Interop;

public enum GlobalHotkeyAction
{
    ToggleEngine = 0,  // F8
    SelectRoi = 1,     // F9
    ToggleOverlay = 2, // F10
    ToggleHistory = 3, // F11
    SnipTranslate = 4  // F7
}

/// <summary>
/// 3-layer global hotkey manager for F8, F9, and F10:
/// 1. RegisterHotKey (WM_HOTKEY)
/// 2. SetWindowsHookEx(WH_KEYBOARD_LL) (low-level keyboard hook)
/// 3. GetAsyncKeyState edge polling fallback (works in DirectInput / Exclusive Fullscreen / Elevated games)
/// All 3 layers route through a shared 250ms per-key debounce gate so a physical press fires strictly once.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    public const int HotkeyIdF8 = 9001;
    public const int HotkeyIdF9 = 9002;
    public const int HotkeyIdF10 = 9003;
    public const int HotkeyIdF11 = 9004;
    public const int HotkeyIdF7 = 9005;
    public const int HotkeyIdProfileBase = 9100;

    public const int DefaultDebounceMs = 250;

    private sealed class ProfileHotkeyEntry
    {
        public required string ProfileId { get; init; }
        public required uint Modifiers { get; init; }
        public required uint Vk { get; init; }
        public required int HotkeyId { get; init; }
        public bool Registered;
        public bool WasDown;
        public bool HasTriggeredOnce;
        public long LastTriggeredTimestamp;
    }

    private static readonly int[] VirtualKeys =
    {
        (int)NativeMethods.VK_F8,
        (int)NativeMethods.VK_F9,
        (int)NativeMethods.VK_F10,
        (int)NativeMethods.VK_F11,
        (int)NativeMethods.VK_F7
    };

    private static readonly int[] HotkeyIds =
    {
        HotkeyIdF8,
        HotkeyIdF9,
        HotkeyIdF10,
        HotkeyIdF11,
        HotkeyIdF7
    };

    private static readonly string[] KeyNames =
    {
        "F8",
        "F9",
        "F10",
        "F11",
        "F7"
    };

    private readonly Func<int, short> _keyStateReader;
    private readonly Func<long> _timestampProvider;
    private readonly long _debounceTicks;
    private readonly object _gateLock = new();

    // Fixed-size per-key state arrays (allocated once; zero-allocation in PollKeyStates)
    private readonly bool[] _wasKeyDown = new bool[VirtualKeys.Length];
    private readonly long[] _lastTriggeredTimestamp = new long[VirtualKeys.Length];
    private readonly bool[] _hasTriggeredOnce = new bool[VirtualKeys.Length];
    private readonly bool[] _registeredHotkeys = new bool[VirtualKeys.Length];

    // Per-profile hotkeys (swapped atomically on SetProfileHotkeys; zero-allocation in PollKeyStates)
    private ProfileHotkeyEntry[] _profileHotkeys = Array.Empty<ProfileHotkeyEntry>();

    // Rooted delegate reference so the GC never collects the WH_KEYBOARD_LL callback while hooked.
    private readonly NativeMethods.LowLevelKeyboardProc _llKeyboardProc;

    private nint _hwnd;
    private nint _hookHandle;
    private bool _disposed;

    public event Action<GlobalHotkeyAction>? HotkeyTriggered;
    public event Action<string>? ProfileHotkeyTriggered;

    public GlobalHotkeyService(int debounceMs = DefaultDebounceMs)
        : this(NativeMethods.GetAsyncKeyState, Stopwatch.GetTimestamp, Stopwatch.Frequency, debounceMs)
    {
    }

    public GlobalHotkeyService(
        Func<int, short> keyStateReader,
        Func<long> timestampProvider,
        long timestampFrequency,
        int debounceMs = DefaultDebounceMs)
    {
        _keyStateReader = keyStateReader ?? throw new ArgumentNullException(nameof(keyStateReader));
        _timestampProvider = timestampProvider ?? throw new ArgumentNullException(nameof(timestampProvider));
        if (timestampFrequency <= 0) throw new ArgumentOutOfRangeException(nameof(timestampFrequency));
        if (debounceMs < 0) throw new ArgumentOutOfRangeException(nameof(debounceMs));

        _debounceTicks = (debounceMs * timestampFrequency) / 1000L;
        _llKeyboardProc = LowLevelKeyboardCallback;
    }

    /// <summary>
    /// Installs Layer 1 (RegisterHotKey on <paramref name="hwnd"/>) and Layer 2 (WH_KEYBOARD_LL).
    /// Must be called on the UI thread with a message pump.
    /// </summary>
    public void Start(nint hwnd)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(GlobalHotkeyService));

        _hwnd = hwnd;

        // Layer 1: RegisterHotKey
        if (_hwnd != 0)
        {
            for (int i = 0; i < VirtualKeys.Length; i++)
            {
                bool ok = NativeMethods.RegisterHotKey(_hwnd, HotkeyIds[i], NativeMethods.MOD_NONE, (uint)VirtualKeys[i]);
                _registeredHotkeys[i] = ok;
                if (ok)
                {
                    Log.Info("HOTKEY", $"[TRACE][HOTKEY] RegisterHotKey succeeded for {KeyNames[i]} (id={HotkeyIds[i]})");
                }
                else
                {
                    int err = Marshal.GetLastWin32Error();
                    Log.Warn("HOTKEY", $"[TRACE][HOTKEY] RegisterHotKey failed for {KeyNames[i]} (id={HotkeyIds[i]}, win32Error={err}) — Layer 2/3 fallback active");
                }
            }

            RegisterProfileHotkeysOnHwnd();
        }

        // Layer 2: WH_KEYBOARD_LL
        if (_hookHandle == 0)
        {
            nint hMod = NativeMethods.GetModuleHandle(null);
            _hookHandle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _llKeyboardProc, hMod, 0);
            if (_hookHandle != 0)
            {
                Log.Info("HOTKEY", $"[TRACE][HOTKEY] SetWindowsHookEx(WH_KEYBOARD_LL) succeeded (handle=0x{_hookHandle:X})");
            }
            else
            {
                int err = Marshal.GetLastWin32Error();
                Log.Warn("HOTKEY", $"[TRACE][HOTKEY] SetWindowsHookEx(WH_KEYBOARD_LL) failed (win32Error={err}) — Layer 3 polling fallback active");
            }
        }
    }

    /// <summary>
    /// Replaces all active per-profile global hotkeys across Layer 1 (RegisterHotKey IDs 9100+),
    /// Layer 2 (WH_KEYBOARD_LL), and Layer 3 (PollKeyStates). Cleanly unregisters previous IDs.
    /// </summary>
    public void SetProfileHotkeys(IEnumerable<(string ProfileId, uint Modifiers, uint Vk)>? bindings)
    {
        if (_disposed) return;

        ProfileHotkeyEntry[] oldEntries;
        ProfileHotkeyEntry[] newEntries;

        var list = new List<ProfileHotkeyEntry>();
        if (bindings != null)
        {
            int nextId = HotkeyIdProfileBase;
            foreach (var (profileId, modifiers, vk) in bindings)
            {
                if (string.IsNullOrWhiteSpace(profileId) || vk == 0)
                    continue;

                list.Add(new ProfileHotkeyEntry
                {
                    ProfileId = profileId,
                    Modifiers = modifiers & 0x7u,
                    Vk = vk,
                    HotkeyId = nextId++
                });
            }
        }
        newEntries = list.ToArray();

        lock (_gateLock)
        {
            if (_disposed) return;
            oldEntries = _profileHotkeys;
            _profileHotkeys = newEntries;
        }

        if (_hwnd != 0)
        {
            UnregisterProfileHotkeys(oldEntries);
            RegisterProfileHotkeysOnHwnd();
        }
    }

    private void RegisterProfileHotkeysOnHwnd()
    {
        if (_hwnd == 0) return;

        ProfileHotkeyEntry[] entries;
        lock (_gateLock)
        {
            entries = _profileHotkeys;
        }

        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry.Registered) continue;
            bool ok = NativeMethods.RegisterHotKey(_hwnd, entry.HotkeyId, entry.Modifiers, entry.Vk);
            entry.Registered = ok;
            if (ok)
            {
                Log.Info("HOTKEY", $"[TRACE][HOTKEY] RegisterHotKey succeeded for profile '{entry.ProfileId}' (id={entry.HotkeyId}, mods={entry.Modifiers}, vk=0x{entry.Vk:X2})");
            }
            else
            {
                int err = Marshal.GetLastWin32Error();
                Log.Warn("HOTKEY", $"[TRACE][HOTKEY] RegisterHotKey failed for profile '{entry.ProfileId}' (id={entry.HotkeyId}, win32Error={err}) — Layer 2/3 fallback active");
            }
        }
    }

    private void UnregisterProfileHotkeys(ProfileHotkeyEntry[] entries)
    {
        if (_hwnd == 0 || entries.Length == 0) return;

        for (int i = 0; i < entries.Length; i++)
        {
            if (entries[i].Registered)
            {
                NativeMethods.UnregisterHotKey(_hwnd, entries[i].HotkeyId);
                entries[i].Registered = false;
            }
        }
    }

    /// <summary>
    /// Layer 1 handler: routes WM_HOTKEY messages from MainWindow.HwndHook through the shared debounce gate.
    /// Returns true if the hotkeyId belongs to this service.
    /// </summary>
    public bool TryHandleWmHotkey(int hotkeyId)
    {
        GlobalHotkeyAction action;
        switch (hotkeyId)
        {
            case HotkeyIdF8:
                action = GlobalHotkeyAction.ToggleEngine;
                TryTriggerAction(action, "WM_HOTKEY");
                return true;
            case HotkeyIdF9:
                action = GlobalHotkeyAction.SelectRoi;
                TryTriggerAction(action, "WM_HOTKEY");
                return true;
            case HotkeyIdF10:
                action = GlobalHotkeyAction.ToggleOverlay;
                TryTriggerAction(action, "WM_HOTKEY");
                return true;
            case HotkeyIdF11:
                action = GlobalHotkeyAction.ToggleHistory;
                TryTriggerAction(action, "WM_HOTKEY");
                return true;
            case HotkeyIdF7:
                action = GlobalHotkeyAction.SnipTranslate;
                TryTriggerAction(action, "WM_HOTKEY");
                return true;
        }

        if (hotkeyId >= HotkeyIdProfileBase)
        {
            ProfileHotkeyEntry[] entries;
            lock (_gateLock)
            {
                entries = _profileHotkeys;
            }

            for (int i = 0; i < entries.Length; i++)
            {
                if (entries[i].HotkeyId == hotkeyId)
                {
                    TryTriggerProfileHotkey(entries[i], "WM_HOTKEY");
                    return true;
                }
            }
        }

        return false;
    }

    private uint GetCurrentModifiers()
    {
        uint mods = 0;
        if ((_keyStateReader((int)NativeMethods.VK_MENU) & 0x8000) != 0) mods |= NativeMethods.MOD_ALT;
        if ((_keyStateReader((int)NativeMethods.VK_CONTROL) & 0x8000) != 0) mods |= NativeMethods.MOD_CONTROL;
        if ((_keyStateReader((int)NativeMethods.VK_SHIFT) & 0x8000) != 0) mods |= NativeMethods.MOD_SHIFT;
        return mods;
    }

    /// <summary>
    /// Layer 2 entry point: handles low-level keyboard key-down virtual key codes through the shared debounce gate.
    /// </summary>
    public bool HandleLowLevelKeyDown(uint vkCode)
    {
        ProfileHotkeyEntry[] entries;
        lock (_gateLock)
        {
            entries = _profileHotkeys;
        }

        if (entries.Length > 0)
        {
            uint currentMods = GetCurrentModifiers();
            for (int i = 0; i < entries.Length; i++)
            {
                if (entries[i].Vk == vkCode && entries[i].Modifiers == currentMods)
                {
                    return TryTriggerProfileHotkey(entries[i], "WH_KEYBOARD_LL");
                }
            }
        }

        GlobalHotkeyAction action;
        switch (vkCode)
        {
            case NativeMethods.VK_F8:
                action = GlobalHotkeyAction.ToggleEngine;
                break;
            case NativeMethods.VK_F9:
                action = GlobalHotkeyAction.SelectRoi;
                break;
            case NativeMethods.VK_F10:
                action = GlobalHotkeyAction.ToggleOverlay;
                break;
            case NativeMethods.VK_F11:
                action = GlobalHotkeyAction.ToggleHistory;
                break;
            case NativeMethods.VK_F7:
                action = GlobalHotkeyAction.SnipTranslate;
                break;
            default:
                return false;
        }

        return TryTriggerAction(action, "WH_KEYBOARD_LL");
    }

    /// <summary>
    /// Layer 3 fallback: zero-allocation edge-triggered polling via GetAsyncKeyState.
    /// Detects only rising edges (!wasDown &amp;&amp; isDown) and routes through the shared debounce gate.
    /// </summary>
    public void PollKeyStates()
    {
        if (_disposed) return;

        for (int i = 0; i < VirtualKeys.Length; i++)
        {
            short state = _keyStateReader(VirtualKeys[i]);
            bool isDown = (state & 0x8000) != 0;
            if (!_wasKeyDown[i] && isDown)
            {
                TryTriggerAction((GlobalHotkeyAction)i, "GetAsyncKeyState");
            }
            _wasKeyDown[i] = isDown;
        }

        ProfileHotkeyEntry[] entries;
        lock (_gateLock)
        {
            entries = _profileHotkeys;
        }

        if (entries.Length > 0)
        {
            uint currentMods = GetCurrentModifiers();
            for (int i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                bool vkDown = (_keyStateReader((int)entry.Vk) & 0x8000) != 0;
                bool comboDown = vkDown && currentMods == entry.Modifiers;
                if (!entry.WasDown && comboDown)
                {
                    TryTriggerProfileHotkey(entry, "GetAsyncKeyState");
                }
                entry.WasDown = comboDown;
            }
        }
    }

    private nint LowLevelKeyboardCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && !_disposed)
        {
            int msg = unchecked((int)wParam);
            if (msg == NativeMethods.WM_KEYDOWN || msg == NativeMethods.WM_SYSKEYDOWN)
            {
                try
                {
                    // KBDLLHOOKSTRUCT.vkCode is the first 32-bit field at offset 0 (zero-allocation read).
                    uint vkCode = (uint)Marshal.ReadInt32(lParam);
                    HandleLowLevelKeyDown(vkCode);
                }
                catch
                {
                    // Never allow an exception to break the global Windows hook chain.
                }
            }
        }

        // Always pass key events along; never swallow keys.
        return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private bool TryTriggerProfileHotkey(ProfileHotkeyEntry entry, string source)
    {
        long now = _timestampProvider();
        lock (_gateLock)
        {
            if (_disposed) return false;

            if (entry.HasTriggeredOnce)
            {
                long elapsedTicks = now - entry.LastTriggeredTimestamp;
                if (elapsedTicks < _debounceTicks)
                {
                    return false;
                }
            }

            entry.HasTriggeredOnce = true;
            entry.LastTriggeredTimestamp = now;
        }

        Log.Info("HOTKEY", $"[TRACE][HOTKEY] Triggered profile '{entry.ProfileId}' (mods={entry.Modifiers}, vk=0x{entry.Vk:X2}) via {source}");
        ProfileHotkeyTriggered?.Invoke(entry.ProfileId);
        return true;
    }

    private bool TryTriggerAction(GlobalHotkeyAction action, string source)
    {
        int idx = (int)action;
        if ((uint)idx >= (uint)VirtualKeys.Length) return false;

        long now = _timestampProvider();
        lock (_gateLock)
        {
            if (_disposed) return false;

            if (_hasTriggeredOnce[idx])
            {
                long elapsedTicks = now - _lastTriggeredTimestamp[idx];
                if (elapsedTicks < _debounceTicks)
                {
                    return false;
                }
            }

            _hasTriggeredOnce[idx] = true;
            _lastTriggeredTimestamp[idx] = now;
        }

        Log.Info("HOTKEY", $"[TRACE][HOTKEY] Triggered {action} via {source}");
        HotkeyTriggered?.Invoke(action);
        return true;
    }

    public void Dispose()
    {
        ProfileHotkeyEntry[] entriesToUnregister;
        lock (_gateLock)
        {
            if (_disposed) return;
            _disposed = true;
            entriesToUnregister = _profileHotkeys;
            _profileHotkeys = Array.Empty<ProfileHotkeyEntry>();
        }

        if (_hookHandle != 0)
        {
            NativeMethods.UnhookWindowsHookEx(_hookHandle);
            Log.Info("HOTKEY", $"[TRACE][HOTKEY] Unhooked WH_KEYBOARD_LL (handle=0x{_hookHandle:X})");
            _hookHandle = 0;
        }

        if (_hwnd != 0)
        {
            UnregisterProfileHotkeys(entriesToUnregister);

            for (int i = 0; i < HotkeyIds.Length; i++)
            {
                if (_registeredHotkeys[i])
                {
                    NativeMethods.UnregisterHotKey(_hwnd, HotkeyIds[i]);
                    _registeredHotkeys[i] = false;
                }
            }
            _hwnd = 0;
        }
    }
}
