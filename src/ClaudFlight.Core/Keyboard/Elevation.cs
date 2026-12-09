using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ClaudFlight.Core.Keyboard;

/// <summary>Whether a program runs as administrator ("elevated"), compared with ClaudFlight.</summary>
internal static class Elevation
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenElevationClass = 20;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass, out int elevated, int length, out int returned);

    private static readonly bool? SelfElevated = IsElevated(Environment.ProcessId);

    /// <summary>True if the process runs as administrator and ClaudFlight doesn't. A process
    /// ClaudFlight isn't even allowed to look at (some anti-cheat protected games) counts as not.</summary>
    public static bool IsAboveUs(uint processId) => SelfElevated == false && IsElevated(processId) == true;

    private static bool? IsElevated(int processId) => IsElevated((uint)processId);

    private static bool? IsElevated(uint processId)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process.IsInvalid) return null;
        if (!OpenProcessToken(process, TokenQuery, out var token)) return null;
        using (token)
            return GetTokenInformation(token, TokenElevationClass, out var elevated, sizeof(int), out _) ? elevated != 0 : null;
    }

    public static string? ProcessName(uint processId)
    {
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
