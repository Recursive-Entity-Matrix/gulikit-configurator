using GuliKitConfigurator.Core.Model;
using GuliKitConfigurator.Core.Protocol;
using GuliKitConfigurator.Core.Transport;
using GuliKitConfigurator.Gui.ViewModels;
using Xunit;

namespace GuliKitConfigurator.Tests;

public sealed class ProtocolAndViewModelTests
{
    [Fact]
    public void UpsPowerHidVendors_AndSteamVirtualPad_AreExplicitlyBlocked()
    {
        Assert.True(DeviceFilterRules.IsBlockedDevice(0x0764, 0x0601, out var reason1));
        Assert.Contains("UPS", reason1);
        Assert.True(DeviceFilterRules.IsBlockedDevice(0x051D, 0x0002, out var reason2));
        Assert.Contains("UPS", reason2);
        Assert.True(DeviceFilterRules.IsBlockedDevice(0x28DE, 0x11FF, out var reasonSteam));
        Assert.Contains("Steam Virtual Gamepad", reasonSteam);
        Assert.False(DeviceFilterRules.IsBlockedDevice(0x045E, 0x028E, out _));
        Assert.False(DeviceFilterRules.IsBlockedDevice(0x045E, 0x02E0, out _));
    }

    [Fact]
    public void Scale255_ReconstructsExactWireByte_ForAllProtocolBytes()
    {
        for (byte b = 0; b <= 99; b++)
        {
            ushort encoded = RegisterCodec.EncodeMotorSpeed(b, RumbleScaleMode.Scale255);
            Assert.Equal(b, (byte)(encoded >> 8));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RegisterCodec.EncodeMotorSpeed(100, RumbleScaleMode.Scale255));
    }

    [Fact]
    public void Scale100_ReconstructsExactPercentageByte_AcrossBarrot24GDongle_AndTruncatingAndRoundingDrivers()
    {
        for (byte b = 0; b <= 99; b++)
        {
            ushort u16 = RegisterCodec.EncodeMotorSpeed(b, RumbleScaleMode.Scale100);
            byte u8 = (byte)(u16 >> 8);

            // 1) Linux xpad / Windows XInput (u8 = u16 >> 8) + GuliKit Barrot 2.4G Hyperlink dongle: (u8 * 100) / 255
            byte barrot24G = (byte)((u8 * 100) / 255);
            Assert.Equal(b, barrot24G);

            // 2) 8-bit rounding: (u8 * 100 + 127) / 255
            byte u8Rounded = (byte)((u8 * 100 + 127) / 255);
            Assert.Equal(b, u8Rounded);

            // 3) Linux hid-microsoft.c: ((u32)u16 * 100) / U16_MAX
            byte hidMicrosoft = (byte)(((uint)u16 * 100) / 65535u);
            Assert.Equal(b, hidMicrosoft);

            // 4) Linux xpadneo rumble.c: (u8)((u16 * 100 + S16_MAX) / U16_MAX)
            byte xpadneo = (byte)(((uint)u16 * 100 + 32767u) / 65535u);
            Assert.Equal(b, xpadneo);

            // 5) Chromium float normalization: trunc((u16 / 65535.0) * 100)
            byte chromium = (byte)((u16 / 65535.0) * 100.0);
            Assert.Equal(b, chromium);
        }
    }

    [Fact]
    public void LinuxSysfsCapabilityParser_DecodesReal64BitXpadSysfsBitmaps()
    {
        Span<byte> ffSpan = stackalloc byte[16];
        LinuxEvdevBackend.ParseSysfsCapabilityBitmap("107030000 0", ffSpan, bitsPerWord: 64);
        Assert.True(LinuxEvdevBackend.TestBit(ffSpan, LinuxEvdevBackend.FfRumble));

        Span<byte> keySpan = stackalloc byte[96];
        LinuxEvdevBackend.ParseSysfsCapabilityBitmap("7cdb000000000000 0 0 0 0", keySpan, bitsPerWord: 64);
        Assert.True(LinuxEvdevBackend.TestBit(keySpan, LinuxEvdevBackend.BtnGamepadSouth));

        Span<byte> absSpan = stackalloc byte[16];
        LinuxEvdevBackend.ParseSysfsCapabilityBitmap("3003f", absSpan, bitsPerWord: 64);
        Assert.Equal(((uint)LinuxEvdevBackend.AbsZ, (uint)LinuxEvdevBackend.AbsRz),
            LinuxEvdevBackend.TrySelectTriggerAxes(absSpan));
    }

