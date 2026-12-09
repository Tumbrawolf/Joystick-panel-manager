using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ClaudFlight.Core.VJoy;

public enum VJoyDeviceStatus
{
    Owned = 0,
    Free = 1,
    Busy = 2,
    Missing = 3,
    Unknown = 4,
}

/// <summary>Raw P/Invoke bindings to vJoyInterface.dll (vJoy SDK). Requires the vJoy driver
/// (https://github.com/BrunnerInnovation/vJoy/releases) to be installed; otherwise every call throws
/// DllNotFoundException, which callers should treat as "vJoy not available".</summary>
internal static class VJoyNative
{
    private const string Dll = "vJoyInterface";

    // vJoy's installer (2.2 and later) leaves vJoyInterface.dll in its own folder, such as
    // C:\Program Files\vJoy\x64, which isn't on Windows' DLL search path, and records that folder
    // in its uninstall entry.
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{8E31F76F-74C3-47F1-9550-E041EEDC5FBB}_is1";

    private static int _resolverSet;

    /// <summary>Lets the calls below find vJoyInterface.dll in vJoy's install folder. Call before
    /// the first vJoy call; later calls do nothing.</summary>
    public static void UseInstalledDll()
    {
        if (Interlocked.Exchange(ref _resolverSet, 1) != 0) return;
        NativeLibrary.SetDllImportResolver(typeof(VJoyNative).Assembly, Resolve);
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name != Dll) return IntPtr.Zero;
        // The usual places first (next to the app, System32, PATH), then vJoy's own folder.
        if (NativeLibrary.TryLoad(name, assembly, searchPath, out var handle)) return handle;
        foreach (var folder in InstallFolders())
        {
            var path = Path.Combine(folder, Dll + ".dll");
            if (Path.IsPathFullyQualified(path) && File.Exists(path) && NativeLibrary.TryLoad(path, out handle)) return handle;
        }
        return IntPtr.Zero;
    }

    /// <summary>A program from vJoy's install folder (e.g. vJoyConfig.exe), or null if it isn't there.</summary>
    public static string? FindTool(string fileName)
    {
        foreach (var folder in InstallFolders())
        {
            var path = Path.Combine(folder, fileName);
            if (Path.IsPathFullyQualified(path) && File.Exists(path)) return path;
        }
        return null;
    }

    private static IEnumerable<string> InstallFolders()
    {
        var bits = Environment.Is64BitProcess ? "x64" : "x86";
        string? listed = null, installed = null;
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey(UninstallKey);
            listed = key?.GetValue(Environment.Is64BitProcess ? "DllX64Location" : "DllX86Location") as string;
            installed = key?.GetValue("InstallLocation") as string;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }

        if (!string.IsNullOrWhiteSpace(listed)) yield return listed;
        if (!string.IsNullOrWhiteSpace(installed)) yield return Path.Combine(installed, bits);
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "vJoy", bits);
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool vJoyEnabled();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern short GetvJoyVersion();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool DriverMatch(ref ushort dllVersion, ref ushort drvVersion);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool AcquireVJD(uint rID);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void RelinquishVJD(uint rID);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int GetVJDStatus(uint rID);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool ResetVJD(uint rID);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool SetAxis(int value, uint rID, uint axis);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool SetBtn([MarshalAs(UnmanagedType.Bool)] bool value, uint rID, byte nBtn);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool SetDiscPov(int value, uint rID, byte nPov);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int GetVJDButtonNumber(uint rID);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int GetVJDDiscPovNumber(uint rID);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool GetVJDAxisExist(uint rID, uint axis);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int GetVJDContPovNumber(uint rID);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool IsDeviceFfb(uint rID);
}
