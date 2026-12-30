namespace GuliKitConfigurator.Core.Model;

public sealed class SettingsPatch
{
    public VibrationMode? VibrationMode { get; set; }
    public VibrationLevel? VibrationLevel { get; set; }

    public bool? StickDeadzoneOn { get; set; }
    public StickSensitivity? LeftStickSensitivity { get; set; }
    public StickSensitivity? RightStickSensitivity { get; set; }

    public DpadMode? DpadMode { get; set; }
    public AbxyLayout? AbxyLayout { get; set; }

    public PaddleButtonTarget? PaddleG1 { get; set; }
    public PaddleButtonTarget? PaddleG2 { get; set; }
    public PaddleButtonTarget? PaddleG3 { get; set; }
    public PaddleButtonTarget? PaddleG4 { get; set; }

    public TurboMode? TurboA { get; set; }
    public TurboMode? TurboB { get; set; }
    public TurboMode? TurboX { get; set; }
    public TurboMode? TurboY { get; set; }
    public TurboMode? TurboR { get; set; }
    public TurboMode? TurboZR { get; set; }

    public MotionAimLevel? MotionAimL { get; set; }
    public MotionAimLevel? MotionAimZL { get; set; }

    public StarRingLightMode? StarRingMode { get; set; }
    public RgbColor? LeftRing50Color { get; set; }
    public RgbColor? LeftRing100Color { get; set; }
    public RgbColor? LeftRing150Color { get; set; }
    public RgbColor? RightRing50Color { get; set; }
    public RgbColor? RightRing100Color { get; set; }
    public RgbColor? RightRing150Color { get; set; }

    public LogoLedBank? LogoActiveBank { get; set; }
    public RgbColor? LogoDefaultColor { get; set; }
    public RgbColor? LogoSpecialColor { get; set; }

    public static SettingsPatch FromFullSettings(Kk3MaxSettings s) => new()
    {
        VibrationMode = s.VibrationMode,
        VibrationLevel = s.VibrationLevel,
        StickDeadzoneOn = s.StickDeadzoneOn,
        LeftStickSensitivity = s.LeftStickSensitivity,
        RightStickSensitivity = s.RightStickSensitivity,
        DpadMode = s.DpadMode,
        AbxyLayout = s.AbxyLayout,
        PaddleG1 = s.PaddleG1,
        PaddleG2 = s.PaddleG2,
        PaddleG3 = s.PaddleG3,
        PaddleG4 = s.PaddleG4,
        TurboA = s.TurboA,
        TurboB = s.TurboB,
        TurboX = s.TurboX,
        TurboY = s.TurboY,
        TurboR = s.TurboR,
        TurboZR = s.TurboZR,
        MotionAimL = s.MotionAimL,
        MotionAimZL = s.MotionAimZL,
        StarRingMode = s.StarRingMode,
        LeftRing50Color = s.LeftRing50Color,
        LeftRing100Color = s.LeftRing100Color,
        LeftRing150Color = s.LeftRing150Color,
        RightRing50Color = s.RightRing50Color,
        RightRing100Color = s.RightRing100Color,
        RightRing150Color = s.RightRing150Color,
        LogoActiveBank = s.LogoActiveBank,
        LogoDefaultColor = s.LogoDefaultColor,
        LogoSpecialColor = s.LogoSpecialColor
    };

    public static SettingsPatch Diff(Kk3MaxSettings baseline, Kk3MaxSettings desired)
    {
        var patch = new SettingsPatch();

        if (baseline.VibrationMode != desired.VibrationMode) patch.VibrationMode = desired.VibrationMode;
        if (baseline.VibrationLevel != desired.VibrationLevel) patch.VibrationLevel = desired.VibrationLevel;

        if (baseline.StickDeadzoneOn != desired.StickDeadzoneOn) patch.StickDeadzoneOn = desired.StickDeadzoneOn;
        if (baseline.LeftStickSensitivity != desired.LeftStickSensitivity) patch.LeftStickSensitivity = desired.LeftStickSensitivity;
        if (baseline.RightStickSensitivity != desired.RightStickSensitivity) patch.RightStickSensitivity = desired.RightStickSensitivity;

        if (baseline.DpadMode != desired.DpadMode) patch.DpadMode = desired.DpadMode;
        if (baseline.AbxyLayout != desired.AbxyLayout) patch.AbxyLayout = desired.AbxyLayout;

        if (baseline.PaddleG1 != desired.PaddleG1) patch.PaddleG1 = desired.PaddleG1;
        if (baseline.PaddleG2 != desired.PaddleG2) patch.PaddleG2 = desired.PaddleG2;
        if (baseline.PaddleG3 != desired.PaddleG3) patch.PaddleG3 = desired.PaddleG3;
        if (baseline.PaddleG4 != desired.PaddleG4) patch.PaddleG4 = desired.PaddleG4;

        if (baseline.TurboA != desired.TurboA) patch.TurboA = desired.TurboA;
        if (baseline.TurboB != desired.TurboB) patch.TurboB = desired.TurboB;
        if (baseline.TurboX != desired.TurboX) patch.TurboX = desired.TurboX;
        if (baseline.TurboY != desired.TurboY) patch.TurboY = desired.TurboY;
        if (baseline.TurboR != desired.TurboR) patch.TurboR = desired.TurboR;
        if (baseline.TurboZR != desired.TurboZR) patch.TurboZR = desired.TurboZR;

        if (baseline.MotionAimL != desired.MotionAimL) patch.MotionAimL = desired.MotionAimL;
        if (baseline.MotionAimZL != desired.MotionAimZL) patch.MotionAimZL = desired.MotionAimZL;

        if (baseline.StarRingMode != desired.StarRingMode) patch.StarRingMode = desired.StarRingMode;
        if (!SameWireRgb(baseline.LeftRing50Color, desired.LeftRing50Color)) patch.LeftRing50Color = desired.LeftRing50Color;
        if (!SameWireRgb(baseline.LeftRing100Color, desired.LeftRing100Color)) patch.LeftRing100Color = desired.LeftRing100Color;
        if (!SameWireRgb(baseline.LeftRing150Color, desired.LeftRing150Color)) patch.LeftRing150Color = desired.LeftRing150Color;
        if (!SameWireRgb(baseline.RightRing50Color, desired.RightRing50Color)) patch.RightRing50Color = desired.RightRing50Color;
        if (!SameWireRgb(baseline.RightRing100Color, desired.RightRing100Color)) patch.RightRing100Color = desired.RightRing100Color;
        if (!SameWireRgb(baseline.RightRing150Color, desired.RightRing150Color)) patch.RightRing150Color = desired.RightRing150Color;

        if (baseline.LogoActiveBank != desired.LogoActiveBank) patch.LogoActiveBank = desired.LogoActiveBank;
        if (!SameWireRgb(baseline.LogoDefaultColor, desired.LogoDefaultColor)) patch.LogoDefaultColor = desired.LogoDefaultColor;
        if (!SameWireRgb(baseline.LogoSpecialColor, desired.LogoSpecialColor)) patch.LogoSpecialColor = desired.LogoSpecialColor;

        return patch;
    }

    private static bool SameWireRgb(RgbColor a, RgbColor b) =>
        a.ToWireBytes() == b.ToWireBytes();
}