    [Fact]
    public void LinuxTriggerAxisSelection_PrioritizesBrakeGasOverRightStickZAxes_OnBluetoothHid()
    {
        static void SetBit(Span<byte> bits, int bit) => bits[bit >> 3] |= (byte)(1 << (bit & 7));

        // 1) USB / 2.4G xpad & xpadneo: ABS_Z (LT) + ABS_RZ (RT)
        Span<byte> xpadBits = stackalloc byte[16];
        SetBit(xpadBits, LinuxEvdevBackend.AbsZ);
        SetBit(xpadBits, LinuxEvdevBackend.AbsRz);
        Assert.Equal(((uint)LinuxEvdevBackend.AbsZ, (uint)LinuxEvdevBackend.AbsRz),
            LinuxEvdevBackend.TrySelectTriggerAxes(xpadBits));

        // 2) Mainline Linux Bluetooth HID (hid-microsoft 045E:02E0):
        // Exposes BOTH ABS_Z/ABS_RZ (Right Stick!) AND ABS_BRAKE (LT) / ABS_GAS (RT).
        // Must pick LT = ABS_BRAKE (0x0A), RT = ABS_GAS (0x09), never ABS_Z/ABS_RZ and never swapped!
        Span<byte> btHidBits = stackalloc byte[16];
        SetBit(btHidBits, LinuxEvdevBackend.AbsZ);
        SetBit(btHidBits, LinuxEvdevBackend.AbsRz);
        SetBit(btHidBits, LinuxEvdevBackend.AbsBrake);
        SetBit(btHidBits, LinuxEvdevBackend.AbsGas);
        Assert.Equal(((uint)LinuxEvdevBackend.AbsBrake, (uint)LinuxEvdevBackend.AbsGas),
            LinuxEvdevBackend.TrySelectTriggerAxes(btHidBits));

        // 3) Linux Gamepad Specification: LT = ABS_HAT2Y (0x17), RT = ABS_HAT2X (0x16)
        Span<byte> specBits = stackalloc byte[16];
        SetBit(specBits, LinuxEvdevBackend.AbsHat2Y);
        SetBit(specBits, LinuxEvdevBackend.AbsHat2X);
        Assert.Equal(((uint)LinuxEvdevBackend.AbsHat2Y, (uint)LinuxEvdevBackend.AbsHat2X),
            LinuxEvdevBackend.TrySelectTriggerAxes(specBits));
    }

    [Fact]
    public async Task LinuxFfMemless_BuggyZeroStop_LatchesRumbleForever_WhileFixedValue1Plus0_CompletesProtocolAndStopsMotors()
    {
        // 1) Reproduce the exact Linux drivers/input/ff-memless.c state-machine bug when EVIOCSFF(0,0) is followed by EV_FF(value=0):
        var buggyBackend = new FfMemlessSimulatedBackend(useFixedStopSequence: false);
        var buggyClient = new GuliKitProtocolClient(buggyBackend);
        var buggyCandidate = buggyBackend.EnumerateCandidates()[0];

        var failedProbe = await buggyClient.ProbeIdentityAsync(buggyCandidate);
        Assert.Null(failedProbe.Identity);
        // Hardware motors remained stuck vibrating at the last probe packet AND kernel auto-stop timer was deleted!
        Assert.True(buggyBackend.Hardware.MotorsEnergized);
        Assert.False(buggyBackend.MemlessKernel.TimerScheduled);

        // 2) Verify the fixed sequence (EVIOCSFF + EV_FF value=1, followed by value=0 when stopping) drives handshake, full dump, and write cleanly:
        var fixedBackend = new FfMemlessSimulatedBackend(useFixedStopSequence: true);
        var fixedClient = new GuliKitProtocolClient(fixedBackend);
        var fixedCandidate = fixedBackend.EnumerateCandidates()[0];

        var okProbe = await fixedClient.ProbeIdentityAsync(fixedCandidate);
        Assert.NotNull(okProbe.Identity);
        Assert.Equal(GuliKitModel.KK3Max, okProbe.Identity!.Model);
        Assert.False(fixedBackend.Hardware.MotorsEnergized);
        Assert.False(fixedBackend.MemlessKernel.TimerScheduled);

        var readRes = await fixedClient.ReadAllSettingsAsync(fixedCandidate);
        int expectedRecordCount = RegisterCodec.EncodePatch(SettingsPatch.FromFullSettings(new Kk3MaxSettings())).Count;
        Assert.Equal(expectedRecordCount, readRes.Settings.RawRegistersReceived.Count);
        Assert.False(fixedBackend.Hardware.MotorsEnergized);

        await fixedClient.RestoreRumbleAsync(fixedCandidate, VibrationLevel.Strong, knownScale: readRes.ScaleMode);
        Assert.Equal(VibrationLevel.Strong, fixedBackend.SimulatedState.VibrationLevel);
        Assert.False(fixedBackend.Hardware.MotorsEnergized);
        Assert.False(fixedBackend.MemlessKernel.TimerScheduled);
    }

