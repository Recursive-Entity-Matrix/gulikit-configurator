using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace GuliKitConfigurator.Core.Transport;

public sealed class LinuxEvdevBackend : IGamepadBackend
{
    public string Name => "linux-evdev";
    public bool IsSupported => OperatingSystem.IsLinux();

    private const int ORDWR = 0x0002;
    private const int ONonBlock = 0x0800;
    private const int AccessReadWrite = 0x0004 | 0x0002; // R_OK | W_OK

    private const ushort BusUsb = 0x03;
    private const ushort BusBluetooth = 0x05;
    private const ushort BusVirtual = 0x06;

    private const ushort EvKey = 0x01;
    private const ushort EvAbs = 0x03;
    private const ushort EvFf = 0x15;

    public const int AbsZ = 0x02;
    public const int AbsRz = 0x05;
    public const int AbsGas = 0x09;
    public const int AbsBrake = 0x0A;
    public const int AbsHat2X = 0x16;
    public const int AbsHat2Y = 0x17;

    public const int BtnJoystickTrigger = 0x120; // BTN_JOYSTICK / BTN_TRIGGER
    public const int BtnGamepadSouth = 0x130;    // BTN_GAMEPAD / BTN_SOUTH / BTN_A
    public const ushort FfRumble = 0x50;

    private static ulong IoC(uint dir, uint type, uint nr, uint size) =>
        ((ulong)dir << 30) | ((ulong)size << 16) | ((ulong)type << 8) | nr;

    private static readonly ulong EviocGId = IoC(2, 'E', 0x02, 8);
    private static readonly ulong EviocGName256 = IoC(2, 'E', 0x06, 256);
    private static readonly ulong EviocSFf64 = IoC(1, 'E', 0x80, 48);
    private static readonly ulong EviocRmFf = IoC(1, 'E', 0x81, 4);

    private static ulong EviocGBit(uint ev, uint len) => IoC(2, 'E', 0x20 + ev, len);
    private static ulong EviocGAbs(uint axis) => IoC(2, 'E', 0x40 + axis, 24);
    private static ulong EviocSAbs(uint axis) => IoC(1, 'E', 0xC0 + axis, 24);

    /// <summary>
    /// Selects the Left Trigger (LT) and Right Trigger (RT) evdev axis codes using SDL3's Linux priority rules:
    /// 1. Linux Gamepad Specification: LT = ABS_HAT2Y (0x17), RT = ABS_HAT2X (0x16)
    /// 2. Bluetooth HID / Android (e.g. hid-microsoft 045E:02E0): LT = ABS_BRAKE (0x0A), RT = ABS_GAS (0x09)
    ///    (Must take precedence over ABS_Z/ABS_RZ because Bluetooth Xbox HID maps the right thumbstick to ABS_Z/ABS_RZ!)
    /// 3. USB XInput / xpad / xpadneo: LT = ABS_Z (0x02), RT = ABS_RZ (0x05)
    /// </summary>
    public static (uint LtAxis, uint RtAxis)? TrySelectTriggerAxes(ReadOnlySpan<byte> absBits)
    {
        uint? lt = TestBit(absBits, AbsHat2Y) ? (uint)AbsHat2Y
                 : TestBit(absBits, AbsBrake) ? (uint)AbsBrake
                 : TestBit(absBits, AbsZ)     ? (uint)AbsZ
                 : null;

        uint? rt = TestBit(absBits, AbsHat2X) ? (uint)AbsHat2X
                 : TestBit(absBits, AbsGas)   ? (uint)AbsGas
                 : TestBit(absBits, AbsRz)    ? (uint)AbsRz
                 : null;

        return (lt.HasValue && rt.HasValue) ? (lt.Value, rt.Value) : null;
    }

