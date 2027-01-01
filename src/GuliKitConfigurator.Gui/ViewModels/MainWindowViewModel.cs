using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Threading;
using GuliKitConfigurator.Core.Model;
using GuliKitConfigurator.Core.Protocol;
using GuliKitConfigurator.Core.Transport;

namespace GuliKitConfigurator.Gui.ViewModels;

public sealed record DeviceListItem(
    GamepadCandidateInfo Candidate,
    ControllerIdentity? Identity,
    RumbleScaleMode ScaleMode)
{
    public string ConnectionLabel =>
        Candidate.IsWireless switch
        {
            false => "USB / Wired",
            true => Identity?.Transport == ConnectionTransport.Bluetooth ? "Bluetooth" : "Wireless",
            null => Identity?.Transport == ConnectionTransport.Bluetooth ? "Bluetooth" : "USB / 2.4G"
        };

    public string DisplayLabel =>
        Identity is not null
            ? $"{Candidate.Id} — {Identity.Model.ToDisplayName()} ({Identity.FormattedVersion}, {ConnectionLabel})"
            : $"{Candidate.Id} — {Candidate.DisplayName} (Unverified)";

    public override string ToString() => DisplayLabel;
}

public sealed class MainWindowViewModel : ObservableObject
{
    private readonly GuliKitProtocolClient _client;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    private Kk3MaxSettings? _lastSyncedBaseline;
    private bool _isBusy;
    private bool _factoryResetArmed;
    private string _statusMessage = "Ready. Click 'Scan Devices' to detect your GuliKit controller.";
    private string _filteredDevicesSummary = "";
    private DeviceListItem? _selectedDevice;

    public MainWindowViewModel(GuliKitProtocolClient? client = null)
    {
        _client = client ?? new GuliKitProtocolClient();

        ScanDevicesCommand = new AsyncRelayCommand(ScanDevicesAsync, () => !IsBusy, HandleError);
        ReadSettingsCommand = new AsyncRelayCommand(ReadFromControllerAsync, () => !IsBusy && SelectedDevice is not null, HandleError);
        ApplyModifiedCommand = new AsyncRelayCommand(ApplyModifiedAsync, () => !IsBusy && SelectedDevice is not null, HandleError);
        WriteFullCommand = new AsyncRelayCommand(WriteFullProfileAsync, () => !IsBusy && SelectedDevice is not null, HandleError);
        QuickFixRumbleCommand = new AsyncRelayCommand(QuickFixRumbleAsync, () => !IsBusy && SelectedDevice is not null, HandleError);
        FactoryResetCommand = new AsyncRelayCommand(FactoryResetStepAsync, () => !IsBusy && SelectedDevice is not null, HandleError);

        ClearAllPaddlesCommand = new RelayCommand(ClearAllPaddles, () => !IsBusy);
        ClearAllTurboCommand = new RelayCommand(ClearAllTurbo, () => !IsBusy);
        ResetDefaultColorsCommand = new RelayCommand(ResetDefaultColors, () => !IsBusy);

        LoadSettingsIntoEditor(new Kk3MaxSettings(), markAsBaseline: false);
    }

    public ObservableCollection<DeviceListItem> Devices { get; } = [];
    public ObservableCollection<string> ActivityLog { get; } = [];

    public AsyncRelayCommand ScanDevicesCommand { get; }
    public AsyncRelayCommand ReadSettingsCommand { get; }
    public AsyncRelayCommand ApplyModifiedCommand { get; }
    public AsyncRelayCommand WriteFullCommand { get; }
    public AsyncRelayCommand QuickFixRumbleCommand { get; }
    public AsyncRelayCommand FactoryResetCommand { get; }

    public RelayCommand ClearAllPaddlesCommand { get; }
    public RelayCommand ClearAllTurboCommand { get; }
    public RelayCommand ResetDefaultColorsCommand { get; }

    // Option catalogs (instance accessors backed by static arrays for compiled-binding friendliness)
    private static readonly IReadOnlyList<OptionChoice<VibrationMode>> s_vibrationModeOptions =
    [
        new(VibrationMode.SuperHapticMaglev, "Super Haptic (Maglev — Default)"),
        new(VibrationMode.HdRumble, "HD Rumble"),
        new(VibrationMode.RotorMotor, "Rotor Motor")
    ];
    public IReadOnlyList<OptionChoice<VibrationMode>> VibrationModeOptions => s_vibrationModeOptions;

