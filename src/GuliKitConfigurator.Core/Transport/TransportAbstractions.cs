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
    string? FilterReason = null,
    bool? IsWireless = null)
{
    public string VidPidFormatted =>
        VendorId.HasValue && ProductId.HasValue
            ? $"{VendorId.Value:X4}:{ProductId.Value:X4}"
            : "n/a";
}

public interface IGamepadConnection : IDisposable
{
    GamepadCandidateInfo Info { get; }
    int PostOpenSettleMs => 0;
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
    // USB HID vendors whose power/UPS devices frequently enumerate as 0-button gamepads on desktop OSes.
    private static readonly Dictionary<ushort, string> BlockedPowerVendors = new()
    {
        [0x0764] = "CyberPower Systems UPS",
        [0x051D] = "APC UPS",
        [0x0463] = "Eaton / MGE UPS",
        [0x09AE] = "Tripp Lite UPS"
    };

    public static bool IsBlockedDevice(ushort? vendorId, ushort? productId, out string? reason)
    {
        if (vendorId.HasValue && BlockedPowerVendors.TryGetValue(vendorId.Value, out var label))
        {
            reason = $"Blocked non-gamepad HID ({label}, {vendorId.Value:X4}:{productId ?? 0:X4})";
            return true;
        }

        // Steam Input's virtual uinput repeater pad forwards rumble to physical pads while remapping/deadzoning triggers.
        if (vendorId == 0x28DE && productId == 0x11FF)
        {
            reason = "Skipped virtual remapper gamepad (Valve Steam Virtual Gamepad, 28DE:11FF)";
            return true;
        }

        reason = null;
        return false;
    }
}
