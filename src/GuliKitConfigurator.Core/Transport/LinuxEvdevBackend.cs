using System.Runtime.InteropServices;
using System.Text;

namespace GuliKitConfigurator.Core.Transport;

public sealed class LinuxEvdevBackend : IGamepadBackend
{
    public string Name => "linux-evdev";
    public bool IsSupported => OperatingSystem.IsLinux();

    private const int ORDWR = 0x0002;
    private const int ONonBlock = 0x0800;

    private const ushort EvKey = 0x01;
    private const ushort EvAbs = 0x03;
    private const ushort EvFf = 0x15;

    private const int AbsZ = 0x02;
    private const int AbsRz = 0x05;
    private const int AbsGas = 0x09;
    private const int AbsBrake = 0x0A;

    private const int BtnGamepadSouth = 0x130; // BTN_SOUTH / BTN_A
    private const ushort FfRumble = 0x50;

    private static ulong IoC(uint dir, uint type, uint nr, uint size) =>
        ((ulong)dir << 30) | ((ulong)size << 16) | ((ulong)type << 8) | nr;

    private static readonly ulong EviocGId = IoC(2, 'E', 0x02, 8);
    private static readonly ulong EviocGName256 = IoC(2, 'E', 0x06, 256);
    private static readonly ulong EviocSFf64 = IoC(1, 'E', 0x80, 48);
    private static readonly ulong EviocRmFf = IoC(1, 'E', 0x81, 4);

    private static ulong EviocGBit(uint ev, uint len) => IoC(2, 'E', 0x20 + ev, len);
    private static ulong EviocGAbs(uint axis) => IoC(2, 'E', 0x40 + axis, 24);

    public unsafe IReadOnlyList<GamepadCandidateInfo> EnumerateCandidates(bool includeFiltered = false)
    {
        if (!IsSupported || !Directory.Exists("/dev/input"))
            return [];

        var eventFiles = Directory.GetFiles("/dev/input", "event*")
            .OrderBy(ExtractEventNumber)
            .ToArray();

        var list = new List<GamepadCandidateInfo>();
        byte* nameBuf = stackalloc byte[256];
        byte* evBits = stackalloc byte[8];
        byte* absBits = stackalloc byte[16];
        byte* keyBits = stackalloc byte[96];
        byte* ffBits = stackalloc byte[16];

        foreach (var path in eventFiles)
        {
            int fd = OpenFile(path, ORDWR | ONonBlock);
            if (fd < 0)
            {
                if (includeFiltered)
                {
                    int err = Marshal.GetLastPInvokeError();
                    list.Add(new GamepadCandidateInfo(
                        Id: $"evdev:{Path.GetFileName(path)}",
                        DisplayName: path,
                        BackendName: Name,
                        VendorId: null,
                        ProductId: null,
                        SlotIndex: ExtractEventNumber(path),
                        DevicePath: path,
                        SupportsRumble: false,
                        IsFilteredOut: true,
                        FilterReason: err == 13
                            ? "Permission denied (EACCES) opening /dev/input node for read/write rumble"
                            : $"open() errno {err}"));
                }
                continue;
            }

            try
            {
                InputId id = default;
                ioctl_ptr(fd, EviocGId, &id);

                new Span<byte>(nameBuf, 256).Clear();
                string devName = ioctl_ptr(fd, EviocGName256, nameBuf) >= 0
                    ? ReadNullTerminatedUtf8(nameBuf, 256)
                    : Path.GetFileName(path);

                if (DeviceFilterRules.IsBlockedDevice(id.Vendor, id.Product, out var blockedReason))
                {
                    if (includeFiltered)
                    {
                        list.Add(new GamepadCandidateInfo(
                            Id: $"evdev:{Path.GetFileName(path)}",
                            DisplayName: $"{devName} ({path})",
                            BackendName: Name,
                            VendorId: id.Vendor,
                            ProductId: id.Product,
                            SlotIndex: ExtractEventNumber(path),
                            DevicePath: path,
                            SupportsRumble: false,
                            IsFilteredOut: true,
                            FilterReason: blockedReason));
                    }
                    continue;
                }

                new Span<byte>(evBits, 8).Clear();
                new Span<byte>(absBits, 16).Clear();
                new Span<byte>(keyBits, 96).Clear();
                new Span<byte>(ffBits, 16).Clear();

                ioctl_ptr(fd, EviocGBit(0, 8), evBits);
                bool hasAbs = TestBit(evBits, EvAbs);
                bool hasKey = TestBit(evBits, EvKey);
                bool hasFf = TestBit(evBits, EvFf);

                if (hasAbs) ioctl_ptr(fd, EviocGBit(EvAbs, 16), absBits);
                if (hasKey) ioctl_ptr(fd, EviocGBit(EvKey, 96), keyBits);
                if (hasFf) ioctl_ptr(fd, EviocGBit(EvFf, 16), ffBits);

                bool hasGamepadButton = hasKey && TestBit(keyBits, BtnGamepadSouth);
                bool hasTriggers = hasAbs &&
                                   (TestBit(absBits, AbsZ) || TestBit(absBits, AbsGas)) &&
                                   (TestBit(absBits, AbsRz) || TestBit(absBits, AbsBrake));
                bool hasRumble = hasFf && TestBit(ffBits, FfRumble);

                if (!hasGamepadButton || !hasTriggers || !hasRumble)
                {
                    if (includeFiltered && (hasGamepadButton || hasTriggers))
                    {
                        list.Add(new GamepadCandidateInfo(
                            Id: $"evdev:{Path.GetFileName(path)}",
                            DisplayName: $"{devName} ({path})",
                            BackendName: Name,
                            VendorId: id.Vendor,
                            ProductId: id.Product,
                            SlotIndex: ExtractEventNumber(path),
                            DevicePath: path,
                            SupportsRumble: hasRumble,
                            IsFilteredOut: true,
                            FilterReason: $"Missing required capabilities (buttons={hasGamepadButton}, triggers={hasTriggers}, rumble={hasRumble})"));
                    }
                    continue;
                }

                list.Add(new GamepadCandidateInfo(
                    Id: $"evdev:{Path.GetFileName(path)}",
                    DisplayName: $"{devName} ({path}, {id.Vendor:X4}:{id.Product:X4})",
                    BackendName: Name,
                    VendorId: id.Vendor,
                    ProductId: id.Product,
                    SlotIndex: ExtractEventNumber(path),
                    DevicePath: path,
                    SupportsRumble: true,
                    IsWireless: id.BusType == 0x05 ? true : (id.BusType == 0x03 ? false : null)));
            }
            finally
            {
                close(fd);
            }
        }

        return list;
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
        ioctl_ptr(fd, EviocGBit(EvAbs, 16), absBits);
        uint ltAxis = TestBit(absBits, AbsZ) ? (uint)AbsZ : AbsGas;
        uint rtAxis = TestBit(absBits, AbsRz) ? (uint)AbsRz : AbsBrake;

        return new LinuxEvdevConnection(candidate, fd, ltAxis, rtAxis);
    }

