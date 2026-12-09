using System.Runtime.InteropServices;
using ClaudFlight.Core.StreamDock;
using Microsoft.Win32.SafeHandles;

namespace ClaudFlight.Core.XKeys;

/// <summary>Windows' WinUSB calls the X-keys programmer uses, and the pad's USB ids: product 0232
/// while its switch is up for programming, 0273 as a keyboard.</summary>
internal static class XKeysUsb
{
    public const string ProgrammingId = "vid_05f3&pid_0232";
    public const string KeyboardId = "vid_05f3&pid_0273";

    /// <summary>GUID_DEVINTERFACE_USB_DEVICE: every USB device has one, whatever its driver.</summary>
    public static readonly Guid UsbDeviceInterface = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");

    /// <summary>The USB device path of the pad in the given mode (ProgrammingId or KeyboardId), or null.</summary>
    public static string? FindPath(string id) =>
        HidNative.EnumerateInterfacePaths(UsbDeviceInterface).FirstOrDefault(p => p.Contains(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Opens a device path through WinUSB. False (with the Win32 error) if the device
    /// can't be opened or isn't using the WinUSB driver.</summary>
    public static bool TryOpen(string path, out SafeFileHandle file, out IntPtr usb, out int error)
    {
        usb = IntPtr.Zero;
        file = CreateFileW(path, GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero);
        if (file.IsInvalid)
        {
            error = Marshal.GetLastWin32Error();
            file.Dispose();
            return false;
        }
        if (!WinUsb_Initialize(file, out usb))
        {
            error = Marshal.GetLastWin32Error();
            file.Dispose();
            return false;
        }
        error = 0;
        return true;
    }

    public const uint PipeTransferTimeout = 0x03;

    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 1;
    private const uint FileShareWrite = 2;
    private const uint OpenExisting = 3;
    private const uint FileFlagOverlapped = 0x40000000;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct SetupPacket
    {
        public byte RequestType;
        public byte Request;
        public ushort Value;
        public ushort Index;
        public ushort Length;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Initialize(SafeFileHandle device, out IntPtr usb);

    [DllImport("winusb.dll", SetLastError = true)]
    public static extern bool WinUsb_Free(IntPtr usb);

    [DllImport("winusb.dll", SetLastError = true)]
    public static extern bool WinUsb_SetPipePolicy(IntPtr usb, byte pipe, uint policy, uint length, ref uint value);

    [DllImport("winusb.dll", SetLastError = true)]
    public static extern bool WinUsb_ControlTransfer(IntPtr usb, SetupPacket setup, byte[] buffer, int length, out int transferred, IntPtr overlapped);
}
