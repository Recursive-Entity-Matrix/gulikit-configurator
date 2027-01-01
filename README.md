# GuliKit KK3 Max Configurator

[![CI](https://github.com/Recursive-Entity-Matrix/gulikit-configurator/actions/workflows/ci.yaml/badge.svg)](https://github.com/Recursive-Entity-Matrix/gulikit-configurator/actions/workflows/ci.yaml)
[![Release](https://img.shields.io/github/v/release/Recursive-Entity-Matrix/gulikit-configurator)](https://github.com/Recursive-Entity-Matrix/gulikit-configurator/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Sponsor](https://img.shields.io/badge/Sponsor-%E2%9D%A4-ea4aaa?logo=githubsponsors)](https://github.com/sponsors/Recursive-Entity-Matrix)
[![Ko-fi](https://img.shields.io/badge/Ko--fi-Support-FF5E5B?logo=kofi&logoColor=white)](https://ko-fi.com/recursive9entity9matrix)

A fast, offline, cross-platform CLI and Avalonia desktop configurator for the **GuliKit KK3 Max (`NS39`)** on **Windows** and **Linux** — built as a clean local replacement for `setup.gulikit.com`.

> **Why build a local tool?**
> GuliKit's official web configurator relies on the browser Gamepad API and assumes your controller sits cleanly at index `0`. On machines with USB UPS units, foot pedals, or other non-gamepad HID peripherals that enumerate as 0-button gamepads, `setup.gulikit.com` crashes silently before it ever reaches the controller. This tool talks directly to native OS gamepad APIs, filters out non-gamepad HID devices, verifies every candidate with a non-destructive GuliKit handshake, and runs completely offline.

## Features

- **Safe Multi-Device Enumeration:** Never assumes slot `0`. Filters out common UPS / non-gamepad HID devices and probes each real gamepad to verify the controller model and firmware before sending commands.
- **Zero External Native Dependencies (Windows & Linux):**
  - **Windows:** Native `xinput1_4.dll` (`XInputGetState` / `XInputSetState`) + Win32 RawInput VID:PID filtering.
  - **Linux:** Native `/dev/input/event*` `evdev` + `FF_RUMBLE` ioctls (normalizes both `xpad` `0..255` and `xpadneo` `0..1023` trigger ranges, auto-detects `Scale255` vs. `Scale100` rumble scaling).
  - **macOS (Planned):** Clean `IGamepadBackend` / `GamepadBackendFactory.RegisterCustomBackend(...)` seam for a future SDL3 backend.
- **One-Command / One-Click Rumble Restore:** Instantly re-enables vibration (`~620 ms` blind write, no trigger hijack) after the KK3 Max's low-battery firmware quirk latches vibration off.
- **Full KK3 Max (`NS39`) Configuration:**
  - Vibration actuator mode (`Maglev`, `HD Rumble`, `Rotor`) and intensity (`Off`, `Weak`, `Medium`, `Strong`)
  - Hall-effect stick sensitivity (`50%`, `100%`, `150%`) per stick and zero-deadzone toggle
  - D-Pad `4-way` / `8-way` gate and `PC (Xbox)` / `Nintendo Switch` ABXY swap
  - Rear metal paddle remapping (`G1`, `G2`, `G3`, `G4` across all 17 supported button targets)
  - Per-button Rapid-Fire / Turbo (`A`, `B`, `X`, `Y`, `R`, `ZR`: `Off`, `Semi-Auto`, `Full-Auto`)
  - PC Gyro Motion Aim Assist (`L` and `ZL` triggers: `Off`, `Low`, `Medium`, `High`)
  - Star-Ring lighting modes & full RGB color pickers for all 6 sensitivity tiers plus both Logo LED color banks
  - JSON profile export/import and confirmed factory reset
- **Documented Wire Protocol:** Full reverse-engineered specification in [`PROTOCOL.md`](./PROTOCOL.md).

## Installation

### Pre-Built Binaries (Recommended)

Download the latest archive for your platform from [**GitHub Releases**](https://github.com/Recursive-Entity-Matrix/gulikit-configurator/releases/latest):

- **Windows (`win-x64`):** `gulikit-configurator-<version>-win-x64.zip` — contains self-contained `gulikit.exe` (CLI) and `gulikit-gui.exe` (Avalonia GUI). No .NET runtime install required.
- **Linux (`linux-x64` / `linux-arm64`):** `gulikit-configurator-<version>-linux-x64.tar.gz` and `gulikit-configurator-<version>-linux-arm64.tar.gz` — contain self-contained `gulikit` (CLI) and `gulikit-gui` (Avalonia GUI).

### Build from Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
git clone https://github.com/Recursive-Entity-Matrix/gulikit-configurator.git
cd gulikit-configurator
dotnet build -c Release
dotnet test -c Release
```

## Usage

### Desktop GUI

Launch `gulikit-gui.exe` (Windows) or `./gulikit-gui` (Linux) — or from source:

```bash
dotnet run --project src/GuliKitConfigurator.Gui -c Release
```

### CLI

```bash
# Scan connected gamepads (--all also lists filtered non-gamepad HID devices)
gulikit list --all

# Query model, firmware version, and connection info non-destructively
gulikit info

# Read all current settings from the controller
gulikit read

# Quick fix: re-enable rumble after low-battery shutoff (~0.6s)
gulikit fix-rumble --level medium --verify

# Change one or more settings atomically
gulikit set --g1 a --g3 rb --deadzone on --rumble-mode maglev --verify

# Export / import profiles as JSON
gulikit export my-profile.json
gulikit import my-profile.json --verify

# Factory reset all controller settings
gulikit factory-reset --confirm
```

## Platform Notes

- **Firmware Requirement (V5.5+):** GuliKit added the rumble-to-trigger software configuration protocol in **KK3 Max / Pro firmware V5.5+** (older factory firmwares such as V3.x / V4.x will buzz during the probe without replying). To update on Linux or Windows without an installer: power off the controller, connect via USB cable, hold **APG (double-square) + A** until the `GuliKit` USB drive mounts, and copy the latest `.bin` firmware into it. (For wireless/Bluetooth config on older units, also ensure the controller's Bluetooth module firmware is V5.07+ and Hyperlink 2.4G dongle is V1.1+.)
- **Controller Mode:** Connect the KK3 Max in **Windows / XInput** mode (wired USB, 2.4G Hyperlink dongle, or XInput Bluetooth).
- **Linux Permissions:** Writing force-feedback packets to `/dev/input/event*` requires read/write access to the controller's event node. Most modern distros grant this automatically to the active desktop session via `uaccess`; if you see `EACCES`, add your user to the `input` group (`sudo usermod -aG input $USER`) or add a udev rule with `TAG+="uaccess"`.
- **Firmware Version Reporting:** Version numbers are decoded directly from the byte reported by the controller using the exact formula in `setup.gulikit.com` (`(rt & 0x7F) / 10`). Use `gulikit info` to inspect the raw wire byte if needed.

## Support

If this tool saved you a headache (or rescued your controller's rumble), you can support development via [GitHub Sponsors](https://github.com/sponsors/Recursive-Entity-Matrix) or [Ko-fi](https://ko-fi.com/recursive9entity9matrix).

## License

MIT — see [`LICENSE`](./LICENSE).
