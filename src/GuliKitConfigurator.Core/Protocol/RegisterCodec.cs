using GuliKitConfigurator.Core.Model;

namespace GuliKitConfigurator.Core.Protocol;

public enum RumbleScaleMode : byte
{
    Scale255 = 0, // Native XInput (USB/2.4G and Windows XInput BT) & Linux xpad: u16 = b * 257
    Scale100 = 1  // Direct BT HID 0..100% drivers (e.g. browser WGI/XboxHid, Linux xpadneo): u16 = round((b/100 + 0.005) * 65535)
}

public static class RegisterCodec
{
    public const byte SyncStartLt = 0x11;
    public const byte SyncStartRt = 0x22;

    public const byte SyncEndLt = 0x22;
    public const byte SyncEndRt = 0x11;

    public static ushort EncodeMotorSpeed(byte protocolByte, RumbleScaleMode scaleMode)
    {
        if (protocolByte == 0)
            return 0;

        if (protocolByte > 99)
        {
            throw new ArgumentOutOfRangeException(
                nameof(protocolByte),
                protocolByte,
                $"GuliKit rumble protocol bytes must be <= 99 (0x63); got 0x{protocolByte:X2} ({protocolByte}).");
        }

        if (scaleMode == RumbleScaleMode.Scale255)
        {
            // (b << 8) | b == b * 257 -> shifts right by 8 in Windows XInput and Linux xpad to exact wire byte b.
            return (ushort)(protocolByte * 257);
        }

        // Because 65535 == 255 * 257, choosing u8 = ceil(b * 255 / 100) = (b * 255 + 99) / 100 and
        // u16 = u8 * 257 ((u8 << 8) | u8) satisfies u16 >> 8 == u8 AND u16 / 65535 == u8 / 255 identically.
        // Exhaustively verified across b in 0..99 to reconstruct exact byte b under all 5 pipelines:
        //   1) xpad / XInput (u8 = u16 >> 8) + GuliKit Barrot 2.4G Hyperlink dongle truncating (u8 * 100) / 255
        //   2) xpad / XInput (u8 = u16 >> 8) + 8-bit rounding (u8 * 100 + 127) / 255
        //   3) Linux hid-microsoft 16-bit truncating ((uint)u16 * 100) / 65535
        //   4) Linux xpadneo 16-bit rounding ((uint)u16 * 100 + 32767) / 65535
        //   5) Chromium Gamepad API float trunc((u16 / 65535.0) * 100.0)
        ushort u8 = (ushort)((protocolByte * 255 + 99) / 100);
        return (ushort)(u8 * 257);
    }

    public static ushort EncodeMotorSpeed(byte protocolByte, ConnectionTransport transport) =>
        EncodeMotorSpeed(protocolByte, transport == ConnectionTransport.UsbOr24G ? RumbleScaleMode.Scale255 : RumbleScaleMode.Scale100);

    public static ControllerIdentity DecodeIdentity(byte ltModelByte, byte rtVersionByte)
    {
        var model = GuliKitModelExtensions.IsKnownModel(ltModelByte)
            ? (GuliKitModel)ltModelByte
            : GuliKitModel.Unknown;

        var transport = ((rtVersionByte & 0x80) != 0)
            ? ConnectionTransport.Bluetooth
            : ConnectionTransport.UsbOr24G;

        decimal fw = (rtVersionByte & 0x7F) / 10.0m;
        return new ControllerIdentity(model, ltModelByte, transport, fw, rtVersionByte);
    }

    public static bool IsRgbRegister(byte reg) =>
        (reg is >= 0x18 and <= 0x1F) ||
        (reg is >= 0x28 and <= 0x2F) ||
        (reg is >= 0x48 and <= 0x4F);

    public static bool IsValidDumpDataRegister(byte reg) =>
        (reg is >= 0x01 and <= 0x0E) || IsRgbRegister(reg);

    public static (byte AckStrong, byte AckWeak) ComputeDumpAck(byte ltReg, byte rtVal)
    {
        if (ltReg == SyncStartLt && rtVal == SyncStartRt)
            return (SyncStartLt, SyncStartRt);

        if (IsRgbRegister(ltReg))
            return (ltReg, (byte)(rtVal / 3));

        return (ltReg, rtVal);
    }