    private sealed unsafe class LinuxEvdevConnection(
        GamepadCandidateInfo info,
        int fd,
        uint ltAxis,
        uint rtAxis) : IGamepadConnection
    {
        private bool _disposed;
        private short _effectId = -1;

        public GamepadCandidateInfo Info => info;

        public (byte LeftTrigger, byte RightTrigger) ReadTriggers()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Drain pending events if any so kernel absinfo stays fresh
            InputEvent64* scratch = stackalloc InputEvent64[16];
            while (read(fd, scratch, (nuint)(16 * sizeof(InputEvent64))) > 0) { }

            byte lt = ReadNormalizedTrigger(ltAxis);
            byte rt = ReadNormalizedTrigger(rtAxis);
            return (lt, rt);
        }

        private byte ReadNormalizedTrigger(uint axis)
        {
            InputAbsInfo abs = default;
            if (ioctl_ptr(fd, EviocGAbs(axis), &abs) < 0)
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

            var effect = new FfEffect64
            {
                Type = FfRumble,
                Id = _effectId,
                Direction = 0,
                ReplayLength = 250,
                ReplayDelay = 0,
                StrongMagnitude = leftStrong,
                WeakMagnitude = rightWeak
            };

            if (ioctl_ptr(fd, EviocSFf64, &effect) < 0)
            {
                int err = Marshal.GetLastPInvokeError();
                throw new IOException($"EVIOCSFF failed on {info.DevicePath} (errno={err}).");
            }

            _effectId = effect.Id;

            var ev = new InputEvent64
            {
                Type = EvFf,
                Code = (ushort)_effectId,
                Value = (leftStrong == 0 && rightWeak == 0) ? 0 : 1
            };

            nint written = write(fd, &ev, (nuint)sizeof(InputEvent64));
            if (written < 0)
            {
                int err = Marshal.GetLastPInvokeError();
                throw new IOException($"EV_FF write failed on {info.DevicePath} (errno={err}).");
            }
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
                    var stopEv = new InputEvent64
                    {
                        Type = EvFf,
                        Code = (ushort)_effectId,
                        Value = 0
                    };
                    write(fd, &stopEv, (nuint)sizeof(InputEvent64));
                    ioctl_int(fd, EviocRmFf, _effectId);
                }
            }
            finally
            {
                close(fd);
            }
        }
    }

    private static unsafe bool TestBit(byte* arr, int bit) =>
        (arr[bit >> 3] & (1 << (bit & 7))) != 0;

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