    private static readonly IReadOnlyList<OptionChoice<VibrationLevel>> s_vibrationLevelOptions =
    [
        new(VibrationLevel.Off, "Off (Disabled)"),
        new(VibrationLevel.Weak, "Weak (Level 1)"),
        new(VibrationLevel.Medium, "Medium (Level 2 — Default)"),
        new(VibrationLevel.Strong, "Strong (Level 3)")
    ];
    public IReadOnlyList<OptionChoice<VibrationLevel>> VibrationLevelOptions => s_vibrationLevelOptions;

    private static readonly IReadOnlyList<OptionChoice<VibrationLevel>> s_quickRumbleRestoreOptions =
    [
        new(VibrationLevel.Weak, "Weak"),
        new(VibrationLevel.Medium, "Medium"),
        new(VibrationLevel.Strong, "Strong")
    ];
    public IReadOnlyList<OptionChoice<VibrationLevel>> QuickRumbleRestoreOptions => s_quickRumbleRestoreOptions;

    private static readonly IReadOnlyList<OptionChoice<StickSensitivity>> s_stickSensitivityOptions =
    [
        new(StickSensitivity.Low50, "50% (Low Precision)"),
        new(StickSensitivity.Default100, "100% (Linear — Default)"),
        new(StickSensitivity.High150, "150% (Fast Response)")
    ];
    public IReadOnlyList<OptionChoice<StickSensitivity>> StickSensitivityOptions => s_stickSensitivityOptions;

    private static readonly IReadOnlyList<OptionChoice<DpadMode>> s_dpadModeOptions =
    [
        new(DpadMode.EightWay, "8-Way (Diagonals Enabled — Default)"),
        new(DpadMode.FourWay, "4-Way (Cardinals Only)")
    ];
    public IReadOnlyList<OptionChoice<DpadMode>> DpadModeOptions => s_dpadModeOptions;

    private static readonly IReadOnlyList<OptionChoice<AbxyLayout>> s_abxyLayoutOptions =
    [
        new(AbxyLayout.PcXbox, "PC / Xbox (A=South, B=East — Default)"),
        new(AbxyLayout.NintendoSwitch, "Nintendo Switch Swap (B=South, A=East)")
    ];
    public IReadOnlyList<OptionChoice<AbxyLayout>> AbxyLayoutOptions => s_abxyLayoutOptions;

    private static readonly IReadOnlyList<OptionChoice<PaddleButtonTarget>> s_paddleTargetOptions =
    [
        new(PaddleButtonTarget.None, "Unmapped (Off)"),
        new(PaddleButtonTarget.A, "A"),
        new(PaddleButtonTarget.B, "B"),
        new(PaddleButtonTarget.X, "X"),
        new(PaddleButtonTarget.Y, "Y"),
        new(PaddleButtonTarget.DpadUp, "D-Pad Up"),
        new(PaddleButtonTarget.DpadDown, "D-Pad Down"),
        new(PaddleButtonTarget.DpadLeft, "D-Pad Left"),
        new(PaddleButtonTarget.DpadRight, "D-Pad Right"),
        new(PaddleButtonTarget.L, "L (LB / L1)"),
        new(PaddleButtonTarget.ZL, "ZL (LT / L2)"),
        new(PaddleButtonTarget.R, "R (RB / R1)"),
        new(PaddleButtonTarget.ZR, "ZR (RT / R2)"),
        new(PaddleButtonTarget.L3, "L3 (Left Stick Click)"),
        new(PaddleButtonTarget.R3, "R3 (Right Stick Click)"),
        new(PaddleButtonTarget.Minus, "- (View / Back / SUB)"),
        new(PaddleButtonTarget.Plus, "+ (Menu / Start / ADD)")
    ];
    public IReadOnlyList<OptionChoice<PaddleButtonTarget>> PaddleTargetOptions => s_paddleTargetOptions;

    private static readonly IReadOnlyList<OptionChoice<TurboMode>> s_turboModeOptions =
    [
        new(TurboMode.Off, "Off"),
        new(TurboMode.SemiAuto, "Semi-Auto (Hold to Rapid-Fire)"),
        new(TurboMode.FullAuto, "Full-Auto (Toggle Rapid-Fire)")
    ];
    public IReadOnlyList<OptionChoice<TurboMode>> TurboModeOptions => s_turboModeOptions;

    private static readonly IReadOnlyList<OptionChoice<MotionAimLevel>> s_motionAimOptions =
    [
        new(MotionAimLevel.Off, "Off"),
        new(MotionAimLevel.Low, "Low Sensitivity (1)"),
        new(MotionAimLevel.Medium, "Medium Sensitivity (2)"),
        new(MotionAimLevel.High, "High Sensitivity (3)")
    ];
    public IReadOnlyList<OptionChoice<MotionAimLevel>> MotionAimOptions => s_motionAimOptions;

