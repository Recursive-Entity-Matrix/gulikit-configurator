namespace GuliKitConfigurator.Core.Transport;

public static class GamepadBackendFactory
{
    private static IGamepadBackend? _customOverride;

    /// <summary>
    /// Extension hook for future backends (e.g., an SDL3 HIDAPI backend on macOS) or unit-test mocks.
    /// </summary>
    public static void RegisterCustomBackend(IGamepadBackend? backend) =>
        _customOverride = backend;

    public static IGamepadBackend CreateDefault()
    {
        if (_customOverride is not null)
            return _customOverride;

        if (OperatingSystem.IsWindows())
            return new WindowsXInputBackend();

        if (OperatingSystem.IsLinux())
            return new LinuxEvdevBackend();

        throw new PlatformNotSupportedException(
            "Only Windows (native XInput) and Linux (native evdev) backends are active out of the box. " +
            "macOS support can be plugged in via GamepadBackendFactory.RegisterCustomBackend(IGamepadBackend) using SDL3.");
    }
}
