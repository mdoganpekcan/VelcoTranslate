using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VelcoTranslate.Core.Interop;

public record ResilienceStatus(bool PriorityElevated, bool PowerThrottlingDisabled);

/// <summary>
/// Hardens VelcoTranslate against Windows 11 EcoQoS / Efficiency Mode power throttling
/// and AAA game CPU saturation so OCR & translation stay responsive during multi-hour sessions.
/// </summary>
public static class ProcessResilienceHelper
{
    private const int ProcessPowerThrottling = 4;
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
    private const uint PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(
        nint hProcess,
        int ProcessInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE ProcessInformation,
        uint ProcessInformationSize);

    public static ResilienceStatus ApplyHighResilienceMode()
    {
        bool priorityElevated = false;
        bool powerThrottlingDisabled = false;

        try
        {
            using var proc = Process.GetCurrentProcess();
            proc.PriorityClass = ProcessPriorityClass.AboveNormal;
            priorityElevated = true;
        }
        catch
        {
            // Ignore if OS policy restricts priority elevation
        }

        try
        {
            nint hProcess = GetCurrentProcess();
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED | PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION,
                StateMask = 0 // 0 = explicitly disable EcoQoS throttling and timer coalescing
            };

            uint size = (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>();
            powerThrottlingDisabled = SetProcessInformation(hProcess, ProcessPowerThrottling, ref state, size);

            // Fallback for older Windows 10 builds that do not recognize IGNORE_TIMER_RESOLUTION
            if (!powerThrottlingDisabled)
            {
                state.ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED;
                state.StateMask = 0;
                powerThrottlingDisabled = SetProcessInformation(hProcess, ProcessPowerThrottling, ref state, size);
            }
        }
        catch
        {
            // Safe fallback on unsupported platforms
        }

        return new ResilienceStatus(priorityElevated, powerThrottlingDisabled);
    }
}
