using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace GuliKitConfigurator.Core.Transport;

public sealed partial class WindowsXInputBackend : IGamepadBackend
{
    public string Name => "win-xinput";
    public bool IsSupported => OperatingSystem.IsWindows();

    private const uint ErrorSuccess = 0;
    private const byte XinputDevTypeGamepad = 0x01;
    private const ushort XinputCapsWireless = 0x0002;
    private const byte BatteryDevTypeGamepad = 0x00;
    private const byte BatteryTypeWired = 0x01;
    private const uint RimTypeHid = 2;
    private const uint RidiDeviceName = 0x20000007;

    private static IntPtr _xinputLib;
    private static readonly object InitLock = new();

    private static unsafe delegate* unmanaged[Stdcall]<uint, XinputState*, uint> _pGetState;
    private static unsafe delegate* unmanaged[Stdcall]<uint, XinputVibration*, uint> _pSetState;
    private static unsafe delegate* unmanaged[Stdcall]<uint, uint, XinputCapabilities*, uint> _pGetCapabilities;
    private static unsafe delegate* unmanaged[Stdcall]<uint, byte, XinputBatteryInformation*, uint> _pGetBatteryInfo;

    [GeneratedRegex(@"(?:VID_([0-9A-Fa-f]{4})&PID_([0-9A-Fa-f]{4})|VID&[0-9A-Fa-f]{4}([0-9A-Fa-f]{4})_PID&([0-9A-Fa-f]{4}))", RegexOptions.CultureInvariant)]
    private static partial Regex VidPidRegex();