    public static bool ApplyDumpRecord(Kk3MaxSettings target, byte reg, byte val)
    {
        target.RawRegistersReceived.Add($"{reg:X2}:{val:X2}");

        switch (reg)
        {
            case 0x01:
                switch (val)
                {
                    case 0x00: target.TurboA = TurboMode.Off; return true;
                    case 0x11: target.TurboA = TurboMode.SemiAuto; return true;
                    case 0x18: target.TurboA = TurboMode.FullAuto; return true;
                    case 0x04: target.TurboB = TurboMode.Off; return true;
                    case 0x08: target.TurboB = TurboMode.SemiAuto; return true;
                    case 0x10: target.TurboB = TurboMode.FullAuto; return true;
                    case 0x20: target.TurboX = TurboMode.Off; return true;
                    case 0x40: target.TurboX = TurboMode.SemiAuto; return true;
                    case 0x60: target.TurboX = TurboMode.FullAuto; return true;
                    default: return false;
                }

            case 0x02:
                switch (val)
                {
                    case 0x00: target.TurboY = TurboMode.Off; return true;
                    case 0x01: target.TurboY = TurboMode.SemiAuto; return true;
                    case 0x12: target.TurboY = TurboMode.FullAuto; return true;
                    case 0x04: target.TurboR = TurboMode.Off; return true;
                    case 0x08: target.TurboR = TurboMode.SemiAuto; return true;
                    case 0x10: target.TurboR = TurboMode.FullAuto; return true;
                    case 0x20: target.TurboZR = TurboMode.Off; return true;
                    case 0x40: target.TurboZR = TurboMode.SemiAuto; return true;
                    case 0x60: target.TurboZR = TurboMode.FullAuto; return true;
                    default: return false;
                }

            case 0x03:
                switch (val)
                {
                    case 0x00: target.MotionAimL = MotionAimLevel.Off; return true;
                    case 0x01: target.MotionAimL = MotionAimLevel.Low; return true;
                    case 0x02: target.MotionAimL = MotionAimLevel.Medium; return true;
                    case 0x04: target.MotionAimL = MotionAimLevel.High; return true;
                    case 0x08: target.MotionAimZL = MotionAimLevel.Off; return true;
                    case 0x10: target.MotionAimZL = MotionAimLevel.Low; return true;
                    case 0x20: target.MotionAimZL = MotionAimLevel.Medium; return true;
                    case 0x40: target.MotionAimZL = MotionAimLevel.High; return true;
                    default: return false;
                }

            case 0x04:
                switch (val)
                {
                    case 0x00: target.LeftStickSensitivity = StickSensitivity.Low50; return true;
                    case 0x01: target.LeftStickSensitivity = StickSensitivity.Default100; return true;
                    case 0x02: target.LeftStickSensitivity = StickSensitivity.High150; return true;
                    case 0x04: target.RightStickSensitivity = StickSensitivity.Low50; return true;
                    case 0x08: target.RightStickSensitivity = StickSensitivity.Default100; return true;
                    case 0x10: target.RightStickSensitivity = StickSensitivity.High150; return true;
                    case 0x40: target.StickDeadzoneOn = true; return true;
                    case 0x20: target.StickDeadzoneOn = false; return true;
                    default: return false;
                }

            case 0x05:
                if (val is 0x00 or 0x01 or 0x02 or 0x04 or 0x08)
                {
                    target.StarRingMode = (StarRingLightMode)val;
                    return true;
                }
                return false;

            case 0x06:
                if (val is <= 0x02)
                {
                    target.VibrationMode = (VibrationMode)val;
                    return true;
                }
                return false;

            case 0x07:
                if (val is 0x00 or 0x01 or 0x02 or 0x04)
                {
                    target.VibrationLevel = (VibrationLevel)val;
                    return true;
                }
                return false;

            case 0x08:
                if (val is 0x00 or 0x01)
                {
                    target.DpadMode = (DpadMode)val;
                    return true;
                }
                return false;

            case 0x09:
                if (val is 0x00 or 0x01)
                {
                    target.AbxyLayout = (AbxyLayout)val;
                    return true;
                }
                return false;

            case 0x0A:
                if (Enum.IsDefined(typeof(PaddleButtonTarget), val))
                {
                    target.PaddleG1 = (PaddleButtonTarget)val;
                    return true;
                }
                return false;

            case 0x0B:
                if (Enum.IsDefined(typeof(PaddleButtonTarget), val))
                {
                    target.PaddleG2 = (PaddleButtonTarget)val;
                    return true;
                }
                return false;

            case 0x0C:
                // Verified in PROTOCOL.md: 0x0C is G4 (Right Bottom), 0x0D is G3 (Right Top).
                if (Enum.IsDefined(typeof(PaddleButtonTarget), val))
                {
                    target.PaddleG4 = (PaddleButtonTarget)val;
                    return true;
                }
                return false;

            case 0x0D:
                if (Enum.IsDefined(typeof(PaddleButtonTarget), val))
                {
                    target.PaddleG3 = (PaddleButtonTarget)val;
                    return true;
                }
                return false;

            case 0x0E:
                if (val is 0x00 or 0x01)
                {
                    target.LogoActiveBank = (LogoLedBank)val;
                    return true;
                }
                return false;

            default:
                if (IsRgbRegister(reg))
                    return ApplyRgbChannel(target, reg, val);
                return false;
        }
    }