    [Fact]
    public void RgbDumpAck_DividesByThree_WhileDiscreteRegistersEchoVerbatim()
    {
        Assert.Equal((0x11, 0x22), RegisterCodec.ComputeDumpAck(0x11, 0x22));
        Assert.Equal((0x07, 0x04), RegisterCodec.ComputeDumpAck(0x07, 0x04));
        Assert.Equal((0x18, 0x55), RegisterCodec.ComputeDumpAck(0x18, 0xFF)); // 255 / 3 = 85 = 0x55
        Assert.Equal((0x29, 0x41), RegisterCodec.ComputeDumpAck(0x29, 0xC4)); // 196 / 3 = 65 = 0x41
    }

    [Fact]
    public void EncodeAndDecodePatch_PreservesAllFields_IncludingG3G4Order_AndIconVerifiedLevels()
    {
        var original = new Kk3MaxSettings
        {
            VibrationMode = VibrationMode.HdRumble,
            VibrationLevel = VibrationLevel.Weak, // 0x00 (1 wave arc)
            StickDeadzoneOn = false,              // 0x20
            LeftStickSensitivity = StickSensitivity.Low50,
            RightStickSensitivity = StickSensitivity.High150,
            DpadMode = DpadMode.FourWay,
            AbxyLayout = AbxyLayout.NintendoSwitch,
            PaddleG1 = PaddleButtonTarget.A,
            PaddleG2 = PaddleButtonTarget.B,
            PaddleG3 = PaddleButtonTarget.L3,     // must map to 0x0D
            PaddleG4 = PaddleButtonTarget.R3,     // must map to 0x0C
            TurboA = TurboMode.SemiAuto,
            TurboB = TurboMode.FullAuto,
            TurboX = TurboMode.SemiAuto,
            TurboY = TurboMode.FullAuto,
            TurboR = TurboMode.SemiAuto,
            TurboZR = TurboMode.FullAuto,
            MotionAimL = MotionAimLevel.Low,      // 0x01
            MotionAimZL = MotionAimLevel.High,    // 0x40
            StarRingMode = StarRingLightMode.JoystickFlow,
            LogoActiveBank = LogoLedBank.Special,
            LeftRing50Color = new RgbColor(255, 66, 66),
            LeftRing100Color = new RgbColor(0, 195, 255),
            LeftRing150Color = new RgbColor(45, 255, 96),
            RightRing50Color = new RgbColor(120, 30, 210),
            RightRing100Color = new RgbColor(15, 240, 180),
            RightRing150Color = new RgbColor(252, 126, 0),
            LogoDefaultColor = new RgbColor(255, 255, 255),
            LogoSpecialColor = new RgbColor(0, 195, 255)
        };

        var commands = RegisterCodec.EncodePatch(SettingsPatch.FromFullSettings(original));

        // Every TX byte must obey the <= 99 (0x63) Bluetooth ceiling
        foreach (var (reg, val) in commands)
        {
            Assert.InRange(reg, (byte)0, (byte)99);
            Assert.InRange(val, (byte)0, (byte)99);
        }

        // Verify G3 -> 0x0D and G4 -> 0x0C specifically
        Assert.Contains(((byte)0x0D, (byte)PaddleButtonTarget.L3), commands);
        Assert.Contains(((byte)0x0C, (byte)PaddleButtonTarget.R3), commands);

        // Round-trip through ApplyDumpRecord (simulating firmware multiplying RGB wire bytes by 3)
        var decoded = new Kk3MaxSettings();
        foreach (var (reg, val) in commands)
        {
            byte simulatedTriggerVal = RegisterCodec.IsRgbRegister(reg) ? (byte)(val * 3) : val;
            Assert.True(RegisterCodec.ApplyDumpRecord(decoded, reg, simulatedTriggerVal));
        }

        Assert.Equal(original.VibrationMode, decoded.VibrationMode);
        Assert.Equal(original.VibrationLevel, decoded.VibrationLevel);
        Assert.Equal(original.StickDeadzoneOn, decoded.StickDeadzoneOn);
        Assert.Equal(original.LeftStickSensitivity, decoded.LeftStickSensitivity);
        Assert.Equal(original.RightStickSensitivity, decoded.RightStickSensitivity);
        Assert.Equal(original.DpadMode, decoded.DpadMode);
        Assert.Equal(original.AbxyLayout, decoded.AbxyLayout);
        Assert.Equal(original.PaddleG1, decoded.PaddleG1);
        Assert.Equal(original.PaddleG2, decoded.PaddleG2);
        Assert.Equal(original.PaddleG3, decoded.PaddleG3);
        Assert.Equal(original.PaddleG4, decoded.PaddleG4);
        Assert.Equal(original.TurboA, decoded.TurboA);
        Assert.Equal(original.TurboB, decoded.TurboB);
        Assert.Equal(original.TurboX, decoded.TurboX);
        Assert.Equal(original.TurboY, decoded.TurboY);
        Assert.Equal(original.TurboR, decoded.TurboR);
        Assert.Equal(original.TurboZR, decoded.TurboZR);
        Assert.Equal(original.MotionAimL, decoded.MotionAimL);
        Assert.Equal(original.MotionAimZL, decoded.MotionAimZL);
        Assert.Equal(original.StarRingMode, decoded.StarRingMode);
        Assert.Equal(original.LogoActiveBank, decoded.LogoActiveBank);
        Assert.Equal(original.LeftRing100Color, decoded.LeftRing100Color);
        Assert.Equal(original.RightRing50Color, decoded.RightRing50Color);
    }

