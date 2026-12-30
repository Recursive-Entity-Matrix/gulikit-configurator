# GuliKit KK3 Max Local Configurator

Clean, local, zero-Electron cross-platform CLI + Avalonia GUI replacement for `setup.gulikit.com`, built for the **GuliKit KK3 Max (`NS39`)**.

See [`PROTOCOL.md`](./PROTOCOL.md) for the complete reverse-engineered wire specification.

## Highlights

- **No index-0 bug / UPS crash:** Explicitly blocks `0764:0601` (CyberPower UPS 0-button HID spoof) and verifies every candidate gamepad with a non-destructive GuliKit handshake before targeting.
- **Zero external native binaries on Windows & Linux:**
  - **Windows:** Native `xinput1_4.dll` (`XInputGetState`/`XInputSetState`) + RawInput VID:PID filtering.
  - **Linux:** Native `/dev/input/event*` `evdev` + `FF_RUMBLE` ioctls (normalizes both `xpad` `0..255` and `xpadneo` `0..1023` trigger ranges, auto-calibrates `Scale255` vs `Scale100` rumble encoding).
  - **macOS (stretch-goal hook):** Plug an SDL3 `IGamepadBackend` implementation into `GamepadBackendFactory.RegisterCustomBackend(...)`.
- **1-command / 1-click low-battery rumble fix:** Restores vibration after the KK3 Max's low-battery NVRAM shutoff quirk (`0x07 -> 0x04`) in ~0.6 s.
- **Full KK3 Max (`NS39`) feature coverage:** Maglev/HD/Rotor vibration modes & intensity, stick sensitivity (`50%/100%/150%`) & zero-deadzone mode, D-Pad `4/8-way`, ABXY `PC/Switch` swap, `G1`–`G4` rear paddles, `A/B/X/Y/RB/RT` turbo, `LB/LT` PC gyro aim assist, all 8 Star-Ring & Logo RGB color banks, JSON profile export/import, and factory reset.

## Quick Start (CLI)

```powershell
# Build release binaries
dotnet build -c Release

# Scan connected gamepads (--all shows filtered non-gamepads like CyberPower UPS)
dotnet run --project src/GuliKitConfigurator.Cli -c Release -- list --all

# Read all current settings non-destructively
dotnet run --project src/GuliKitConfigurator.Cli -c Release -- read

# Quick fix: re-enable rumble after low-battery drop
dotnet run --project src/GuliKitConfigurator.Cli -c Release -- fix-rumble --level medium --verify

# Atomically modify one or more settings
dotnet run --project src/GuliKitConfigurator.Cli -c Release -- set --g1 a --g3 rb --deadzone on --rumble-mode maglev --verify

# Export / import JSON profiles
dotnet run --project src/GuliKitConfigurator.Cli -c Release -- export my-profile.json
dotnet run --project src/GuliKitConfigurator.Cli -c Release -- import my-profile.json --verify
```

## Launching the Avalonia Desktop GUI

```powershell
dotnet run --project src/GuliKitConfigurator.Gui -c Release
# Or directly:
.\src\GuliKitConfigurator.Gui\bin\Release\net10.0\gulikit-gui.exe
```

## Linux Permissions Note

On Linux, `/dev/input/event*` force-feedback writes require read/write access to the controller's event node (typically granted automatically to the active seat via `uaccess`, or by adding your user to the `input` group).
