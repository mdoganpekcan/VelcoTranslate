using System.Diagnostics;
using System.Runtime.InteropServices;
using VelcoTranslate.Core.Diagnostics;

namespace VelcoTranslate.Core.Interop;

public enum GlobalHotkeyAction
{
    ToggleEngine = 0, // F8
    SelectRoi = 1,    // F9
    ToggleOverlay = 2 // F10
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

    public const int DefaultDebounceMs = 250;

    private static readonly int[] VirtualKeys =
    {
        (int)NativeMethods.VK_F8,
        (int)NativeMethods.VK_F9,
        (int)NativeMethods.VK_F10
    };

    private static readonly int[] HotkeyIds =
    {
        HotkeyIdF8,
        HotkeyIdF9,
        HotkeyIdF10
    };

    private static readonly string[] KeyNames =
    {
        "F8",
        "F9",
        "F10"
    };

    private readonly Func<int, short> _keyStateReader;
    private readonly Func<long> _timestampProvider;
    private readonly long _debounceTicks;
    private readonly object _gateLock = new();

    // Fixed-size per-key state arrays (allocated once; zero-allocation in PollKeyStates)
    private readonly bool[] _wasKeyDown = new bool[3];
    private readonly long[] _lastTriggeredTimestamp = new long[3];
    private readonly bool[] _hasTriggeredOnce = new bool[3];
    private readonly bool[] _registeredHotkeys = new bool[3];

    // Rooted delegate reference so the GC never collects the WH_KEYBOARD_LL callback while hooked.
    private readonly NativeMethods.LowLevelKeyboardProc _llKeyboardProc;

    private nint _hwnd;
    private nint _hookHandle;
    private bool _disposed;

    public event Action<GlobalHotkeyAction>? HotkeyTriggered;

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
                break;
            case HotkeyIdF9:
                action = GlobalHotkeyAction.SelectRoi;
                break;
            case HotkeyIdF10:
                action = GlobalHotkeyAction.ToggleOverlay;
                break;
            default:
                return false;
        }

        TryTriggerAction(action, "WM_HOTKEY");
        return true;
    }

    /// <summary>
    /// Layer 2 entry point: handles low-level keyboard key-down virtual key codes through the shared debounce gate.
    /// </summary>
    public bool HandleLowLevelKeyDown(uint vkCode)
    {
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
                    if (vkCode is NativeMethods.VK_F8 or NativeMethods.VK_F9 or NativeMethods.VK_F10)
                    {
                        HandleLowLevelKeyDown(vkCode);
                    }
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

    private bool TryTriggerAction(GlobalHotkeyAction action, string source)
    {
        int idx = (int)action;
        if ((uint)idx >= 3) return false;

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
        lock (_gateLock)
        {
            if (_disposed) return;
            _disposed = true;
        }

        if (_hookHandle != 0)
        {
            NativeMethods.UnhookWindowsHookEx(_hookHandle);
            Log.Info("HOTKEY", $"[TRACE][HOTKEY] Unhooked WH_KEYBOARD_LL (handle=0x{_hookHandle:X})");
            _hookHandle = 0;
        }

        if (_hwnd != 0)
        {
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