    [Fact]
    public async Task EndToEnd_ViewModel_IgnoresSlot0Ups_ReadsSlot2Kk3Max_FixesRumble_AndAppliesDiffs()
    {
        var fakeBackend = new SimulatedGamepadBackend();
        var client = new GuliKitProtocolClient(fakeBackend);
        var vm = new MainWindowViewModel(client);

        // Scan: Slot 0 is a blocked 0-button UPS HID device, Slot 1 is a generic Xbox pad, Slot 2 is a KK3 Max (0x39, V5.9)
        await vm.ScanDevicesAsync();

        Assert.Single(vm.Devices);
        Assert.Equal("xinput:2", vm.SelectedDevice?.Candidate.Id);
        Assert.Equal(GuliKitModel.KK3Max, vm.SelectedDevice?.Identity?.Model);
        Assert.Equal(5.9m, vm.SelectedDevice?.Identity?.FirmwareVersion);
        Assert.Contains("0764:0601", vm.FilteredDevicesSummary);

        // Simulate low-battery quirk having turned rumble Off on the controller
        fakeBackend.SimulatedState.VibrationLevel = VibrationLevel.Off;
        await vm.ReadFromControllerAsync();
        Assert.Equal(VibrationLevel.Off, vm.SelectedVibrationLevel.Value);

        // 1-Click Quick Fix Rumble -> restores Medium
        await vm.QuickFixRumbleAsync();
        Assert.Equal(VibrationLevel.Medium, fakeBackend.SimulatedState.VibrationLevel);
        Assert.Equal(VibrationLevel.Medium, vm.SelectedVibrationLevel.Value);

        // Modify G3 paddle and Deadzone in GUI, verify diff applies only those 2 register writes
        vm.SelectedG3 = vm.PaddleTargetOptions.First(o => o.Value == PaddleButtonTarget.A);
        vm.StickDeadzoneOn = false;
        Assert.Contains("2 pending register command(s)", vm.PendingChangesSummary);

        await vm.ApplyModifiedAsync();
        Assert.Equal(PaddleButtonTarget.A, fakeBackend.SimulatedState.PaddleG3);
        Assert.False(fakeBackend.SimulatedState.StickDeadzoneOn);
        Assert.Contains("In sync", vm.PendingChangesSummary);
    }

