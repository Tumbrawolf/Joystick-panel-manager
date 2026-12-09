using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static ClaudFlight.Core.XKeys.XKeysUsb;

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
    // USB control request types: vendor request, recipient "other", host-to-pad or pad-to-host.
    private const byte VendorToPad = 0x42;
    private const byte VendorFromPad = 0xC2;

    // The requests ClaudFlight uses. 04 (settings) and 09 (protect mode)
    // are deliberately missing: Connection.Send refuses anything not listed here.
    private const byte RequestSelectLayer = 0x02;   // data: 02 = layer 1, 03 = layer 2
    private const byte RequestReadSettings = 0x03;  // the pad's 7-byte settings block
    private const byte RequestReadKey = 0x05;       // value = key id
    private const byte RequestWriteKey = 0x06;      // data = the key's bytes
    private const byte RequestClear = 0x08;         // P.I.'s "Reset keyboard", data: 08

    private const byte Layer1 = 0x02;
    private const byte Layer2 = 0x03;
    private const byte ClearAllKeys = 0x08;

    private const int SettingsLength = 7;
    private const ushort MaxKeyLength = 0x800;

    /// <summary>How long the pad takes to wipe its memory after a clear.</summary>
    private const int ClearSettleMs = 2000;

    /// <summary>Pause between key writes, so the pad has stored one before the next arrives.</summary>
    private const int KeyWriteGapMs = 50;

    /// <summary>Pause after picking a layer, and before reading back after a write.</summary>
    private const int LayerSettleMs = 30;
    private const int VerifySettleMs = 100;

    private const uint TransferTimeoutMs = 3000;

    public static XKeysPadState GetState()
    {
        var paths = ClaudFlight.Core.StreamDock.HidNative.EnumerateInterfacePaths(UsbDeviceInterface);
        if (paths.Any(p => p.Contains(ProgrammingId, StringComparison.OrdinalIgnoreCase))) return XKeysPadState.ProgrammingMode;
        if (paths.Any(p => p.Contains(KeyboardId, StringComparison.OrdinalIgnoreCase))) return XKeysPadState.KeyboardMode;
        return XKeysPadState.NotConnected;
    }

    /// <summary>The pad's settings block and its keys on each layer ([id, ...], empty for a blank key).</summary>
    public static (byte[] General, Dictionary<int, byte[]> Layer1, Dictionary<int, byte[]> Layer2) Read()
    {
        using var pad = Connection.Open();
        return (pad.ReadGeneral(), pad.ReadKeys(1), pad.ReadKeys(2));
    }

    /// <summary>Replaces every key on the pad with the given ones for each layer (from
    /// XKeysLayout.Encode; empty ones are left blank), then reads them all back to check. First
    /// saves what the pad had in backupDirectory, and returns that file's path.</summary>
    public static string Write(IReadOnlyList<byte[]> layer1, IReadOnlyList<byte[]> layer2, string backupDirectory, Action<string> progress)
    {
        foreach (var key in layer1.Concat(layer2).Where(k => k.Length > 0))
        {
            if (!XKeysLayout.KeyIds.Contains(key[0]) || !XKeysLayout.IsLayerKeyData(key) && (key.Length < 5 || key.Length != 5 + ((key[2] << 8) | key[3]) + key[4]))
                throw new ArgumentException("Bad key data.");
        }

        using var pad = Connection.Open();
        progress("Reading what's on the pad...");
        var general = pad.ReadGeneral();
        var before1 = pad.ReadKeys(1);
        var before2 = pad.ReadKeys(2);
        Directory.CreateDirectory(backupDirectory);
        var backup = Path.Combine(backupDirectory, $"X-keys {DateTime.Now:yyyy-MM-dd HHmmss}.txt");
        File.WriteAllText(backup, XKeysLayout.FormatBackup(general, before1, before2));

        progress("Clearing the pad...");
        pad.Send(RequestClear, [ClearAllKeys]);
        Thread.Sleep(ClearSettleMs);
        if (!pad.ReadGeneral().SequenceEqual(general))
            throw new XKeysException("The pad's settings changed when it was cleared, so ClaudFlight stopped before writing keys. Its keys are blank now - your old ones are saved in " + backup);

        var toWrite = new[] { layer1, layer2 }.Select(keys => keys.Where(k => k.Length > 0).ToList()).ToArray();
        var total = toWrite.Sum(keys => keys.Count);
        var written = 0;
        for (var layer = 1; layer <= 2; layer++)
        {
            pad.SelectLayer(layer);
            foreach (var key in toWrite[layer - 1])
            {
                progress($"Writing key {XKeysLayout.Label(key[0])}{(layer == 2 ? " (layer 2)" : "")} ({++written} of {total})...");
                pad.Send(RequestWriteKey, key);
                Thread.Sleep(KeyWriteGapMs);
            }
        }

        progress("Checking...");
        Thread.Sleep(VerifySettleMs);
        var wrong = new List<string>();
        for (var layer = 1; layer <= 2; layer++)
        {
            var after = pad.ReadKeys(layer);
            wrong.AddRange(toWrite[layer - 1]
                .Where(k => !XKeysLayout.IsLayerKeyData(k) && (!after.TryGetValue(k[0], out var got) || !XKeysLayout.ReadsBackAs(k, got)))
                .Select(k => XKeysLayout.Label(k[0]) + (layer == 2 ? " (layer 2)" : "")));
        }
        if (wrong.Count > 0)
            throw new XKeysException($"These keys didn't read back the way they were written: {string.Join(", ", wrong)}. "
                + $"The pad may be out of memory - try shorter sequences. Your old keys are saved in {backup}");
        return backup;
    }

    private sealed class Connection : IDisposable
    {
        private readonly SafeFileHandle _file;
        private readonly IntPtr _usb;

        private Connection(SafeFileHandle file, IntPtr usb) { _file = file; _usb = usb; }

        public static Connection Open()
        {
            var path = FindPath(ProgrammingId)
                ?? throw new XKeysException(GetState() == XKeysPadState.KeyboardMode
                    ? "The X-keys is in keyboard mode. Flip its switch up (the red light comes on) to program it."
                    : "No X-keys found. Plug it in and flip its switch up (the red light comes on).");
            if (!TryOpen(path, out var file, out var usb, out var error))
                throw new XKeysException($"Couldn't open the X-keys ({new Win32Exception(error).Message}). Close any other program using it and try again. " + WinUsbHelp);
            var timeout = TransferTimeoutMs;
            WinUsb_SetPipePolicy(usb, 0x00, PipeTransferTimeout, sizeof(uint), ref timeout);
            return new Connection(file, usb);
        }

        public byte[] ReadGeneral() =>
            Receive(RequestReadSettings, 0, SettingsLength) is { Length: SettingsLength } general
                ? general
                : throw new XKeysException("The X-keys didn't answer. Check it's plugged in with its switch up.");

        public Dictionary<int, byte[]> ReadKeys(int layer)
        {
            SelectLayer(layer);
            var keys = new Dictionary<int, byte[]>();
            foreach (var id in XKeysLayout.KeyIds)
            {
                var data = Receive(RequestReadKey, (ushort)id, MaxKeyLength);
                if (data.Length >= 5)
                {
                    var length = 5 + ((data[2] << 8) | data[3]) + data[4];
                    data = data.AsSpan(0, Math.Min(length, data.Length)).ToArray();
                }
                keys[id] = data;
            }
            return keys;
        }

        /// <summary>Points the key reads and writes that follow at layer 1 or 2.</summary>
        public void SelectLayer(int layer)
        {
            Send(RequestSelectLayer, [layer == 2 ? Layer2 : Layer1]);
            Thread.Sleep(LayerSettleMs);
        }

        public void Send(byte request, byte[] data)
        {
            if (request is not (RequestSelectLayer or RequestWriteKey or RequestClear)) throw new InvalidOperationException($"Request {request:X2} isn't one ClaudFlight sends.");
            var setup = new SetupPacket { RequestType = VendorToPad, Request = request, Length = (ushort)data.Length };
            if (!WinUsb_ControlTransfer(_usb, setup, data, data.Length, out _, IntPtr.Zero))
                throw new XKeysException($"The X-keys didn't take the update ({new Win32Exception(Marshal.GetLastWin32Error()).Message}). Check it's plugged in with its switch up.");
        }

        private byte[] Receive(byte request, ushort value, ushort length)
        {
            if (request is not (RequestReadSettings or RequestReadKey)) throw new InvalidOperationException($"Request {request:X2} isn't one ClaudFlight sends.");
            var setup = new SetupPacket { RequestType = VendorFromPad, Request = request, Value = value, Length = length };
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

    private const string WinUsbHelp =
        "Programming mode needs Windows' WinUSB driver: with the switch up, open Device Manager, right-click the X-keys, "
        + "choose Update driver > Browse my computer > Let me pick > Universal Serial Bus devices > WinUsb Device.";
}
