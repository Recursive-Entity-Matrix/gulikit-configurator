namespace GuliKitConfigurator.Core.Transport;

public sealed record GamepadCandidateInfo(
    string Id,
    string DisplayName,
    string BackendName,
    ushort? VendorId,
    ushort? ProductId,
    int? SlotIndex,
    string? DevicePath,
    bool SupportsRumble,
    bool IsFilteredOut = false,
    string? FilterReason = null)
{
    public string VidPidFormatted =>
        VendorId.HasValue && ProductId.HasValue
            ? $"{VendorId.Value:X4}:{ProductId.Value:X4}"
            : "n/a";
}

public interface IGamepadConnection : IDisposable
{
    GamepadCandidateInfo Info { get; }
    (byte LeftTrigger, byte RightTrigger) ReadTriggers();
    void SetRumble(ushort leftStrong, ushort rightWeak);
}

public interface IGamepadBackend
{
    string Name { get; }
    bool IsSupported { get; }
    IReadOnlyList<GamepadCandidateInfo> EnumerateCandidates(bool includeFiltered = false);
    IGamepadConnection Open(GamepadCandidateInfo candidate);
}

public static class DeviceFilterRules
{
    public const ushort CyberPowerVendorId = 0x0764;
    public const ushort CyberPowerCp1500ProductId = 0x0601;

    public static bool IsBlockedDevice(ushort? vendorId, ushort? productId, out string? reason)
    {
        if (vendorId == CyberPowerVendorId && productId == CyberPowerCp1500ProductId)
        {
            reason = "Blocked non-gamepad HID: CyberPower UPS CP1500AVRLCD3 (0764:0601, 0-button gamepad spoof)";
            return true;
        }

        if (vendorId == CyberPowerVendorId)
        {
            reason = $"Blocked non-gamepad HID: CyberPower Systems UPS ({vendorId:X4}:{productId ?? 0:X4})";
            return true;
        }

        reason = null;
        return false;
    }
}