    private sealed class SimulatedGamepadBackend : IGamepadBackend
    {
        public string Name => "sim-backend";
        public bool IsSupported => true;
        public Kk3MaxSettings SimulatedState { get; } = new();

        public IReadOnlyList<GamepadCandidateInfo> EnumerateCandidates(bool includeFiltered = false)
        {
            var list = new List<GamepadCandidateInfo>();
            if (includeFiltered)
            {
                list.Add(new GamepadCandidateInfo(
                    "hid-blocked:0764:0601",
                    "USB UPS HID",
                    Name,
                    0x0764,
                    0x0601,
                    0,
                    "HID\\VID_0764&PID_0601",
                    SupportsRumble: false,
                    IsFilteredOut: true,
                    FilterReason: "Blocked non-gamepad HID (UPS)"));
            }

            // Slot 1: ordinary non-GuliKit controller
            list.Add(new GamepadCandidateInfo("xinput:1", "Generic Pad", Name, 0x045E, 0x028E, 1, null, true));
            // Slot 2: GuliKit KK3 Max
            list.Add(new GamepadCandidateInfo("xinput:2", "KK3 Max", Name, 0x045E, 0x028E, 2, null, true));
            return list;
        }

        public IGamepadConnection Open(GamepadCandidateInfo candidate) =>
            candidate.SlotIndex == 2
                ? new SimulatedKk3Connection(candidate, SimulatedState, requireZeroEdgeForPulseCommands: false)
                : new InertGamepadConnection(candidate);
    }

    private sealed class InertGamepadConnection(GamepadCandidateInfo info) : IGamepadConnection
    {
        public GamepadCandidateInfo Info => info;
        public (byte LeftTrigger, byte RightTrigger) ReadTriggers() => (0, 0);
        public void SetRumble(ushort leftStrong, ushort rightWeak) { }
        public void Dispose() { }
    }

    /// <summary>
    /// Exact C# translation of Linux's drivers/input/ff-memless.c + drivers/input/ff-core.c
    /// (FF_EFFECT_STARTED, FF_EFFECT_PLAYING, FF_EFFECT_ABORTING, ml_ff_upload, ml_ff_playback, ml_get_combo_effect).
    /// </summary>
    private sealed class LinuxFfMemlessKernelSimulator(Action<ushort, ushort> driverPlayEffect)
    {
        private short _allocatedId = -1;
        private ushort _uploadedStrong;
        private ushort _uploadedWeak;
        private bool _started;
        private bool _playing;
        private bool _aborting;

        public bool TimerScheduled { get; private set; }

        public short UploadEffect(short id, ushort strong, ushort weak)
        {
            if (id == -1)
                _allocatedId = 0;

            _uploadedStrong = strong;
            _uploadedWeak = weak;

            // ml_ff_upload() in drivers/input/ff-memless.c:427:
            // Clears FF_EFFECT_PLAYING without calling ml_play_effects()!
            if (_started)
            {
                _playing = false;
                TimerScheduled = true;
            }

            return _allocatedId;
        }

        public void WriteEvFf(short id, int value)
        {
            if (id < 0 || id != _allocatedId)
                return;

            // ml_ff_playback() in drivers/input/ff-memless.c:389-415
            if (value > 0)
            {
                _started = true;
            }
            else
            {
                if (_playing)
                    _aborting = true;
                else
                    _started = false;
            }

            MlPlayEffects();
        }