    public static IReadOnlyList<(byte Reg, byte Val)> EncodePatch(SettingsPatch patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        var cmds = new List<(byte Reg, byte Val)>();

        if (patch.TurboA.HasValue)
        {
            cmds.Add((0x01, patch.TurboA.Value switch
            {
                TurboMode.Off => 0x00,
                TurboMode.SemiAuto => 0x11,
                TurboMode.FullAuto => 0x18,
                _ => throw new ArgumentOutOfRangeException(nameof(patch.TurboA))
            }));
        }

        if (patch.TurboB.HasValue)
        {
            cmds.Add((0x01, patch.TurboB.Value switch
            {
                TurboMode.Off => 0x04,
                TurboMode.SemiAuto => 0x08,
                TurboMode.FullAuto => 0x10,
                _ => throw new ArgumentOutOfRangeException(nameof(patch.TurboB))
            }));
        }

        if (patch.TurboX.HasValue)
        {
            cmds.Add((0x01, patch.TurboX.Value switch
            {
                TurboMode.Off => 0x20,
                TurboMode.SemiAuto => 0x40,
                TurboMode.FullAuto => 0x60,
                _ => throw new ArgumentOutOfRangeException(nameof(patch.TurboX))
            }));
        }

        if (patch.TurboY.HasValue)
        {
            cmds.Add((0x02, patch.TurboY.Value switch
            {
                TurboMode.Off => 0x00,
                TurboMode.SemiAuto => 0x01,
                TurboMode.FullAuto => 0x12,
                _ => throw new ArgumentOutOfRangeException(nameof(patch.TurboY))
            }));
        }

        if (patch.TurboR.HasValue)
        {
            cmds.Add((0x02, patch.TurboR.Value switch
            {
                TurboMode.Off => 0x04,
                TurboMode.SemiAuto => 0x08,
                TurboMode.FullAuto => 0x10,
                _ => throw new ArgumentOutOfRangeException(nameof(patch.TurboR))
            }));
        }

        if (patch.TurboZR.HasValue)
        {
            cmds.Add((0x02, patch.TurboZR.Value switch
            {
                TurboMode.Off => 0x20,
                TurboMode.SemiAuto => 0x40,
                TurboMode.FullAuto => 0x60,
                _ => throw new ArgumentOutOfRangeException(nameof(patch.TurboZR))
            }));
        }

        if (patch.MotionAimL.HasValue)
        {
            cmds.Add((0x03, patch.MotionAimL.Value switch
            {
                MotionAimLevel.Off => 0x00,
                MotionAimLevel.Low => 0x01,
                MotionAimLevel.Medium => 0x02,
                MotionAimLevel.High => 0x04,
                _ => throw new ArgumentOutOfRangeException(nameof(patch.MotionAimL))
            }));
        }

        if (patch.MotionAimZL.HasValue)
        {
            cmds.Add((0x03, patch.MotionAimZL.Value switch
            {
                MotionAimLevel.Off => 0x08,
                MotionAimLevel.Low => 0x10,
                MotionAimLevel.Medium => 0x20,
                MotionAimLevel.High => 0x40,
                _ => throw new ArgumentOutOfRangeException(nameof(patch.MotionAimZL))
            }));
        }

        if (patch.StickDeadzoneOn.HasValue)
        {
            cmds.Add((0x04, patch.StickDeadzoneOn.Value ? (byte)0x40 : (byte)0x20));
        }

        if (patch.LeftStickSensitivity.HasValue)
        {
            cmds.Add((0x04, patch.LeftStickSensitivity.Value switch
            {
                StickSensitivity.Low50 => 0x00,
                StickSensitivity.Default100 => 0x01,
                StickSensitivity.High150 => 0x02,
                _ => throw new ArgumentOutOfRangeException(nameof(patch.LeftStickSensitivity))
            }));
        }

        if (patch.RightStickSensitivity.HasValue)
        {
            cmds.Add((0x04, patch.RightStickSensitivity.Value switch
            {
                StickSensitivity.Low50 => 0x04,
                StickSensitivity.Default100 => 0x08,
                StickSensitivity.High150 => 0x10,
                _ => throw new ArgumentOutOfRangeException(nameof(patch.RightStickSensitivity))
            }));
        }

        if (patch.StarRingMode.HasValue)
            cmds.Add((0x05, (byte)patch.StarRingMode.Value));

        if (patch.VibrationMode.HasValue)
            cmds.Add((0x06, (byte)patch.VibrationMode.Value));

        if (patch.VibrationLevel.HasValue)
            cmds.Add((0x07, (byte)patch.VibrationLevel.Value));

        if (patch.DpadMode.HasValue)
            cmds.Add((0x08, (byte)patch.DpadMode.Value));

        if (patch.AbxyLayout.HasValue)
            cmds.Add((0x09, (byte)patch.AbxyLayout.Value));

        if (patch.PaddleG1.HasValue)
            cmds.Add((0x0A, (byte)patch.PaddleG1.Value));

        if (patch.PaddleG2.HasValue)
            cmds.Add((0x0B, (byte)patch.PaddleG2.Value));

        // Verified in PROTOCOL.md: 0x0C is G4 (Right Bottom), 0x0D is G3 (Right Top).
        if (patch.PaddleG4.HasValue)
            cmds.Add((0x0C, (byte)patch.PaddleG4.Value));

        if (patch.PaddleG3.HasValue)
            cmds.Add((0x0D, (byte)patch.PaddleG3.Value));

        if (patch.LogoDefaultColor.HasValue)
            AddRgbBankCommands(cmds, 0x08, patch.LogoDefaultColor.Value);

        if (patch.LogoSpecialColor.HasValue)
            AddRgbBankCommands(cmds, 0x09, patch.LogoSpecialColor.Value);

        if (patch.LogoActiveBank.HasValue)
            cmds.Add((0x0E, (byte)patch.LogoActiveBank.Value));

        if (patch.LeftRing50Color.HasValue)
            AddRgbBankCommands(cmds, 0x0A, patch.LeftRing50Color.Value);

        if (patch.LeftRing100Color.HasValue)
            AddRgbBankCommands(cmds, 0x0B, patch.LeftRing100Color.Value);

        if (patch.LeftRing150Color.HasValue)
            AddRgbBankCommands(cmds, 0x0C, patch.LeftRing150Color.Value);

        if (patch.RightRing50Color.HasValue)
            AddRgbBankCommands(cmds, 0x0D, patch.RightRing50Color.Value);

        if (patch.RightRing100Color.HasValue)
            AddRgbBankCommands(cmds, 0x0E, patch.RightRing100Color.Value);

        if (patch.RightRing150Color.HasValue)
            AddRgbBankCommands(cmds, 0x0F, patch.RightRing150Color.Value);

        return cmds;
    }