    [GeneratedRegex(@"IG_0([0-3])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IgSlotRegex();

    private static unsafe void EnsureLoaded()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("WindowsXInputBackend requires Windows.");

        lock (InitLock)
        {
            if (_xinputLib != IntPtr.Zero)
                return;

            string[] candidates = ["xinput1_4.dll", "xinput1_3.dll", "xinput9_1_0.dll"];
            foreach (var dll in candidates)
            {
                if (NativeLibrary.TryLoad(dll, out var handle))
                {
                    _xinputLib = handle;
                    break;
                }
            }

            if (_xinputLib == IntPtr.Zero)
                throw new DllNotFoundException("Could not load xinput1_4.dll, xinput1_3.dll, or xinput9_1_0.dll.");

            _pGetState = (delegate* unmanaged[Stdcall]<uint, XinputState*, uint>)
                NativeLibrary.GetExport(_xinputLib, "XInputGetState");
            _pSetState = (delegate* unmanaged[Stdcall]<uint, XinputVibration*, uint>)
                NativeLibrary.GetExport(_xinputLib, "XInputSetState");
            _pGetCapabilities = (delegate* unmanaged[Stdcall]<uint, uint, XinputCapabilities*, uint>)
                NativeLibrary.GetExport(_xinputLib, "XInputGetCapabilities");

            if (NativeLibrary.TryGetExport(_xinputLib, "XInputGetBatteryInformation", out var batPtr))
            {
                _pGetBatteryInfo = (delegate* unmanaged[Stdcall]<uint, byte, XinputBatteryInformation*, uint>)batPtr;
            }
        }
    }

    public unsafe IReadOnlyList<GamepadCandidateInfo> EnumerateCandidates(bool includeFiltered = false)
    {
        if (!IsSupported)
            return [];

        EnsureLoaded();

        var slotVidPid = new Dictionary<int, (ushort Vid, ushort Pid, string Path)>();
        var filteredExtras = new List<GamepadCandidateInfo>();
        ScanRawInputHidDevices(slotVidPid, filteredExtras);

        var results = new List<GamepadCandidateInfo>();
        if (includeFiltered)
            results.AddRange(filteredExtras);

        for (uint slot = 0; slot < 4; slot++)
        {
            XinputState state = default;
            var rc = _pGetState(slot, &state);
            if (rc != ErrorSuccess)
                continue;

            XinputCapabilities caps = default;
            var capRc = _pGetCapabilities(slot, 0, &caps);

            ushort? vid = null;
            ushort? pid = null;
            string? path = null;
            if (slotVidPid.TryGetValue((int)slot, out var meta))
            {
                vid = meta.Vid;
                pid = meta.Pid;
                path = meta.Path;
            }

            if (DeviceFilterRules.IsBlockedDevice(vid, pid, out var blockedReason))
            {
                if (includeFiltered)
                {
                    results.Add(new GamepadCandidateInfo(
                        Id: $"xinput:{slot}",
                        DisplayName: $"XInput Slot {slot}",
                        BackendName: Name,
                        VendorId: vid,
                        ProductId: pid,
                        SlotIndex: (int)slot,
                        DevicePath: path,
                        SupportsRumble: false,
                        IsFilteredOut: true,
                        FilterReason: blockedReason));
                }
                continue;
            }

            bool hasButtons = capRc != ErrorSuccess || caps.Gamepad.Buttons != 0;
            bool isGamepad = capRc != ErrorSuccess || caps.Type == XinputDevTypeGamepad;
            // Note: XInputGetCapabilities often reports max motor speed 0xFFFF when supported,
            // though some third-party XInput drivers leave Capabilities.Vibration zero while still honoring XInputSetState.
            bool supportsRumble = capRc != ErrorSuccess ||
                                  caps.Vibration.LeftMotorSpeed > 0 ||
                                  caps.Vibration.RightMotorSpeed > 0 ||
                                  isGamepad;

            if (!hasButtons || !isGamepad)
            {
                if (includeFiltered)
                {
                    results.Add(new GamepadCandidateInfo(
                        Id: $"xinput:{slot}",
                        DisplayName: $"XInput Slot {slot} (non-gamepad)",
                        BackendName: Name,
                        VendorId: vid,
                        ProductId: pid,
                        SlotIndex: (int)slot,
                        DevicePath: path,
                        SupportsRumble: supportsRumble,
                        IsFilteredOut: true,
                        FilterReason: !hasButtons ? "0-button XInput device" : $"Device type 0x{caps.Type:X2} is not a gamepad"));
                }
                continue;
            }

            bool? isWireless = null;
            if (_pGetBatteryInfo != null)
            {
                XinputBatteryInformation bat = default;
                if (_pGetBatteryInfo(slot, BatteryDevTypeGamepad, &bat) == ErrorSuccess)
                    isWireless = bat.BatteryType != BatteryTypeWired;
            }
            if (!isWireless.HasValue && capRc == ErrorSuccess)
                isWireless = (caps.Flags & XinputCapsWireless) != 0;

            var label = vid.HasValue && pid.HasValue
                ? $"XInput Slot {slot} ({vid.Value:X4}:{pid.Value:X4})"
                : $"XInput Slot {slot}";

            results.Add(new GamepadCandidateInfo(
                Id: $"xinput:{slot}",
                DisplayName: label,
                BackendName: Name,
                VendorId: vid,
                ProductId: pid,
                SlotIndex: (int)slot,
                DevicePath: path,
                SupportsRumble: supportsRumble,
                IsWireless: isWireless));
        }

        return results;
    }

    public IGamepadConnection Open(GamepadCandidateInfo candidate)
    {
        EnsureLoaded();
        if (candidate.IsFilteredOut)
            throw new InvalidOperationException($"Refusing to open filtered device {candidate.Id}: {candidate.FilterReason}");
        if (!candidate.SlotIndex.HasValue || candidate.SlotIndex.Value is < 0 or > 3)
            throw new ArgumentException($"Invalid XInput slot on candidate '{candidate.Id}'.", nameof(candidate));

        return new WindowsXInputConnection(candidate, (uint)candidate.SlotIndex.Value);
    }

    private void ScanRawInputHidDevices(
        Dictionary<int, (ushort Vid, ushort Pid, string Path)> slotVidPid,
        List<GamepadCandidateInfo> filteredExtras)
    {
        uint count = 0;
        uint structSize = (uint)Marshal.SizeOf<RawInputDeviceListItem>();
        if (GetRawInputDeviceList(null, ref count, structSize) != 0 || count == 0)
            return;

        var items = new RawInputDeviceListItem[count];
        uint fetched = GetRawInputDeviceList(items, ref count, structSize);
        if (fetched == unchecked((uint)-1))
            return;

        var seenBlocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < fetched; i++)
        {
            if (items[i].Type != RimTypeHid)
                continue;

            var name = GetRawDeviceName(items[i].Device);
            if (string.IsNullOrEmpty(name))
                continue;

            ushort? vid = null;
            ushort? pid = null;
            var m = VidPidRegex().Match(name);
            if (m.Success)
            {
                string vidHex = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[3].Value;
                string pidHex = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[4].Value;
                vid = Convert.ToUInt16(vidHex, 16);
                pid = Convert.ToUInt16(pidHex, 16);
            }

            if (DeviceFilterRules.IsBlockedDevice(vid, pid, out var blockedReason))
            {
                var key = $"{vid:X4}:{pid:X4}";
                if (seenBlocked.Add(key))
                {
                    filteredExtras.Add(new GamepadCandidateInfo(
                        Id: $"hid-blocked:{key}",
                        DisplayName: $"RawInput HID ({key})",
                        BackendName: Name,
                        VendorId: vid,
                        ProductId: pid,
                        SlotIndex: null,
                        DevicePath: name,
                        SupportsRumble: false,
                        IsFilteredOut: true,
                        FilterReason: blockedReason));
                }
                continue;
            }

            var ig = IgSlotRegex().Match(name);
            if (ig.Success && vid.HasValue && pid.HasValue)
            {
                int slot = ig.Groups[1].Value[0] - '0';
                slotVidPid.TryAdd(slot, (vid.Value, pid.Value, name));
            }
        }
    }