    /// <summary>
    /// Parses a Linux sysfs /sys/class/input/eventX/device/capabilities/* hex word list (printed MSW-first)
    /// into a little-endian byte bitmap matching EVIOCGBIT.
    /// </summary>
    public static void ParseSysfsCapabilityBitmap(string sysfsText, Span<byte> dest, int bitsPerWord = 64)
    {
        dest.Clear();
        if (string.IsNullOrWhiteSpace(sysfsText))
            return;

        var parts = sysfsText.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int bytesPerWord = bitsPerWord / 8;

        for (int i = 0; i < parts.Length; i++)
        {
            // Rightmost token is word 0 (least significant bits 0..bitsPerWord-1)
            string token = parts[parts.Length - 1 - i];
            if (!ulong.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong word))
                continue;

            int baseByte = i * bytesPerWord;
            for (int b = 0; b < bytesPerWord && baseByte + b < dest.Length; b++)
            {
                dest[baseByte + b] = (byte)((word >> (b * 8)) & 0xFF);
            }
        }
    }

    public unsafe IReadOnlyList<GamepadCandidateInfo> EnumerateCandidates(bool includeFiltered = false)
    {
        if (!IsSupported || !Directory.Exists("/dev/input"))
            return [];

        var eventFiles = Directory.GetFiles("/dev/input", "event*")
            .OrderBy(ExtractEventNumber)
            .ToArray();

        var list = new List<(ushort BusType, GamepadCandidateInfo Info)>();
        int bitsPerWord = Environment.Is64BitOperatingSystem ? 64 : 32;

        foreach (var path in eventFiles)
        {
            string fileName = Path.GetFileName(path);
            int slot = ExtractEventNumber(path);

            // Check R/W permission via access() first without opening the device node!
            // Opening & closing /dev/input/eventX triggers xpad_open -> usb_control_msg_recv -> xpad_close -> usb_kill_urb,
            // which puts wired GuliKit endpoints to sleep on stock Linux xpad.
            if (AccessFile(path, AccessReadWrite) != 0)
            {
                if (includeFiltered)
                {
                    int err = Marshal.GetLastPInvokeError();
                    list.Add((ushort.MaxValue, new GamepadCandidateInfo(
                        Id: $"evdev:{fileName}",
                        DisplayName: path,
                        BackendName: Name,
                        VendorId: null,
                        ProductId: null,
                        SlotIndex: slot,
                        DevicePath: path,
                        SupportsRumble: false,
                        IsFilteredOut: true,
                        FilterReason: err == 13
                            ? "Permission denied (EACCES) opening /dev/input node for read/write rumble"
                            : $"access() errno {err}")));
                }
                continue;
            }

            if (TryInspectViaSysfs(path, fileName, slot, bitsPerWord, includeFiltered, out var sysfsEntry))
            {
                if (sysfsEntry.HasValue)
                    list.Add(sysfsEntry.Value);
                continue;
            }

            // Fallback to ioctl inspection only if /sys/class/input is unavailable (e.g. chroot/container without sysfs)
            var ioctlEntry = InspectViaIoctl(path, fileName, slot, includeFiltered);
            if (ioctlEntry.HasValue)
                list.Add(ioctlEntry.Value);
        }

        // Probe physical USB/Bluetooth hardware ahead of any virtual uinput devices.
        return list
            .OrderBy(entry => entry.Info.IsFilteredOut ? 1 : 0)
            .ThenBy(entry => entry.BusType == BusVirtual ? 1 : 0)
            .ThenBy(entry => entry.Info.SlotIndex ?? int.MaxValue)
            .Select(entry => entry.Info)
            .ToList();
    }

    private bool TryInspectViaSysfs(
        string devPath,
        string fileName,
        int slot,
        int bitsPerWord,
        bool includeFiltered,
        out (ushort BusType, GamepadCandidateInfo Info)? result)
    {
        result = null;
        string sysDir = Path.Combine("/sys/class/input", fileName, "device");
        string idDir = Path.Combine(sysDir, "id");
        string capDir = Path.Combine(sysDir, "capabilities");

        if (!Directory.Exists(idDir) || !Directory.Exists(capDir))
            return false;

        if (!TryReadSysfsHexU16(Path.Combine(idDir, "bustype"), out ushort busType) ||
            !TryReadSysfsHexU16(Path.Combine(idDir, "vendor"), out ushort vendor) ||
            !TryReadSysfsHexU16(Path.Combine(idDir, "product"), out ushort product))
        {
            return false;
        }

        string devName = TryReadSysfsLine(Path.Combine(sysDir, "name")) ?? fileName;

        if (DeviceFilterRules.IsBlockedDevice(vendor, product, out var blockedReason))
        {
            if (includeFiltered)
            {
                result = (busType, new GamepadCandidateInfo(
                    Id: $"evdev:{fileName}",
                    DisplayName: $"{devName} ({devPath})",
                    BackendName: Name,
                    VendorId: vendor,
                    ProductId: product,
                    SlotIndex: slot,
                    DevicePath: devPath,
                    SupportsRumble: false,
                    IsFilteredOut: true,
                    FilterReason: blockedReason));
            }
            return true;
        }

        Span<byte> evSpan = stackalloc byte[8];
        Span<byte> absSpan = stackalloc byte[16];
        Span<byte> keySpan = stackalloc byte[96];
        Span<byte> ffSpan = stackalloc byte[16];

        ParseSysfsCapabilityBitmap(TryReadSysfsLine(Path.Combine(capDir, "ev")) ?? "", evSpan, bitsPerWord);
        bool hasAbs = TestBit(evSpan, EvAbs);
        bool hasKey = TestBit(evSpan, EvKey);
        bool hasFf = TestBit(evSpan, EvFf);

        if (hasAbs) ParseSysfsCapabilityBitmap(TryReadSysfsLine(Path.Combine(capDir, "abs")) ?? "", absSpan, bitsPerWord);
        if (hasKey) ParseSysfsCapabilityBitmap(TryReadSysfsLine(Path.Combine(capDir, "key")) ?? "", keySpan, bitsPerWord);
        if (hasFf) ParseSysfsCapabilityBitmap(TryReadSysfsLine(Path.Combine(capDir, "ff")) ?? "", ffSpan, bitsPerWord);

        bool hasGamepadButton = hasKey &&
                                (TestBit(keySpan, BtnGamepadSouth) || TestBit(keySpan, BtnJoystickTrigger));
        bool hasTriggers = hasAbs && TrySelectTriggerAxes(absSpan).HasValue;
        bool hasRumble = hasFf && TestBit(ffSpan, FfRumble);

        if (!hasGamepadButton || !hasTriggers || !hasRumble)
        {
            if (includeFiltered && (hasGamepadButton || hasTriggers))
            {
                result = (busType, new GamepadCandidateInfo(
                    Id: $"evdev:{fileName}",
                    DisplayName: $"{devName} ({devPath})",
                    BackendName: Name,
                    VendorId: vendor,
                    ProductId: product,
                    SlotIndex: slot,
                    DevicePath: devPath,
                    SupportsRumble: hasRumble,
                    IsFilteredOut: true,
                    FilterReason: $"Missing required capabilities (buttons={hasGamepadButton}, triggers={hasTriggers}, rumble={hasRumble})"));
            }
            return true;
        }

        bool isUsb24GDongle = busType == BusUsb && IsWirelessUsbDongleInSysfs(sysDir);
        bool? isWireless = busType == BusBluetooth || isUsb24GDongle
            ? true
            : (busType == BusUsb ? false : null);

        string suffix = isUsb24GDongle ? " [2.4G Dongle]" : "";
        result = (busType, new GamepadCandidateInfo(
            Id: $"evdev:{fileName}",
            DisplayName: $"{devName}{suffix} ({devPath}, {vendor:X4}:{product:X4})",
            BackendName: Name,
            VendorId: vendor,
            ProductId: product,
            SlotIndex: slot,
            DevicePath: devPath,
            SupportsRumble: true,
            IsWireless: isWireless));
        return true;
    }

    private static bool IsWirelessUsbDongleInSysfs(string sysDeviceLink)
    {
        try
        {
            var resolved = Directory.ResolveLinkTarget(sysDeviceLink, returnFinalTarget: true) as DirectoryInfo;
            var dir = resolved ?? new DirectoryInfo(sysDeviceLink);

            for (int depth = 0; depth < 5 && dir is not null; depth++, dir = dir.Parent)
            {
                string? mfg = TryReadSysfsLine(Path.Combine(dir.FullName, "manufacturer"));
                string? prod = TryReadSysfsLine(Path.Combine(dir.FullName, "product"));
                if (mfg is not null && mfg.Contains("Barrot", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (prod is not null &&
                    (prod.Contains("Hyperlink", StringComparison.OrdinalIgnoreCase) ||
                     prod.Contains("2.4G", StringComparison.OrdinalIgnoreCase) ||
                     prod.Contains("Receiver", StringComparison.OrdinalIgnoreCase) ||
                     prod.Contains("Dongle", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Ignore sysfs symlink resolution errors
        }

        return false;
    }

    private static string? TryReadSysfsLine(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryReadSysfsHexU16(string path, out ushort value)
    {
        value = 0;
        var text = TryReadSysfsLine(path);
        return text is not null &&
               ushort.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    private unsafe (ushort BusType, GamepadCandidateInfo Info)? InspectViaIoctl(
        string path,
        string fileName,
        int slot,
        bool includeFiltered)
    {
        int fd = OpenFile(path, ORDWR | ONonBlock);
        if (fd < 0)
            return null;

        byte* nameBuf = stackalloc byte[256];
        byte* evBits = stackalloc byte[8];
        byte* absBits = stackalloc byte[16];
        byte* keyBits = stackalloc byte[96];
        byte* ffBits = stackalloc byte[16];

        try
        {
            InputId id = default;
            ioctl_ptr(fd, EviocGId, &id);

            new Span<byte>(nameBuf, 256).Clear();
            string devName = ioctl_ptr(fd, EviocGName256, nameBuf) >= 0
                ? ReadNullTerminatedUtf8(nameBuf, 256)
                : fileName;

            if (DeviceFilterRules.IsBlockedDevice(id.Vendor, id.Product, out var blockedReason))
            {
                if (!includeFiltered)
                    return null;

                return (id.BusType, new GamepadCandidateInfo(
                    Id: $"evdev:{fileName}",
                    DisplayName: $"{devName} ({path})",
                    BackendName: Name,
                    VendorId: id.Vendor,
                    ProductId: id.Product,
                    SlotIndex: slot,
                    DevicePath: path,
                    SupportsRumble: false,
                    IsFilteredOut: true,
                    FilterReason: blockedReason));
            }

            var evSpan = new Span<byte>(evBits, 8);
            var absSpan = new Span<byte>(absBits, 16);
            var keySpan = new Span<byte>(keyBits, 96);
            var ffSpan = new Span<byte>(ffBits, 16);
            evSpan.Clear();
            absSpan.Clear();
            keySpan.Clear();
            ffSpan.Clear();

            ioctl_ptr(fd, EviocGBit(0, 8), evBits);
            bool hasAbs = TestBit(evSpan, EvAbs);
            bool hasKey = TestBit(evSpan, EvKey);
            bool hasFf = TestBit(evSpan, EvFf);

            if (hasAbs) ioctl_ptr(fd, EviocGBit(EvAbs, 16), absBits);
            if (hasKey) ioctl_ptr(fd, EviocGBit(EvKey, 96), keyBits);
            if (hasFf) ioctl_ptr(fd, EviocGBit(EvFf, 16), ffBits);

            bool hasGamepadButton = hasKey &&
                                    (TestBit(keySpan, BtnGamepadSouth) || TestBit(keySpan, BtnJoystickTrigger));
            bool hasTriggers = hasAbs && TrySelectTriggerAxes(absSpan).HasValue;
            bool hasRumble = hasFf && TestBit(ffSpan, FfRumble);

            if (!hasGamepadButton || !hasTriggers || !hasRumble)
            {
                if (includeFiltered && (hasGamepadButton || hasTriggers))
                {
                    return (id.BusType, new GamepadCandidateInfo(
                        Id: $"evdev:{fileName}",
                        DisplayName: $"{devName} ({path})",
                        BackendName: Name,
                        VendorId: id.Vendor,
                        ProductId: id.Product,
                        SlotIndex: slot,
                        DevicePath: path,
                        SupportsRumble: hasRumble,
                        IsFilteredOut: true,
                        FilterReason: $"Missing required capabilities (buttons={hasGamepadButton}, triggers={hasTriggers}, rumble={hasRumble})"));
                }
                return null;
            }

            return (id.BusType, new GamepadCandidateInfo(
                Id: $"evdev:{fileName}",
                DisplayName: $"{devName} ({path}, {id.Vendor:X4}:{id.Product:X4})",
                BackendName: Name,
                VendorId: id.Vendor,
                ProductId: id.Product,
                SlotIndex: slot,
                DevicePath: path,
                SupportsRumble: true,
                IsWireless: id.BusType == BusBluetooth ? true : (id.BusType == BusUsb ? false : null)));
        }
        finally
        {
            close(fd);
        }
    }

    public unsafe IGamepadConnection Open(GamepadCandidateInfo candidate)
    {
        if (!IsSupported)
            throw new PlatformNotSupportedException("LinuxEvdevBackend requires Linux.");
        if (candidate.IsFilteredOut)
            throw new InvalidOperationException($"Refusing to open filtered device {candidate.Id}: {candidate.FilterReason}");
        if (string.IsNullOrEmpty(candidate.DevicePath))
            throw new ArgumentException("Candidate missing evdev DevicePath.", nameof(candidate));

        int fd = OpenFile(candidate.DevicePath, ORDWR | ONonBlock);
        if (fd < 0)
        {
            int err = Marshal.GetLastPInvokeError();
            throw new IOException($"Failed to open {candidate.DevicePath} (errno={err}). Ensure user is in 'input' group or uaccess udev rule applies.");
        }

        byte* absBits = stackalloc byte[16];
        var absSpan = new Span<byte>(absBits, 16);
        absSpan.Clear();
        ioctl_ptr(fd, EviocGBit(EvAbs, 16), absBits);

        var axes = TrySelectTriggerAxes(absSpan);
        if (!axes.HasValue)
        {
            close(fd);
            throw new IOException($"Device {candidate.DevicePath} does not expose analog trigger axes.");
        }

        return new LinuxEvdevConnection(candidate, fd, axes.Value.LtAxis, axes.Value.RtAxis);
    }

    private sealed unsafe class LinuxEvdevConnection : IGamepadConnection
    {
        private readonly GamepadCandidateInfo _info;
        private readonly int _fd;
        private readonly uint _ltAxis;
        private readonly uint _rtAxis;
        private readonly (int Fuzz, int Flat)? _savedLtFilter;
        private readonly (int Fuzz, int Flat)? _savedRtFilter;
        private bool _disposed;
        private short _effectId = -1;

        public LinuxEvdevConnection(
            GamepadCandidateInfo info,
            int fd,
            uint ltAxis,
            uint rtAxis)
        {
            _info = info;
            _fd = fd;
            _ltAxis = ltAxis;
            _rtAxis = rtAxis;

            // Bluetooth HID drivers (e.g. xpadneo / hid-input) set fuzz=3..4 on 0..1023 trigger axes.
            // Kernel input_defuzz_abs_event() dampens single-register steps (+4 units = +1 byte) to (old+new)/2,
            // which corrupts consecutive register IDs during lockstep state dumps. Clear fuzz/flat while open.
            _savedLtFilter = TryDisableAxisDefuzz(fd, ltAxis);
            _savedRtFilter = TryDisableAxisDefuzz(fd, rtAxis);
        }

        public GamepadCandidateInfo Info => _info;

        // Linux xpad_open() issues a synchronous USB vendor control transfer on 0->1 open transitions;
        // match setup.gulikit.com's post-open settle window so the controller MCU doesn't miss the first pulse.
        public int PostOpenSettleMs => 250;

        public (byte LeftTrigger, byte RightTrigger) ReadTriggers()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Drain pending events if any so kernel absinfo stays fresh
            InputEvent64* scratch = stackalloc InputEvent64[16];
            while (read(_fd, scratch, (nuint)(16 * sizeof(InputEvent64))) > 0) { }

            byte lt = ReadNormalizedTrigger(_ltAxis);
            byte rt = ReadNormalizedTrigger(_rtAxis);
            return (lt, rt);
        }

        private byte ReadNormalizedTrigger(uint axis)
        {
            InputAbsInfo abs = default;
            if (ioctl_ptr(_fd, EviocGAbs(axis), &abs) < 0)
                return 0;

            int range = abs.Maximum - abs.Minimum;
            if (range <= 0)
                return (byte)Math.Clamp(abs.Value, 0, 255);
            if (abs.Minimum == 0 && abs.Maximum == 255)
                return (byte)Math.Clamp(abs.Value, 0, 255);

            double scaled = (abs.Value - abs.Minimum) * 255.0 / range;
            return (byte)Math.Clamp((int)Math.Round(scaled), 0, 255);
        }

        public void SetRumble(ushort leftStrong, ushort rightWeak)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            UploadAndPlayRumble(leftStrong, rightWeak, throwOnError: true);
        }

        private void UploadAndPlayRumble(ushort leftStrong, ushort rightWeak, bool throwOnError)
        {
            // CRITICAL Linux ff-memless quirk (drivers/input/ff-memless.c):
            // Calling EVIOCSFF invokes ml_ff_upload(), which clears FF_EFFECT_PLAYING without calling play_effect().
            // If userspace immediately writes EV_FF with Value = 0 (ml_ff_playback(..., 0)), ff-memless sees
            // FF_EFFECT_PLAYING == 0, clears FF_EFFECT_STARTED without setting FF_EFFECT_ABORTING, skips
            // play_effect(0, 0), AND calls timer_delete() — dropping the (0, 0) packet completely and leaving
            // physical rumble motors spinning forever!
            //
            // Always writing EV_FF with Value = 1 (matching SDL3 LINUX_JoystickRumble) forces both ff-memless
            // (xpad, hid-microsoft) and direct-FF drivers (xpadneo) to synchronously invoke play_effect()
            // with the uploaded magnitudes (including 0, 0). When magnitudes are (0, 0), following Value = 1
            // with Value = 0 then sees FF_EFFECT_PLAYING == 1 and cleanly stops/deletes the kernel timer.
            var effect = new FfEffect64
            {
                Type = FfRumble,
                Id = _effectId,
                Direction = 0,
                ReplayLength = 5000,
                ReplayDelay = 0,
                StrongMagnitude = leftStrong,
                WeakMagnitude = rightWeak
            };

            if (ioctl_ptr(_fd, EviocSFf64, &effect) < 0)
            {
                effect.Id = -1;
                if (ioctl_ptr(_fd, EviocSFf64, &effect) < 0)
                {
                    if (!throwOnError)
                        return;
                    int err = Marshal.GetLastPInvokeError();
                    throw new IOException($"EVIOCSFF failed on {_info.DevicePath} (errno={err}).");
                }
            }

            _effectId = effect.Id;

            var playEv = new InputEvent64
            {
                Type = EvFf,
                Code = (ushort)_effectId,
                Value = 1
            };

            nint written = write(_fd, &playEv, (nuint)sizeof(InputEvent64));
            if (written < 0 && throwOnError)
            {
                int err = Marshal.GetLastPInvokeError();
                throw new IOException($"EV_FF write failed on {_info.DevicePath} (errno={err}).");
            }

            if (leftStrong == 0 && rightWeak == 0)
            {
                var stopEv = new InputEvent64
                {
                    Type = EvFf,
                    Code = (ushort)_effectId,
                    Value = 0
                };
                write(_fd, &stopEv, (nuint)sizeof(InputEvent64));
            }
        }

        private static (int Fuzz, int Flat)? TryDisableAxisDefuzz(int fd, uint axis)
        {
            InputAbsInfo abs = default;
            if (ioctl_ptr(fd, EviocGAbs(axis), &abs) < 0)
                return null;

            if (abs.Fuzz == 0 && abs.Flat == 0)
                return null;

            var saved = (abs.Fuzz, abs.Flat);
            abs.Fuzz = 0;
            abs.Flat = 0;
            return ioctl_ptr(fd, EviocSAbs(axis), &abs) >= 0 ? saved : null;
        }

        private static void RestoreAxisDefuzz(int fd, uint axis, (int Fuzz, int Flat)? saved)
        {
            if (!saved.HasValue)
                return;

            InputAbsInfo abs = default;
            if (ioctl_ptr(fd, EviocGAbs(axis), &abs) < 0)
                return;

            abs.Fuzz = saved.Value.Fuzz;
            abs.Flat = saved.Value.Flat;
            ioctl_ptr(fd, EviocSAbs(axis), &abs);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            try
            {
                if (_effectId >= 0)
                {
                    // Explicitly push (0, 0) through play_effect before erasing so motors never stay energized.
                    UploadAndPlayRumble(0, 0, throwOnError: false);
                    ioctl_int(_fd, EviocRmFf, _effectId);
                }

                RestoreAxisDefuzz(_fd, _ltAxis, _savedLtFilter);
                RestoreAxisDefuzz(_fd, _rtAxis, _savedRtFilter);
            }
            finally
            {
                close(_fd);
            }
        }
    }

    public static bool TestBit(ReadOnlySpan<byte> arr, int bit)
    {
        int idx = bit >> 3;
        return idx < arr.Length && (arr[idx] & (1 << (bit & 7))) != 0;
    }

    private static unsafe string ReadNullTerminatedUtf8(byte* buf, int maxLen)
    {
        int len = 0;
        while (len < maxLen && buf[len] != 0)
            len++;
        return Encoding.UTF8.GetString(buf, len).Trim();
    }

    private static int ExtractEventNumber(string path)
    {
        var name = Path.GetFileName(path);
        if (name.StartsWith("event", StringComparison.Ordinal) &&
            int.TryParse(name.AsSpan(5), out int n))
        {
            return n;
        }
        return int.MaxValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InputId
    {
        public ushort BusType;
        public ushort Vendor;
        public ushort Product;
        public ushort Version;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InputAbsInfo
    {
        public int Value;
        public int Minimum;
        public int Maximum;
        public int Fuzz;
        public int Flat;
        public int Resolution;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InputEvent64
    {
        public long Sec;
        public long Usec;
        public ushort Type;
        public ushort Code;
        public int Value;
    }

    // 64-bit Linux struct ff_effect: union u aligns to offset 16 because ff_periodic_effect contains a 64-bit pointer.
    [StructLayout(LayoutKind.Explicit, Size = 48)]
    private struct FfEffect64
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(2)] public short Id;
        [FieldOffset(4)] public ushort Direction;
        [FieldOffset(6)] public ushort TriggerButton;
        [FieldOffset(8)] public ushort TriggerInterval;
        [FieldOffset(10)] public ushort ReplayLength;
        [FieldOffset(12)] public ushort ReplayDelay;
        [FieldOffset(16)] public ushort StrongMagnitude;
        [FieldOffset(18)] public ushort WeakMagnitude;
    }

    [DllImport("libc", EntryPoint = "access", SetLastError = true)]
    private static extern int AccessFile([MarshalAs(UnmanagedType.LPUTF8Str)] string pathname, int mode);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenFile([MarshalAs(UnmanagedType.LPUTF8Str)] string pathname, int flags);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int close(int fd);

    [DllImport("libc", EntryPoint = "read", SetLastError = true)]
    private static extern unsafe nint read(int fd, void* buf, nuint count);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    private static extern unsafe nint write(int fd, void* buf, nuint count);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern unsafe int ioctl_ptr(int fd, ulong request, void* argp);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern int ioctl_int(int fd, ulong request, int arg);
}
