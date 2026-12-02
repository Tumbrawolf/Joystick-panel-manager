using System.ComponentModel;
using System.Runtime.InteropServices;
using ClaudFlight.Core.StreamDock;
using Microsoft.Win32.SafeHandles;

namespace ClaudFlight.Core.XKeys;

public enum XKeysPadState
{
    NotConnected,

    /// <summary>Switch down: the pad is a keyboard and plays back what's stored on it.</summary>
    KeyboardMode,

    /// <summary>Switch up (red light): the pad takes programming requests.</summary>
    ProgrammingMode,
}

public sealed class XKeysException(string message) : Exception(message);

/// <summary>Reads and writes the keys stored on an original P.I. Engineering USB X-keys (vendor
/// 05F3; product 0232 while its switch is up for programming, 0273 as a keyboard). P.I.'s software
/// for it only runs on Windows XP, through a driver that passes vendor control requests straight
/// to the pad; this sends the same requests through Windows' WinUSB driver, which has to be
/// installed for the pad's programming mode (Device Manager: update driver, WinUsb Device).
///
/// Only the requests P.I.'s Macro Recorder uses for reading and writing keys are sent: read the
/// settings (03) and a key (05); select a layer (02), clear the keys (08, P.I.'s "Reset keyboard")
/// and write a key (06). The settings and protect-mode requests (04, 09) are never sent.</summary>
public static class XKeysProgrammer
{
    private const string ProgrammingId = "vid_05f3&pid_0232";
    private const string KeyboardId = "vid_05f3&pid_0273";

    /// <summary>GUID_DEVINTERFACE_USB_DEVICE: every USB device has one, whatever its driver.</summary>
    private static readonly Guid UsbDeviceInterface = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");

    public static XKeysPadState GetState()
    {
        var paths = HidNative.EnumerateInterfacePaths(UsbDeviceInterface);
        if (paths.Any(p => p.Contains(ProgrammingId, StringComparison.OrdinalIgnoreCase))) return XKeysPadState.ProgrammingMode;
        if (paths.Any(p => p.Contains(KeyboardId, StringComparison.OrdinalIgnoreCase))) return XKeysPadState.KeyboardMode;
        return XKeysPadState.NotConnected;
    }

    /// <summary>The pad's settings block and its layer-1 keys ([id, ...], empty for a blank key).</summary>
    public static (byte[] General, Dictionary<int, byte[]> Keys) Read()
    {
        using var pad = Connection.Open();
        return (pad.ReadGeneral(), pad.ReadKeys());
    }

    /// <summary>Replaces every key on the pad with the given ones (from XKeysLayout.Encode; empty
    /// ones are left blank), then reads them all back to check. First saves what the pad had in
    /// backupDirectory, and returns that file's path.</summary>
    public static string Write(IReadOnlyList<byte[]> keys, string backupDirectory, Action<string> progress)
    {
        foreach (var key in keys.Where(k => k.Length > 0))
            if (key.Length < 5 || !XKeysLayout.KeyIds.Contains(key[0]) || key.Length != 5 + ((key[2] << 8) | key[3]) + key[4])
                throw new ArgumentException("Bad key data.", nameof(keys));

        using var pad = Connection.Open();
        progress("Reading what's on the pad...");
        var general = pad.ReadGeneral();
        var before = pad.ReadKeys();
        Directory.CreateDirectory(backupDirectory);
        var backup = Path.Combine(backupDirectory, $"X-keys {DateTime.Now:yyyy-MM-dd HHmmss}.txt");
        File.WriteAllText(backup, XKeysLayout.FormatBackup(general, before));

        progress("Clearing the pad...");
        pad.Send(0x08, [0x08]);
        Thread.Sleep(2000);
        if (!pad.ReadGeneral().SequenceEqual(general))
            throw new XKeysException("The pad's settings changed when it was cleared, so ClaudFlight stopped before writing keys. Its keys are blank now - your old ones are saved in " + backup);

        pad.SelectLayer1();
        var toWrite = keys.Where(k => k.Length > 0).ToList();
        for (var i = 0; i < toWrite.Count; i++)
        {
            progress($"Writing key {XKeysLayout.Label(toWrite[i][0])} ({i + 1} of {toWrite.Count})...");
            pad.Send(0x06, toWrite[i]);
            Thread.Sleep(50);
        }

        progress("Checking...");
        Thread.Sleep(100);
        var after = pad.ReadKeys();
        var wrong = toWrite.Where(k => !after.TryGetValue(k[0], out var got) || !got.SequenceEqual(k)).Select(k => XKeysLayout.Label(k[0])).ToList();
        if (wrong.Count > 0)
            throw new XKeysException($"These keys didn't read back the way they were written: {string.Join(", ", wrong)}. The pad may be out of memory - try shorter sequences. Your old keys are saved in {backup}");
        return backup;
    }