    private static readonly IReadOnlyList<OptionChoice<StarRingLightMode>> s_starRingModeOptions =
    [
        new(StarRingLightMode.SolidOn, "Solid On (Per-Sensitivity Color — Default)"),
        new(StarRingLightMode.JoystickFlow, "Joystick Tracing Flow"),
        new(StarRingLightMode.VibrationFlow, "Vibration Reactive Flow"),
        new(StarRingLightMode.TriggerFlow, "Trigger Reactive Flow"),
        new(StarRingLightMode.Off, "Off")
    ];
    public IReadOnlyList<OptionChoice<StarRingLightMode>> StarRingModeOptions => s_starRingModeOptions;

    private static readonly IReadOnlyList<OptionChoice<LogoLedBank>> s_logoBankOptions =
    [
        new(LogoLedBank.Default, "Default State Bank"),
        new(LogoLedBank.Special, "Special-Feature Active Bank")
    ];
    public IReadOnlyList<OptionChoice<LogoLedBank>> LogoBankOptions => s_logoBankOptions;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
                RefreshCommandStates();
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string FilteredDevicesSummary
    {
        get => _filteredDevicesSummary;
        private set => SetProperty(ref _filteredDevicesSummary, value);
    }

    public DeviceListItem? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (SetProperty(ref _selectedDevice, value))
            {
                _factoryResetArmed = false;
                OnPropertyChanged(nameof(FactoryResetButtonLabel));
                OnPropertyChanged(nameof(ConnectedBadgeText));
                RefreshCommandStates();
            }
        }
    }

    public string ConnectedBadgeText =>
        SelectedDevice?.Identity is { } id
            ? $"{id.Model.ToDisplayName()} • {id.FormattedVersion} [0x{id.RawVersionByte:X2}] • {SelectedDevice.ConnectionLabel}"
            : "No verified GuliKit controller selected";

    public string FactoryResetButtonLabel =>
        _factoryResetArmed ? "⚠ Click Again to Confirm Reset" : "Factory Reset Controller";

    private OptionChoice<VibrationLevel> _quickRumbleTarget = s_quickRumbleRestoreOptions[1]; // Medium
    public OptionChoice<VibrationLevel> QuickRumbleTarget
    {
        get => _quickRumbleTarget;
        set => SetProperty(ref _quickRumbleTarget, value);
    }

    // Editor bound selections
    private OptionChoice<VibrationMode> _selectedVibrationMode = s_vibrationModeOptions[0];
    public OptionChoice<VibrationMode> SelectedVibrationMode
    {
        get => _selectedVibrationMode;
        set { if (SetProperty(ref _selectedVibrationMode, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<VibrationLevel> _selectedVibrationLevel = s_vibrationLevelOptions[2];
    public OptionChoice<VibrationLevel> SelectedVibrationLevel
    {
        get => _selectedVibrationLevel;
        set { if (SetProperty(ref _selectedVibrationLevel, value)) NotifyPendingDiffChanged(); }
    }

    private bool _stickDeadzoneOn = true;
    public bool StickDeadzoneOn
    {
        get => _stickDeadzoneOn;
        set { if (SetProperty(ref _stickDeadzoneOn, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<StickSensitivity> _selectedLeftSens = s_stickSensitivityOptions[1];
    public OptionChoice<StickSensitivity> SelectedLeftSens
    {
        get => _selectedLeftSens;
        set { if (SetProperty(ref _selectedLeftSens, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<StickSensitivity> _selectedRightSens = s_stickSensitivityOptions[1];
    public OptionChoice<StickSensitivity> SelectedRightSens
    {
        get => _selectedRightSens;
        set { if (SetProperty(ref _selectedRightSens, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<DpadMode> _selectedDpadMode = s_dpadModeOptions[0];
    public OptionChoice<DpadMode> SelectedDpadMode
    {
        get => _selectedDpadMode;
        set { if (SetProperty(ref _selectedDpadMode, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<AbxyLayout> _selectedAbxyLayout = s_abxyLayoutOptions[0];
    public OptionChoice<AbxyLayout> SelectedAbxyLayout
    {
        get => _selectedAbxyLayout;
        set { if (SetProperty(ref _selectedAbxyLayout, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<PaddleButtonTarget> _selectedG1 = s_paddleTargetOptions[0];
    public OptionChoice<PaddleButtonTarget> SelectedG1
    {
        get => _selectedG1;
        set { if (SetProperty(ref _selectedG1, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<PaddleButtonTarget> _selectedG2 = s_paddleTargetOptions[0];
    public OptionChoice<PaddleButtonTarget> SelectedG2
    {
        get => _selectedG2;
        set { if (SetProperty(ref _selectedG2, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<PaddleButtonTarget> _selectedG3 = s_paddleTargetOptions[0];
    public OptionChoice<PaddleButtonTarget> SelectedG3
    {
        get => _selectedG3;
        set { if (SetProperty(ref _selectedG3, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<PaddleButtonTarget> _selectedG4 = s_paddleTargetOptions[0];
    public OptionChoice<PaddleButtonTarget> SelectedG4
    {
        get => _selectedG4;
        set { if (SetProperty(ref _selectedG4, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<TurboMode> _selectedTurboA = s_turboModeOptions[0];
    public OptionChoice<TurboMode> SelectedTurboA
    {
        get => _selectedTurboA;
        set { if (SetProperty(ref _selectedTurboA, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<TurboMode> _selectedTurboB = s_turboModeOptions[0];
    public OptionChoice<TurboMode> SelectedTurboB
    {
        get => _selectedTurboB;
        set { if (SetProperty(ref _selectedTurboB, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<TurboMode> _selectedTurboX = s_turboModeOptions[0];
    public OptionChoice<TurboMode> SelectedTurboX
    {
        get => _selectedTurboX;
        set { if (SetProperty(ref _selectedTurboX, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<TurboMode> _selectedTurboY = s_turboModeOptions[0];
    public OptionChoice<TurboMode> SelectedTurboY
    {
        get => _selectedTurboY;
        set { if (SetProperty(ref _selectedTurboY, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<TurboMode> _selectedTurboR = s_turboModeOptions[0];
    public OptionChoice<TurboMode> SelectedTurboR
    {
        get => _selectedTurboR;
        set { if (SetProperty(ref _selectedTurboR, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<TurboMode> _selectedTurboZR = s_turboModeOptions[0];
    public OptionChoice<TurboMode> SelectedTurboZR
    {
        get => _selectedTurboZR;
        set { if (SetProperty(ref _selectedTurboZR, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<MotionAimLevel> _selectedAimL = s_motionAimOptions[0];
    public OptionChoice<MotionAimLevel> SelectedAimL
    {
        get => _selectedAimL;
        set { if (SetProperty(ref _selectedAimL, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<MotionAimLevel> _selectedAimZL = s_motionAimOptions[0];
    public OptionChoice<MotionAimLevel> SelectedAimZL
    {
        get => _selectedAimZL;
        set { if (SetProperty(ref _selectedAimZL, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<StarRingLightMode> _selectedRingMode = s_starRingModeOptions[0];
    public OptionChoice<StarRingLightMode> SelectedRingMode
    {
        get => _selectedRingMode;
        set { if (SetProperty(ref _selectedRingMode, value)) NotifyPendingDiffChanged(); }
    }

    private OptionChoice<LogoLedBank> _selectedLogoBank = s_logoBankOptions[0];
    public OptionChoice<LogoLedBank> SelectedLogoBank
    {
        get => _selectedLogoBank;
        set { if (SetProperty(ref _selectedLogoBank, value)) NotifyPendingDiffChanged(); }
    }

    // RGB Colors
    private Color _leftRing50Color = Color.FromRgb(255, 66, 66);
    public Color LeftRing50Color
    {
        get => _leftRing50Color;
        set { if (SetProperty(ref _leftRing50Color, value)) { OnPropertyChanged(nameof(LeftRing50Hex)); NotifyPendingDiffChanged(); } }
    }
    public string LeftRing50Hex
    {
        get => ToHex(_leftRing50Color);
        set { if (TryParseAvaloniaColor(value, out var c)) LeftRing50Color = c; }
    }

    private Color _leftRing100Color = Color.FromRgb(0, 194, 255);
    public Color LeftRing100Color
    {
        get => _leftRing100Color;
        set { if (SetProperty(ref _leftRing100Color, value)) { OnPropertyChanged(nameof(LeftRing100Hex)); NotifyPendingDiffChanged(); } }
    }
    public string LeftRing100Hex
    {
        get => ToHex(_leftRing100Color);
        set { if (TryParseAvaloniaColor(value, out var c)) LeftRing100Color = c; }
    }

    private Color _leftRing150Color = Color.FromRgb(46, 255, 97);
    public Color LeftRing150Color
    {
        get => _leftRing150Color;
        set { if (SetProperty(ref _leftRing150Color, value)) { OnPropertyChanged(nameof(LeftRing150Hex)); NotifyPendingDiffChanged(); } }
    }
    public string LeftRing150Hex
    {
        get => ToHex(_leftRing150Color);
        set { if (TryParseAvaloniaColor(value, out var c)) LeftRing150Color = c; }
    }

    private Color _rightRing50Color = Color.FromRgb(255, 66, 66);
    public Color RightRing50Color
    {
        get => _rightRing50Color;
        set { if (SetProperty(ref _rightRing50Color, value)) { OnPropertyChanged(nameof(RightRing50Hex)); NotifyPendingDiffChanged(); } }
    }
    public string RightRing50Hex
    {
        get => ToHex(_rightRing50Color);
        set { if (TryParseAvaloniaColor(value, out var c)) RightRing50Color = c; }
    }

    private Color _rightRing100Color = Color.FromRgb(0, 194, 255);
    public Color RightRing100Color
    {
        get => _rightRing100Color;
        set { if (SetProperty(ref _rightRing100Color, value)) { OnPropertyChanged(nameof(RightRing100Hex)); NotifyPendingDiffChanged(); } }
    }
    public string RightRing100Hex
    {
        get => ToHex(_rightRing100Color);
        set { if (TryParseAvaloniaColor(value, out var c)) RightRing100Color = c; }
    }

    private Color _rightRing150Color = Color.FromRgb(46, 255, 97);
    public Color RightRing150Color
    {
        get => _rightRing150Color;
        set { if (SetProperty(ref _rightRing150Color, value)) { OnPropertyChanged(nameof(RightRing150Hex)); NotifyPendingDiffChanged(); } }
    }
    public string RightRing150Hex
    {
        get => ToHex(_rightRing150Color);
        set { if (TryParseAvaloniaColor(value, out var c)) RightRing150Color = c; }
    }

    private Color _logoDefaultColor = Color.FromRgb(255, 255, 255);
    public Color LogoDefaultColor
    {
        get => _logoDefaultColor;
        set { if (SetProperty(ref _logoDefaultColor, value)) { OnPropertyChanged(nameof(LogoDefaultHex)); NotifyPendingDiffChanged(); } }
    }
    public string LogoDefaultHex
    {
        get => ToHex(_logoDefaultColor);
        set { if (TryParseAvaloniaColor(value, out var c)) LogoDefaultColor = c; }
    }

    private Color _logoSpecialColor = Color.FromRgb(0, 194, 255);
    public Color LogoSpecialColor
    {
        get => _logoSpecialColor;
        set { if (SetProperty(ref _logoSpecialColor, value)) { OnPropertyChanged(nameof(LogoSpecialHex)); NotifyPendingDiffChanged(); } }
    }
    public string LogoSpecialHex
    {
        get => ToHex(_logoSpecialColor);
        set { if (TryParseAvaloniaColor(value, out var c)) LogoSpecialColor = c; }
    }

    public string PendingChangesSummary
    {
        get
        {
            if (_lastSyncedBaseline is null)
                return "Not read from controller yet";

            var diff = SettingsPatch.Diff(_lastSyncedBaseline, BuildCurrentSettings());
            int count = RegisterCodec.EncodePatch(diff).Count;
            return count == 0
                ? "In sync with controller (0 pending register changes)"
                : $"{count} pending register command(s) ready to apply";
        }
    }

    public async Task ScanDevicesAsync()
    {
        IsBusy = true;
        _factoryResetArmed = false;
        OnPropertyChanged(nameof(FactoryResetButtonLabel));

        try
        {
            StatusMessage = "Scanning gamepads and probing GuliKit handshake...";
            Log("Scanning connected gamepads...");

            var all = await Task.Run(() => _client.Backend.EnumerateCandidates(includeFiltered: true));
            var filtered = all.Where(c => c.IsFilteredOut).ToList();
            var eligible = all.Where(c => !c.IsFilteredOut).ToList();

            FilteredDevicesSummary = filtered.Count > 0
                ? $"Ignored {filtered.Count} blocked/non-gamepad HID device(s) ({string.Join(", ", filtered.Select(f => f.VidPidFormatted))})"
                : "No blocked non-gamepad HID collisions detected";

            foreach (var f in filtered)
                Log($"Filtered out {f.Id}: {f.FilterReason}");

            var found = new List<DeviceListItem>();
            foreach (var candidate in eligible)
            {
                var (id, scale, post) = await Task.Run(() => _client.ProbeIdentityAsync(candidate, Log));
                if (id is not null)
                {
                    found.Add(new DeviceListItem(candidate, id, scale));
                    Log($"Verified {id.Model.ToDisplayName()} ({id.FormattedVersion}) on {candidate.Id} [post-exit LT/RT=0x{post.Lt:X2}/0x{post.Rt:X2}]");
                }
            }

            Devices.Clear();
            foreach (var item in found)
                Devices.Add(item);

            SelectedDevice = Devices.FirstOrDefault();

            if (SelectedDevice is not null)
            {
                StatusMessage = $"Connected to {SelectedDevice.DisplayLabel}. Reading current settings...";
                IsBusy = false; // Allow ReadFromControllerAsync to take over cleanly
                await ReadFromControllerAsync();
            }
            else
            {
                StatusMessage = eligible.Count == 0
                    ? "No XInput/evdev gamepads detected. Check USB/2.4G/Bluetooth connection."
                    : $"Scanned {eligible.Count} gamepad(s), none responded (requires KK3 firmware V5.5+ in Windows/XInput mode).";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ReadFromControllerAsync()
    {
        if (SelectedDevice is null)
            return;

        IsBusy = true;
        _factoryResetArmed = false;
        OnPropertyChanged(nameof(FactoryResetButtonLabel));

        try
        {
            var target = SelectedDevice;
            StatusMessage = $"Reading all settings from {target.Candidate.Id}...";
            var res = await Task.Run(() => _client.ReadAllSettingsAsync(target.Candidate, Log));

            // Refresh identity/scale in case version/mode changed
            var updatedItem = new DeviceListItem(target.Candidate, res.Identity, res.ScaleMode);
            int idx = Devices.IndexOf(target);
            if (idx >= 0)
                Devices[idx] = updatedItem;
            SelectedDevice = updatedItem;

            LoadSettingsIntoEditor(res.Settings, markAsBaseline: true);
            StatusMessage =
                $"Read {res.Settings.RawRegistersReceived.Count} registers from {res.Identity.Model.ToDisplayName()} " +
                $"({res.Identity.FormattedVersion}) in {res.Elapsed.TotalMilliseconds:F0} ms.";
            Log(StatusMessage);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ApplyModifiedAsync()
    {
        if (SelectedDevice is null)
            return;

        var desired = BuildCurrentSettings();
        var patch = _lastSyncedBaseline is not null
            ? SettingsPatch.Diff(_lastSyncedBaseline, desired)
            : SettingsPatch.FromFullSettings(desired);

        var encoded = RegisterCodec.EncodePatch(patch);
        if (encoded.Count == 0)
        {
            StatusMessage = "No modified settings to write (already in sync).";
            return;
        }

        IsBusy = true;
        try
        {
            var target = SelectedDevice;
            StatusMessage = $"Writing {encoded.Count} modified register command(s) to {target.Candidate.Id}...";
            var res = await Task.Run(() => _client.WritePatchAsync(target.Candidate, patch, target.ScaleMode, Log));

            _lastSyncedBaseline = desired.Clone();
            NotifyPendingDiffChanged();

            StatusMessage = $"Applied {res.CommandsSent} register update(s) in {res.Elapsed.TotalMilliseconds:F0} ms.";
            Log(StatusMessage);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task WriteFullProfileAsync()
    {
        if (SelectedDevice is null)
            return;

        var desired = BuildCurrentSettings();
        var patch = SettingsPatch.FromFullSettings(desired);

        IsBusy = true;
        try
        {
            var target = SelectedDevice;
            StatusMessage = $"Writing full profile to {target.Candidate.Id}...";
            var res = await Task.Run(() => _client.WritePatchAsync(target.Candidate, patch, target.ScaleMode, Log));

            _lastSyncedBaseline = desired.Clone();
            NotifyPendingDiffChanged();

            StatusMessage = $"Wrote full profile ({res.CommandsSent} register commands) in {res.Elapsed.TotalMilliseconds:F0} ms.";
            Log(StatusMessage);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task QuickFixRumbleAsync()
    {
        if (SelectedDevice is null)
            return;

        var level = QuickRumbleTarget.Value;
        IsBusy = true;
        try
        {
            var target = SelectedDevice;
            StatusMessage = $"Re-enabling vibration ({level}) on {target.Candidate.Id}...";
            var res = await Task.Run(() =>
                _client.RestoreRumbleAsync(target.Candidate, level, mode: null, knownScale: target.ScaleMode, log: Log));

            SelectedVibrationLevel = PickOption(VibrationLevelOptions, level);
            if (_lastSyncedBaseline is not null)
                _lastSyncedBaseline.VibrationLevel = level;
            NotifyPendingDiffChanged();

            StatusMessage = $"Rumble restored to {level} on {target.Candidate.Id} in {res.Elapsed.TotalMilliseconds:F0} ms.";
            Log(StatusMessage);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task FactoryResetStepAsync()
    {
        if (SelectedDevice is null)
            return;

        if (!_factoryResetArmed)
        {
            _factoryResetArmed = true;
            OnPropertyChanged(nameof(FactoryResetButtonLabel));
            StatusMessage = "Factory reset armed: click the reset button a second time to wipe all controller settings to defaults.";
            return;
        }

        _factoryResetArmed = false;
        OnPropertyChanged(nameof(FactoryResetButtonLabel));

        IsBusy = true;
        try
        {
            var target = SelectedDevice;
            StatusMessage = $"Sending Factory Reset (0x0F, 0x00) to {target.Candidate.Id}...";
            var res = await Task.Run(() => _client.FactoryResetAsync(target.Candidate, target.ScaleMode, Log));
            Log($"Factory reset sent in {res.Elapsed.TotalMilliseconds:F0} ms. Reading back defaults...");
            await Task.Delay(150);
            IsBusy = false;
            await ReadFromControllerAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExportProfileToFileAsync(string path)
    {
        var doc = BuildCurrentSettings();
        doc.RawRegistersReceived.Clear();
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(doc, _jsonOptions));
        StatusMessage = $"Exported profile JSON to {path}";
        Log(StatusMessage);
    }

    public async Task ImportProfileFromFileAsync(string path)
    {
        var json = await File.ReadAllTextAsync(path);
        var loaded = JsonSerializer.Deserialize<Kk3MaxSettings>(json, _jsonOptions)
            ?? throw new InvalidOperationException("Invalid profile JSON.");

        LoadSettingsIntoEditor(loaded, markAsBaseline: false);
        StatusMessage = $"Loaded profile from {Path.GetFileName(path)}. Click 'Apply Modified' or 'Write Full Profile' to commit.";
        Log(StatusMessage);
    }

    public Kk3MaxSettings BuildCurrentSettings() => new()
    {
        VibrationMode = SelectedVibrationMode.Value,
        VibrationLevel = SelectedVibrationLevel.Value,
        StickDeadzoneOn = StickDeadzoneOn,
        LeftStickSensitivity = SelectedLeftSens.Value,
        RightStickSensitivity = SelectedRightSens.Value,
        DpadMode = SelectedDpadMode.Value,
        AbxyLayout = SelectedAbxyLayout.Value,
        PaddleG1 = SelectedG1.Value,
        PaddleG2 = SelectedG2.Value,
        PaddleG3 = SelectedG3.Value,
        PaddleG4 = SelectedG4.Value,
        TurboA = SelectedTurboA.Value,
        TurboB = SelectedTurboB.Value,
        TurboX = SelectedTurboX.Value,
        TurboY = SelectedTurboY.Value,
        TurboR = SelectedTurboR.Value,
        TurboZR = SelectedTurboZR.Value,
        MotionAimL = SelectedAimL.Value,
        MotionAimZL = SelectedAimZL.Value,
        StarRingMode = SelectedRingMode.Value,
        LeftRing50Color = ToRgb(LeftRing50Color),
        LeftRing100Color = ToRgb(LeftRing100Color),
        LeftRing150Color = ToRgb(LeftRing150Color),
        RightRing50Color = ToRgb(RightRing50Color),
        RightRing100Color = ToRgb(RightRing100Color),
        RightRing150Color = ToRgb(RightRing150Color),
        LogoActiveBank = SelectedLogoBank.Value,
        LogoDefaultColor = ToRgb(LogoDefaultColor),
        LogoSpecialColor = ToRgb(LogoSpecialColor)
    };

    public void LoadSettingsIntoEditor(Kk3MaxSettings s, bool markAsBaseline)
    {
        SelectedVibrationMode = PickOption(VibrationModeOptions, s.VibrationMode);
        SelectedVibrationLevel = PickOption(VibrationLevelOptions, s.VibrationLevel);
        StickDeadzoneOn = s.StickDeadzoneOn;
        SelectedLeftSens = PickOption(StickSensitivityOptions, s.LeftStickSensitivity);
        SelectedRightSens = PickOption(StickSensitivityOptions, s.RightStickSensitivity);
        SelectedDpadMode = PickOption(DpadModeOptions, s.DpadMode);
        SelectedAbxyLayout = PickOption(AbxyLayoutOptions, s.AbxyLayout);

        SelectedG1 = PickOption(PaddleTargetOptions, s.PaddleG1);
        SelectedG2 = PickOption(PaddleTargetOptions, s.PaddleG2);
        SelectedG3 = PickOption(PaddleTargetOptions, s.PaddleG3);
        SelectedG4 = PickOption(PaddleTargetOptions, s.PaddleG4);

        SelectedTurboA = PickOption(TurboModeOptions, s.TurboA);
        SelectedTurboB = PickOption(TurboModeOptions, s.TurboB);
        SelectedTurboX = PickOption(TurboModeOptions, s.TurboX);
        SelectedTurboY = PickOption(TurboModeOptions, s.TurboY);
        SelectedTurboR = PickOption(TurboModeOptions, s.TurboR);
        SelectedTurboZR = PickOption(TurboModeOptions, s.TurboZR);

        SelectedAimL = PickOption(MotionAimOptions, s.MotionAimL);
        SelectedAimZL = PickOption(MotionAimOptions, s.MotionAimZL);

        SelectedRingMode = PickOption(StarRingModeOptions, s.StarRingMode);
        LeftRing50Color = ToAvalonia(s.LeftRing50Color);
        LeftRing100Color = ToAvalonia(s.LeftRing100Color);
        LeftRing150Color = ToAvalonia(s.LeftRing150Color);
        RightRing50Color = ToAvalonia(s.RightRing50Color);
        RightRing100Color = ToAvalonia(s.RightRing100Color);
        RightRing150Color = ToAvalonia(s.RightRing150Color);

        SelectedLogoBank = PickOption(LogoBankOptions, s.LogoActiveBank);
        LogoDefaultColor = ToAvalonia(s.LogoDefaultColor);
        LogoSpecialColor = ToAvalonia(s.LogoSpecialColor);

        if (markAsBaseline)
            _lastSyncedBaseline = s.Clone();

        NotifyPendingDiffChanged();
    }

    private void ClearAllPaddles()
    {
        SelectedG1 = PaddleTargetOptions[0];
        SelectedG2 = PaddleTargetOptions[0];
        SelectedG3 = PaddleTargetOptions[0];
        SelectedG4 = PaddleTargetOptions[0];
    }

    private void ClearAllTurbo()
    {
        SelectedTurboA = TurboModeOptions[0];
        SelectedTurboB = TurboModeOptions[0];
        SelectedTurboX = TurboModeOptions[0];
        SelectedTurboY = TurboModeOptions[0];
        SelectedTurboR = TurboModeOptions[0];
        SelectedTurboZR = TurboModeOptions[0];
    }

    private void ResetDefaultColors()
    {
        var defaults = new Kk3MaxSettings();
        LeftRing50Color = ToAvalonia(defaults.LeftRing50Color);
        LeftRing100Color = ToAvalonia(defaults.LeftRing100Color);
        LeftRing150Color = ToAvalonia(defaults.LeftRing150Color);
        RightRing50Color = ToAvalonia(defaults.RightRing50Color);
        RightRing100Color = ToAvalonia(defaults.RightRing100Color);
        RightRing150Color = ToAvalonia(defaults.RightRing150Color);
        LogoDefaultColor = ToAvalonia(defaults.LogoDefaultColor);
        LogoSpecialColor = ToAvalonia(defaults.LogoSpecialColor);
    }

    private void NotifyPendingDiffChanged() =>
        OnPropertyChanged(nameof(PendingChangesSummary));

    private void RefreshCommandStates()
    {
        ScanDevicesCommand.NotifyCanExecuteChanged();
        ReadSettingsCommand.NotifyCanExecuteChanged();
        ApplyModifiedCommand.NotifyCanExecuteChanged();
        WriteFullCommand.NotifyCanExecuteChanged();
        QuickFixRumbleCommand.NotifyCanExecuteChanged();
        FactoryResetCommand.NotifyCanExecuteChanged();
        ClearAllPaddlesCommand.NotifyCanExecuteChanged();
        ClearAllTurboCommand.NotifyCanExecuteChanged();
        ResetDefaultColorsCommand.NotifyCanExecuteChanged();
    }

    private void HandleError(Exception ex)
    {
        StatusMessage = $"Error: {ex.Message}";
        Log($"ERROR: {ex.Message}");
    }

    private void Log(string line)
    {
        string stamped = $"[{DateTime.Now:HH:mm:ss}] {line}";
        if (Avalonia.Application.Current is null || Dispatcher.UIThread.CheckAccess())
        {
            AppendLogOnUi(stamped);
        }
        else
        {
            Dispatcher.UIThread.Post(() => AppendLogOnUi(stamped));
        }
    }

    private void AppendLogOnUi(string stamped)
    {
        ActivityLog.Insert(0, stamped);
        while (ActivityLog.Count > 150)
            ActivityLog.RemoveAt(ActivityLog.Count - 1);
    }

    private static OptionChoice<T> PickOption<T>(IReadOnlyList<OptionChoice<T>> list, T value) =>
        list.FirstOrDefault(o => EqualityComparer<T>.Default.Equals(o.Value, value)) ?? list[0];

    private static Color ToAvalonia(RgbColor c) => Color.FromRgb(c.R, c.G, c.B);
    private static RgbColor ToRgb(Color c) => new(c.R, c.G, c.B);
    private static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static bool TryParseAvaloniaColor(string text, out Color color)
    {
        try
        {
            var rgb = RgbColor.Parse(text);
            color = Color.FromRgb(rgb.R, rgb.G, rgb.B);
            return true;
        }
        catch
        {
            color = default;
            return false;
        }
    }
}