    private static void AddRgbBankCommands(List<(byte Reg, byte Val)> cmds, byte bankLowNibble, RgbColor color)
    {
        var (r, g, b) = color.ToWireBytes();
        cmds.Add(((byte)(0x10 | bankLowNibble), r));
        cmds.Add(((byte)(0x20 | bankLowNibble), g));
        cmds.Add(((byte)(0x40 | bankLowNibble), b));
    }

    private static bool ApplyRgbChannel(Kk3MaxSettings target, byte reg, byte val)
    {
        int channel = reg >> 4; // 1 = R, 2 = G, 4 = B
        int bank = reg & 0x0F;  // 8..F

        RgbColor current = bank switch
        {
            0x08 => target.LogoDefaultColor,
            0x09 => target.LogoSpecialColor,
            0x0A => target.LeftRing50Color,
            0x0B => target.LeftRing100Color,
            0x0C => target.LeftRing150Color,
            0x0D => target.RightRing50Color,
            0x0E => target.RightRing100Color,
            0x0F => target.RightRing150Color,
            _ => default
        };

        RgbColor updated = channel switch
        {
            1 => current with { R = val },
            2 => current with { G = val },
            4 => current with { B = val },
            _ => current
        };

        switch (bank)
        {
            case 0x08: target.LogoDefaultColor = updated; return true;
            case 0x09: target.LogoSpecialColor = updated; return true;
            case 0x0A: target.LeftRing50Color = updated; return true;
            case 0x0B: target.LeftRing100Color = updated; return true;
            case 0x0C: target.LeftRing150Color = updated; return true;
            case 0x0D: target.RightRing50Color = updated; return true;
            case 0x0E: target.RightRing100Color = updated; return true;
            case 0x0F: target.RightRing150Color = updated; return true;
            default: return false;
        }
    }
}