        public void EraseEffect(short id)
        {
            if (id < 0 || id != _allocatedId)
                return;

            WriteEvFf(id, 0);
            _allocatedId = -1;
        }

        private void MlPlayEffects()
        {
            // ml_get_combo_effect() + ml_schedule_timer() in drivers/input/ff-memless.c:295-363
            if (!_started)
            {
                TimerScheduled = false; // timer_delete(&ml->timer)
                return;
            }

            if (_aborting)
            {
                _aborting = false;
                _playing = false;
                _started = false;
                driverPlayEffect(0, 0);
                TimerScheduled = false;
                return;
            }

            _playing = true;
            driverPlayEffect(_uploadedStrong, _uploadedWeak);
            TimerScheduled = true;
        }
    }

    private sealed class FfMemlessSimulatedBackend : IGamepadBackend
    {
        private readonly bool _useFixedStopSequence;
        private readonly GamepadCandidateInfo _candidate;

        public FfMemlessSimulatedBackend(bool useFixedStopSequence)
        {
            _useFixedStopSequence = useFixedStopSequence;
            _candidate = new GamepadCandidateInfo(
                "evdev:event5",
                "Microsoft X-Box 360 pad (/dev/input/event5, 045E:028E)",
                Name,
                0x045E,
                0x028E,
                5,
                "/dev/input/event5",
                SupportsRumble: true,
                IsWireless: false);
            Hardware = new SimulatedKk3Connection(_candidate, SimulatedState, requireZeroEdgeForPulseCommands: true);
            MemlessKernel = new LinuxFfMemlessKernelSimulator(Hardware.SetRumble);
        }

        public string Name => "sim-linux-evdev";
        public bool IsSupported => true;
        public Kk3MaxSettings SimulatedState { get; } = new();
        public SimulatedKk3Connection Hardware { get; }
        public LinuxFfMemlessKernelSimulator MemlessKernel { get; }

        public IReadOnlyList<GamepadCandidateInfo> EnumerateCandidates(bool includeFiltered = false) => [_candidate];

        public IGamepadConnection Open(GamepadCandidateInfo candidate) =>
            new FfMemlessConnection(_candidate, Hardware, MemlessKernel, _useFixedStopSequence);

        private sealed class FfMemlessConnection(
            GamepadCandidateInfo info,
            SimulatedKk3Connection hw,
            LinuxFfMemlessKernelSimulator kernel,
            bool useFixedStopSequence) : IGamepadConnection
        {
            private short _effectId = -1;
            private bool _disposed;

            public GamepadCandidateInfo Info => info;
            public (byte LeftTrigger, byte RightTrigger) ReadTriggers() => hw.ReadTriggers();

            public void SetRumble(ushort leftStrong, ushort rightWeak)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _effectId = kernel.UploadEffect(_effectId, leftStrong, rightWeak);

                if (useFixedStopSequence)
                {
                    kernel.WriteEvFf(_effectId, 1);
                    if (leftStrong == 0 && rightWeak == 0)
                        kernel.WriteEvFf(_effectId, 0);
                }
                else
                {
                    // Legacy buggy LinuxEvdevBackend sequence
                    kernel.WriteEvFf(_effectId, (leftStrong == 0 && rightWeak == 0) ? 0 : 1);
                }
            }

