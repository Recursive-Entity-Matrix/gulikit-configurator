using System.Globalization;
using System.Text.Json.Serialization;

namespace GuliKitConfigurator.Core.Model;

public enum GuliKitModel : byte
{
    Unknown = 0x00,
    KK2T = 0x09,
    KK3Pro = 0x38,
    KK3Max = 0x39,
    Elves2 = 0x58,
    Elves2Pro = 0x59
}

public static class GuliKitModelExtensions
{
    public static bool IsKnownModel(byte b) => b is 0x09 or 0x38 or 0x39 or 0x58 or 0x59;

    public static string ToDisplayName(this GuliKitModel model) => model switch
    {
        GuliKitModel.KK3Max => "GuliKit KK3 Max (NS39)",
        GuliKitModel.KK3Pro => "GuliKit KK3 Pro (NS38)",
        GuliKitModel.Elves2Pro => "GuliKit Elves 2 Pro (NS59)",
        GuliKitModel.Elves2 => "GuliKit Elves 2 (NS58)",
        GuliKitModel.KK2T => "GuliKit KK2 T (NS09)",
        _ => $"Unknown (0x{(byte)model:X2})"
    };
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ConnectionTransport : byte
{
    UsbOr24G = 0,
    Bluetooth = 1
}

public sealed record ControllerIdentity(
    GuliKitModel Model,
    byte RawModelByte,
    ConnectionTransport Transport,
    decimal FirmwareVersion,
    byte RawVersionByte)
{
    public string FormattedVersion => $"V{FirmwareVersion.ToString("0.0", CultureInfo.InvariantCulture)}";
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VibrationMode : byte
{
    HdRumble = 0x00,
    SuperHapticMaglev = 0x01,
    RotorMotor = 0x02
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VibrationLevel : byte
{
    Weak = 0x00,
    Medium = 0x01,
    Strong = 0x02,
    Off = 0x04
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StickSensitivity
{
    Low50 = 50,
    Default100 = 100,
    High150 = 150
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DpadMode : byte
{
    EightWay = 0x00,
    FourWay = 0x01
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AbxyLayout : byte
{
    PcXbox = 0x00,
    NintendoSwitch = 0x01
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TurboMode
{
    Off = 0,
    SemiAuto = 1,
    FullAuto = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MotionAimLevel
{
    Off = 0,
    Low = 1,
    Medium = 2,
    High = 3
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StarRingLightMode : byte
{
    SolidOn = 0x00,
    JoystickFlow = 0x01,
    VibrationFlow = 0x02,
    TriggerFlow = 0x04,
    Off = 0x08
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LogoLedBank : byte
{
    Default = 0x00,
    Special = 0x01
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PaddleButtonTarget : byte
{
    None = 0x00,
    A = 0x02,
    B = 0x03,
    X = 0x04,
    Y = 0x05,
    DpadUp = 0x20,
    DpadDown = 0x21,
    DpadLeft = 0x22,
    DpadRight = 0x23,
    Minus = 0x25,
    Plus = 0x26,
    L = 0x2C,
    ZL = 0x2D,
    R = 0x2E,
    ZR = 0x2F,
    L3 = 0x30,
    R3 = 0x31
}

public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public (byte WireR, byte WireG, byte WireB) ToWireBytes() =>
        ((byte)(R / 3), (byte)(G / 3), (byte)(B / 3));

    public static RgbColor Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("RGB color cannot be empty.", nameof(text));

        var trimmed = text.Trim();
        if (trimmed.StartsWith('#'))
            trimmed = trimmed[1..];

        if (trimmed.Contains(','))
        {
            var parts = trimmed.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length != 3 ||
                !byte.TryParse(parts[0], out var cr) ||
                !byte.TryParse(parts[1], out var cg) ||
                !byte.TryParse(parts[2], out var cb))
            {
                throw new FormatException($"Invalid R,G,B color '{text}'. Expected #RRGGBB or R,G,B.");
            }
            return new RgbColor(cr, cg, cb);
        }

        if (trimmed.Length != 6 ||
            !byte.TryParse(trimmed[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) ||
            !byte.TryParse(trimmed[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) ||
            !byte.TryParse(trimmed[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            throw new FormatException($"Invalid hex color '{text}'. Expected #RRGGBB.");
        }

        return new RgbColor(r, g, b);
    }

    public override string ToString() => ToHex();
}

public sealed class Kk3MaxSettings
{
    public VibrationMode VibrationMode { get; set; } = VibrationMode.SuperHapticMaglev;
    public VibrationLevel VibrationLevel { get; set; } = VibrationLevel.Medium;

    public bool StickDeadzoneOn { get; set; } = true;
    public StickSensitivity LeftStickSensitivity { get; set; } = StickSensitivity.Default100;
    public StickSensitivity RightStickSensitivity { get; set; } = StickSensitivity.Default100;

    public DpadMode DpadMode { get; set; } = DpadMode.EightWay;
    public AbxyLayout AbxyLayout { get; set; } = AbxyLayout.PcXbox;

    public PaddleButtonTarget PaddleG1 { get; set; } = PaddleButtonTarget.None;
    public PaddleButtonTarget PaddleG2 { get; set; } = PaddleButtonTarget.None;
    public PaddleButtonTarget PaddleG3 { get; set; } = PaddleButtonTarget.None;
    public PaddleButtonTarget PaddleG4 { get; set; } = PaddleButtonTarget.None;

    public TurboMode TurboA { get; set; } = TurboMode.Off;
    public TurboMode TurboB { get; set; } = TurboMode.Off;
    public TurboMode TurboX { get; set; } = TurboMode.Off;
    public TurboMode TurboY { get; set; } = TurboMode.Off;
    public TurboMode TurboR { get; set; } = TurboMode.Off;
    public TurboMode TurboZR { get; set; } = TurboMode.Off;

    public MotionAimLevel MotionAimL { get; set; } = MotionAimLevel.Off;
    public MotionAimLevel MotionAimZL { get; set; } = MotionAimLevel.Off;

    public StarRingLightMode StarRingMode { get; set; } = StarRingLightMode.SolidOn;
    public RgbColor LeftRing50Color { get; set; } = new(255, 66, 66);
    public RgbColor LeftRing100Color { get; set; } = new(0, 194, 255);
    public RgbColor LeftRing150Color { get; set; } = new(46, 255, 97);
    public RgbColor RightRing50Color { get; set; } = new(255, 66, 66);
    public RgbColor RightRing100Color { get; set; } = new(0, 194, 255);
    public RgbColor RightRing150Color { get; set; } = new(46, 255, 97);

    public LogoLedBank LogoActiveBank { get; set; } = LogoLedBank.Default;
    public RgbColor LogoDefaultColor { get; set; } = new(255, 255, 255);
    public RgbColor LogoSpecialColor { get; set; } = new(0, 194, 255);

    public List<string> RawRegistersReceived { get; set; } = [];

    public Kk3MaxSettings Clone() => new()
    {
        VibrationMode = VibrationMode,
        VibrationLevel = VibrationLevel,
        StickDeadzoneOn = StickDeadzoneOn,
        LeftStickSensitivity = LeftStickSensitivity,
        RightStickSensitivity = RightStickSensitivity,
        DpadMode = DpadMode,
        AbxyLayout = AbxyLayout,
        PaddleG1 = PaddleG1,
        PaddleG2 = PaddleG2,
        PaddleG3 = PaddleG3,
        PaddleG4 = PaddleG4,
        TurboA = TurboA,
        TurboB = TurboB,
        TurboX = TurboX,
        TurboY = TurboY,
        TurboR = TurboR,
        TurboZR = TurboZR,
        MotionAimL = MotionAimL,
        MotionAimZL = MotionAimZL,
        StarRingMode = StarRingMode,
        LeftRing50Color = LeftRing50Color,
        LeftRing100Color = LeftRing100Color,
        LeftRing150Color = LeftRing150Color,
        RightRing50Color = RightRing50Color,
        RightRing100Color = RightRing100Color,
        RightRing150Color = RightRing150Color,
        LogoActiveBank = LogoActiveBank,
        LogoDefaultColor = LogoDefaultColor,
        LogoSpecialColor = LogoSpecialColor,
        RawRegistersReceived = [.. RawRegistersReceived]
    };
}