    private sealed class Connection : IDisposable
    {
        private readonly SafeFileHandle _file;
        private readonly IntPtr _usb;

        private Connection(SafeFileHandle file, IntPtr usb) { _file = file; _usb = usb; }

        public static Connection Open()
        {
            var path = HidNative.EnumerateInterfacePaths(UsbDeviceInterface).FirstOrDefault(p => p.Contains(ProgrammingId, StringComparison.OrdinalIgnoreCase))
                ?? throw new XKeysException(GetState() == XKeysPadState.KeyboardMode
                    ? "The X-keys is in keyboard mode. Flip its switch up (the red light comes on) to program it."
                    : "No X-keys found. Plug it in and flip its switch up (the red light comes on).");
            var file = CreateFileW(path, GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero);
            if (file.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                file.Dispose();
                throw new XKeysException($"Couldn't open the X-keys ({new Win32Exception(error).Message}). Close any other program using it and try again. " + WinUsbHelp);
            }
            if (!WinUsb_Initialize(file, out var usb))
            {
                file.Dispose();
                throw new XKeysException("Couldn't talk to the X-keys. " + WinUsbHelp);
            }
            uint timeout = 3000;
            WinUsb_SetPipePolicy(usb, 0x00, PipeTransferTimeout, sizeof(uint), ref timeout);
            return new Connection(file, usb);
        }

        public byte[] ReadGeneral() => Receive(0x03, 0, 7) is { Length: 7 } general ? general : throw new XKeysException("The X-keys didn't answer. Check it's plugged in with its switch up.");

        public Dictionary<int, byte[]> ReadKeys()
        {
            SelectLayer1();
            var keys = new Dictionary<int, byte[]>();
            foreach (var id in XKeysLayout.KeyIds)
            {
                var data = Receive(0x05, (ushort)id, 0x800);
                if (data.Length >= 5)
                {
                    var length = 5 + ((data[2] << 8) | data[3]) + data[4];
                    data = data.AsSpan(0, Math.Min(length, data.Length)).ToArray();
                }
                keys[id] = data;
            }
            return keys;
        }

        public void SelectLayer1()
        {
            Send(0x02, [0x02]);
            Thread.Sleep(30);
        }

        public void Send(byte request, byte[] data)
        {
            if (request is not (0x02 or 0x06 or 0x08)) throw new InvalidOperationException($"Request {request:X2} isn't one ClaudFlight sends.");
            var setup = new SetupPacket { RequestType = 0x42, Request = request, Length = (ushort)data.Length };
            if (!WinUsb_ControlTransfer(_usb, setup, data, data.Length, out _, IntPtr.Zero))
                throw new XKeysException($"The X-keys didn't take the update ({new Win32Exception(Marshal.GetLastWin32Error()).Message}). Check it's plugged in with its switch up.");
        }

        private byte[] Receive(byte request, ushort value, ushort length)
        {
            var setup = new SetupPacket { RequestType = 0xC2, Request = request, Value = value, Length = length };
            var buffer = new byte[length];
            if (!WinUsb_ControlTransfer(_usb, setup, buffer, length, out var got, IntPtr.Zero))
                throw new XKeysException($"Couldn't read the X-keys ({new Win32Exception(Marshal.GetLastWin32Error()).Message}). Check it's plugged in with its switch up.");
            return buffer.AsSpan(0, got).ToArray();
        }

        public void Dispose()
        {
            WinUsb_Free(_usb);
            _file.Dispose();
        }
    }

    private const string WinUsbHelp = "Programming mode needs Windows' WinUSB driver: with the switch up, open Device Manager, right-click the X-keys, choose Update driver > Browse my computer > Let me pick > Universal Serial Bus devices > WinUsb Device.";

    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 1;
    private const uint FileShareWrite = 2;
    private const uint OpenExisting = 3;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint PipeTransferTimeout = 0x03;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct SetupPacket
    {
        public byte RequestType;
        public byte Request;
        public ushort Value;
        public ushort Index;
        public ushort Length;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Initialize(SafeFileHandle device, out IntPtr usb);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Free(IntPtr usb);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_SetPipePolicy(IntPtr usb, byte pipe, uint policy, uint length, ref uint value);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ControlTransfer(IntPtr usb, SetupPacket setup, byte[] buffer, int length, out int transferred, IntPtr overlapped);
}