            public void Dispose()
            {
                if (_disposed)
                    return;
                _disposed = true;

                if (_effectId >= 0)
                {
                    if (useFixedStopSequence)
                    {
                        _effectId = kernel.UploadEffect(_effectId, 0, 0);
                        kernel.WriteEvFf(_effectId, 1);
                        kernel.WriteEvFf(_effectId, 0);
                    }
                    else
                    {
                        kernel.WriteEvFf(_effectId, 0);
                    }
                    kernel.EraseEffect(_effectId);
                }
            }
        }
    }

    private sealed class SimulatedKk3Connection(
        GamepadCandidateInfo info,
        Kk3MaxSettings state,
        bool requireZeroEdgeForPulseCommands) : IGamepadConnection
    {
        private byte _lt;
        private byte _rt;
        private (byte Strong, byte Weak) _prevNonZero;
        private bool _sawZeroSinceLastPacket = true;
        private bool _inDump;
        private bool _inWriteMode;
        private List<(byte Reg, byte Val)> _dumpQueue = [];
        private int _dumpIndex = -1;

        public GamepadCandidateInfo Info => info;
        public bool MotorsEnergized { get; private set; }

        public (byte LeftTrigger, byte RightTrigger) ReadTriggers() => (_lt, _rt);

        public void SetRumble(ushort leftStrong, ushort rightWeak)
        {
            if (leftStrong == 0 && rightWeak == 0)
            {
                MotorsEnergized = false;
                _sawZeroSinceLastPacket = true;
                return;
            }

            MotorsEnergized = true;
            byte cmd = (byte)(leftStrong >> 8);
            byte arg = (byte)(rightWeak >> 8);

            // During lockstep dump ACKs, setup.gulikit.com calls playEffect unawaited without zero gaps between ACKs,
            // whereas 2-packet magic commands and register writes require discrete (0, 0) pulse edges.
            bool isDumpAck = _inDump && !(_prevNonZero == (0x02, 0x35) && (cmd, arg) == (0x41, 0x01));
            if (requireZeroEdgeForPulseCommands && !_sawZeroSinceLastPacket && !isDumpAck)
            {
                // Merged pulse without zero edge: firmware cannot frame discrete command packets!
                _prevNonZero = default;
                return;
            }

            _sawZeroSinceLastPacket = false;

            // Check 2-packet magic sequences
            if (_prevNonZero == (0x01, 0x45) && (cmd, arg) == (0x17, 0x03))
            {
                _lt = 0x39; // KK3 Max
                _rt = 0x3B; // USB/2.4G V5.9
            }
            else if (_prevNonZero == (0x01, 0x25) && (cmd, arg) == (0x2F, 0x02))
            {
                _dumpQueue = BuildSimulatedDump(state);
                _dumpIndex = -1;
                _inDump = true;
                _lt = 0x11;
                _rt = 0x22;
            }
            else if (_prevNonZero == (0x01, 0x35) && (cmd, arg) == (0x3A, 0x04))
            {
                _inWriteMode = true;
            }
            else if (_prevNonZero == (0x02, 0x35) && (cmd, arg) == (0x41, 0x01))
            {
                _inWriteMode = false;
                _inDump = false;
                _dumpQueue.Clear();
                _dumpIndex = -1;
                _lt = 0x00;
                _rt = 0x00;
            }
            else if (_inWriteMode && (cmd, arg) != (0x02, 0x35))
            {
                byte effectiveVal = RegisterCodec.IsRgbRegister(cmd) ? (byte)(arg * 3) : arg;
                RegisterCodec.ApplyDumpRecord(state, cmd, effectiveVal);
            }
            else if (_lt == 0x11 && _rt == 0x22 && (cmd, arg) == (0x11, 0x22))
            {
                AdvanceDump();
            }
            else if (_dumpIndex >= 0 && _dumpIndex < _dumpQueue.Count)
            {
                var expected = RegisterCodec.ComputeDumpAck(_lt, _rt);
                if ((cmd, arg) == expected)
                    AdvanceDump();
            }

            _prevNonZero = (cmd, arg);
        }

        private void AdvanceDump()
        {
            _dumpIndex++;
            if (_dumpIndex < _dumpQueue.Count)
            {
                (_lt, _rt) = _dumpQueue[_dumpIndex];
            }
            else
            {
                _lt = 0x22;
                _rt = 0x11;
            }
        }

        private static List<(byte Reg, byte Val)> BuildSimulatedDump(Kk3MaxSettings s)
        {
            var encoded = RegisterCodec.EncodePatch(SettingsPatch.FromFullSettings(s));
            return encoded
                .Select(p => (p.Reg, RegisterCodec.IsRgbRegister(p.Reg) ? (byte)(p.Val * 3) : p.Val))
                .ToList();
        }

        public void Dispose() { }
    }
}