    private static unsafe string? GetRawDeviceName(IntPtr hDevice)
    {
        uint chars = 0;
        if (GetRawInputDeviceInfoW(hDevice, RidiDeviceName, IntPtr.Zero, ref chars) != 0 || chars == 0)
            return null;

        char* buf = stackalloc char[(int)chars + 2];
        uint rc = GetRawInputDeviceInfoW(hDevice, RidiDeviceName, (IntPtr)buf, ref chars);
        if (rc == unchecked((uint)-1) || rc == 0)
            return null;

        return new string(buf);
    }

    private sealed unsafe class WindowsXInputConnection(GamepadCandidateInfo info, uint slot) : IGamepadConnection
    {
        private bool _disposed;

        public GamepadCandidateInfo Info => info;

        public (byte LeftTrigger, byte RightTrigger) ReadTriggers()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            XinputState state = default;
            uint rc = _pGetState(slot, &state);
            if (rc != ErrorSuccess)
                throw new IOException($"XInputGetState failed on slot {slot} with Win32 code {rc}.");

            return (state.Gamepad.LeftTrigger, state.Gamepad.RightTrigger);
        }

        public void SetRumble(ushort leftStrong, ushort rightWeak)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var vib = new XinputVibration
            {
                LeftMotorSpeed = leftStrong,
                RightMotorSpeed = rightWeak
            };
            uint rc = _pSetState(slot, &vib);
            if (rc != ErrorSuccess)
                throw new IOException($"XInputSetState failed on slot {slot} with Win32 code {rc}.");
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            var zero = new XinputVibration { LeftMotorSpeed = 0, RightMotorSpeed = 0 };
            _pSetState(slot, &zero);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XinputGamepad
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XinputState
    {
        public uint PacketNumber;
        public XinputGamepad Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XinputVibration
    {
        public ushort LeftMotorSpeed;
        public ushort RightMotorSpeed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XinputCapabilities
    {
        public byte Type;
        public byte SubType;
        public ushort Flags;
        public XinputGamepad Gamepad;
        public XinputVibration Vibration;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XinputBatteryInformation
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDeviceListItem
    {
        public IntPtr Device;
        public uint Type;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList(
        [In, Out] RawInputDeviceListItem[]? pRawInputDeviceList,
        ref uint puiNumDevices,
        uint cbSize);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(
        IntPtr hDevice,
        uint uiCommand,
        IntPtr pData,
        ref uint pcbSize);
}
