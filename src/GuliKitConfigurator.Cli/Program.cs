using System.Text.Json;
using GuliKitConfigurator.Core.Model;
using GuliKitConfigurator.Core.Protocol;
using GuliKitConfigurator.Core.Transport;

var jsonOptions = new JsonSerializerOptions
{
    WriteIndented = true
};

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    PrintHelp();
    return 0;
}

string command = args[0].ToLowerInvariant();
bool verbose = HasFlag(args, "--verbose") || HasFlag(args, "-v");
bool asJson = HasFlag(args, "--json");
bool showAll = HasFlag(args, "--all");
bool verify = HasFlag(args, "--verify");
string? deviceSelector = GetOption(args, "--device") ?? GetOption(args, "-d");

Action<string>? logger = verbose
    ? msg => Console.Error.WriteLine($"[trace] {msg}")
    : null;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var client = new GuliKitProtocolClient();

try
{
    switch (command)
    {
        case "list":
        case "scan":
            return await RunListAsync(client, showAll, asJson, logger, jsonOptions, cts.Token);

        case "info":
        case "version":
            return await RunInfoAsync(client, deviceSelector, asJson, logger, jsonOptions, cts.Token);

        case "read":
        case "dump":
            return await RunReadAsync(client, deviceSelector, asJson, logger, jsonOptions, cts.Token);

        case "fix-rumble":
        case "rumble-on":
        case "enable-rumble":
            return await RunFixRumbleAsync(client, args, deviceSelector, verify, logger, jsonOptions, asJson, cts.Token);

        case "set":
            return await RunSetAsync(client, args, deviceSelector, verify, logger, jsonOptions, asJson, cts.Token);

        case "export":
            return await RunExportAsync(client, args, deviceSelector, logger, jsonOptions, cts.Token);

        case "import":
            return await RunImportAsync(client, args, deviceSelector, verify, logger, jsonOptions, cts.Token);

        case "factory-reset":
            return await RunFactoryResetAsync(client, args, deviceSelector, verify, logger, jsonOptions, cts.Token);

        default:
            Console.Error.WriteLine($"Unknown command '{command}'. Run 'gulikit --help' for usage.");
            return 2;
    }
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled.");
    return 130;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    if (verbose)
        Console.Error.WriteLine(ex);
    return 1;
}

static async Task<int> RunListAsync(
    GuliKitProtocolClient client,
    bool includeFiltered,
    bool asJson,
    Action<string>? logger,
    JsonSerializerOptions jsonOptions,
    CancellationToken ct)
{
    var allCandidates = client.Backend.EnumerateCandidates(includeFiltered: true);
    var probeResults = new List<object>();

    if (!asJson)
    {
        Console.WriteLine($"Backend: {client.Backend.Name}");
        Console.WriteLine();
    }

    int activeGuliKitCount = 0;

    foreach (var c in allCandidates)
    {
        if (c.IsFilteredOut)
        {
            if (includeFiltered)
            {
                if (!asJson)
                    Console.WriteLine($"  [FILTERED] {c.Id,-18} {c.DisplayName,-34} Reason: {c.FilterReason}");

                probeResults.Add(new
                {
                    c.Id,
                    c.DisplayName,
                    c.VidPidFormatted,
                    c.SlotIndex,
                    Filtered = true,
                    c.FilterReason
                });
            }
            continue;
        }

        var (identity, scaleMode, postTriggers) = await client.ProbeIdentityAsync(c, logger, ct);
        if (identity is not null)
        {
            activeGuliKitCount++;
            if (!asJson)
            {
                string link = FormatLinkLabel(c, identity);
                Console.WriteLine(
                    $"  [GULIKIT]  {c.Id,-18} {identity.Model.ToDisplayName()} | FW {identity.FormattedVersion} [0x{identity.RawVersionByte:X2}] | " +
                    $"Link: {link} ({scaleMode}) | Host VID:PID {c.VidPidFormatted} | Post-exit LT/RT: 0x{postTriggers.Lt:X2}/0x{postTriggers.Rt:X2}");
            }

            probeResults.Add(new
            {
                c.Id,
                c.DisplayName,
                c.VidPidFormatted,
                c.SlotIndex,
                Filtered = false,
                IsGuliKit = true,
                Model = identity.Model.ToString(),
                ModelDisplay = identity.Model.ToDisplayName(),
                Firmware = identity.FormattedVersion,
                Transport = identity.Transport.ToString(),
                DriverScale = scaleMode.ToString(),
                PostExitLt = postTriggers.Lt,
                PostExitRt = postTriggers.Rt
            });
        }
        else
        {
            if (!asJson)
            {
                Console.WriteLine($"  [OTHER]    {c.Id,-18} {c.DisplayName,-34} (No GuliKit handshake reply)");
            }

            probeResults.Add(new
            {
                c.Id,
                c.DisplayName,
                c.VidPidFormatted,
                c.SlotIndex,
                Filtered = false,
                IsGuliKit = false
            });
        }
    }

    if (asJson)
    {
        Console.WriteLine(JsonSerializer.Serialize(probeResults, jsonOptions));
    }
    else if (activeGuliKitCount == 0)
    {
        Console.WriteLine("No GuliKit controllers responded to handshake (requires KK3 firmware V5.5+ in Windows/XInput mode).");
    }

    return activeGuliKitCount > 0 ? 0 : 1;
}

static async Task<DiscoveredController> ResolveTargetControllerAsync(
    GuliKitProtocolClient client,
    string? selector,
    Action<string>? logger,
    CancellationToken ct)
{
    var candidates = client.Backend.EnumerateCandidates(includeFiltered: false);
    if (candidates.Count == 0)
        throw new InvalidOperationException("No eligible gamepad candidates detected.");

    if (!string.IsNullOrWhiteSpace(selector))
    {
        var matched = candidates.FirstOrDefault(c =>
            c.Id.Equals(selector, StringComparison.OrdinalIgnoreCase) ||
            (int.TryParse(selector, out int slot) && c.SlotIndex == slot) ||
            (c.DevicePath is not null && c.DevicePath.EndsWith(selector, StringComparison.OrdinalIgnoreCase)));

        if (matched is null)
        {
            var available = string.Join(", ", candidates.Select(c => c.Id));
            throw new InvalidOperationException($"Device '{selector}' not found among eligible gamepads ({available}).");
        }

        var (id, scale, _) = await client.ProbeIdentityAsync(matched, logger, ct);
        if (id is null)
            throw new InvalidOperationException($"Device '{matched.Id}' did not respond to the GuliKit handshake (requires KK3 firmware V5.5+ in Windows/XInput mode).");

        return new DiscoveredController(matched, id, scale);
    }

    var discovered = await client.DiscoverControllersAsync(logger, ct);
    if (discovered.Count == 0)
        throw new InvalidOperationException("No GuliKit controller responded on any connected gamepad slot (requires KK3 firmware V5.5+ in Windows/XInput mode).");
    if (discovered.Count > 1)
    {
        var list = string.Join(", ", discovered.Select(d => $"{d.Candidate.Id} ({d.Identity.Model.ToDisplayName()})"));
        throw new InvalidOperationException($"Multiple GuliKit controllers detected ({list}). Pass --device <id> explicitly.");
    }

    return discovered[0];
}

static async Task<int> RunInfoAsync(
    GuliKitProtocolClient client,
    string? selector,
    bool asJson,
    Action<string>? logger,
    JsonSerializerOptions jsonOptions,
    CancellationToken ct)
{
    var resolved = await ResolveTargetControllerAsync(client, selector, logger, ct);
    using var conn = client.Backend.Open(resolved.Candidate);
    var postTriggers = conn.ReadTriggers();

    var target = resolved.Candidate;
    var identity = resolved.Identity;

    if (asJson)
    {
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            DeviceId = target.Id,
            target.DisplayName,
            HostVidPid = target.VidPidFormatted,
            Model = identity.Model.ToString(),
            ModelName = identity.Model.ToDisplayName(),
            ModelByteHex = $"0x{identity.RawModelByte:X2}",
            Firmware = identity.FormattedVersion,
            VersionByteHex = $"0x{identity.RawVersionByte:X2}",
            Transport = identity.Transport.ToString(),
            DriverScale = resolved.ScaleMode.ToString(),
            PostExitTriggers = new { Lt = postTriggers.LeftTrigger, Rt = postTriggers.RightTrigger }
        }, jsonOptions));
    }
    else
    {
        Console.WriteLine($"Device:           {target.Id} ({target.DisplayName})");
        Console.WriteLine($"Model:            {identity.Model.ToDisplayName()} [0x{identity.RawModelByte:X2}]");
        Console.WriteLine($"Firmware:         {identity.FormattedVersion} [raw 0x{identity.RawVersionByte:X2}]");
        Console.WriteLine($"Link:             {FormatLinkLabel(target, identity)} (wire bit7={identity.Transport}, DriverScale={resolved.ScaleMode})");
        Console.WriteLine($"Post-Exit LT/RT:  0x{postTriggers.LeftTrigger:X2} / 0x{postTriggers.RightTrigger:X2}");
    }

    return 0;
}

static async Task<int> RunReadAsync(
    GuliKitProtocolClient client,
    string? selector,
    bool asJson,
    Action<string>? logger,
    JsonSerializerOptions jsonOptions,
    CancellationToken ct)
{
    var target = await ResolveCandidateOnlyAsync(client, selector, logger, ct);
    var result = await client.ReadAllSettingsAsync(target, logger, ct);
    PrintReadSummary(target, result, asJson, jsonOptions);
    return 0;
}

static async Task<int> RunFixRumbleAsync(
    GuliKitProtocolClient client,
    string[] args,
    string? selector,
    bool verify,
    Action<string>? logger,
    JsonSerializerOptions jsonOptions,
    bool asJson,
    CancellationToken ct)
{
    string? levelOpt = GetOption(args, "--level") ?? GetOption(args, "-l");
    string? modeOpt = GetOption(args, "--mode") ?? GetOption(args, "-m");

    VibrationLevel level = levelOpt is not null ? ParseVibrationLevel(levelOpt) : VibrationLevel.Medium;
    if (level == VibrationLevel.Off)
        throw new ArgumentException("fix-rumble expects a non-Off level (weak, medium, or strong). Use 'gulikit set --rumble-level off' to disable vibration.");

    VibrationMode? mode = modeOpt is not null ? ParseVibrationMode(modeOpt) : null;

    var resolved = await ResolveTargetControllerAsync(client, selector, logger, ct);
    var writeRes = await client.RestoreRumbleAsync(
        resolved.Candidate,
        level,
        mode,
        knownScale: resolved.ScaleMode,
        log: logger,
        ct: ct);

    if (!asJson)
    {
        Console.WriteLine(
            $"Rumble re-enabled on {resolved.Candidate.Id} ({resolved.Identity.Model.ToDisplayName()}) -> " +
            $"Level={level}{(mode.HasValue ? $", Mode={mode.Value}" : "")} ({writeRes.CommandsSent} cmd(s), {writeRes.Elapsed.TotalMilliseconds:F0} ms).");
    }

    if (verify)
    {
        var readback = await client.ReadAllSettingsAsync(resolved.Candidate, logger, ct);
        if (readback.Settings.VibrationLevel != level ||
            (mode.HasValue && readback.Settings.VibrationMode != mode.Value))
        {
            throw new InvalidOperationException(
                $"Readback verification mismatch: expected Level={level}{(mode.HasValue ? $", Mode={mode.Value}" : "")}, " +
                $"got Level={readback.Settings.VibrationLevel}, Mode={readback.Settings.VibrationMode}.");
        }

        if (asJson)
        {
            PrintReadSummary(resolved.Candidate, readback, asJson: true, jsonOptions);
        }
        else
        {
            Console.WriteLine($"Verified via live readback: Mode={readback.Settings.VibrationMode}, Level={readback.Settings.VibrationLevel}.");
        }
    }
    else if (asJson)
    {
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            DeviceId = resolved.Candidate.Id,
            Action = "fix-rumble",
            Level = level.ToString(),
            Mode = mode?.ToString(),
            writeRes.CommandsSent,
            ElapsedMs = (int)writeRes.Elapsed.TotalMilliseconds
        }, jsonOptions));
    }

    return 0;
}

static async Task<int> RunSetAsync(
    GuliKitProtocolClient client,
    string[] args,
    string? selector,
    bool verify,
    Action<string>? logger,
    JsonSerializerOptions jsonOptions,
    bool asJson,
    CancellationToken ct)
{
    var patch = ParseSettingsPatchFromArgs(args);
    var encoded = RegisterCodec.EncodePatch(patch);
    if (encoded.Count == 0)
        throw new ArgumentException("No settings flags provided to 'gulikit set'. Run 'gulikit --help' for supported options.");

    var resolved = await ResolveTargetControllerAsync(client, selector, logger, ct);
    var writeRes = await client.WritePatchAsync(
        resolved.Candidate,
        patch,
        knownScale: resolved.ScaleMode,
        log: logger,
        ct: ct);

    if (!asJson)
    {
        Console.WriteLine(
            $"Wrote {writeRes.CommandsSent} register command(s) to {resolved.Candidate.Id} " +
            $"({resolved.Identity.Model.ToDisplayName()}) in {writeRes.Elapsed.TotalMilliseconds:F0} ms.");
    }

    if (verify)
    {
        var readback = await client.ReadAllSettingsAsync(resolved.Candidate, logger, ct);
        PrintReadSummary(resolved.Candidate, readback, asJson, jsonOptions);
    }
    else if (asJson)
    {
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            DeviceId = resolved.Candidate.Id,
            writeRes.CommandsSent,
            ElapsedMs = (int)writeRes.Elapsed.TotalMilliseconds
        }, jsonOptions));
    }

    return 0;
}

static async Task<int> RunExportAsync(
    GuliKitProtocolClient client,
    string[] args,
    string? selector,
    Action<string>? logger,
    JsonSerializerOptions jsonOptions,
    CancellationToken ct)
{
    if (args.Length < 2 || args[1].StartsWith('-'))
        throw new ArgumentException("Usage: gulikit export <output.json> [-d <id|slot>]");

    string outPath = Path.GetFullPath(args[1]);
    var target = await ResolveCandidateOnlyAsync(client, selector, logger, ct);
    var result = await client.ReadAllSettingsAsync(target, logger, ct);

    var exportDoc = result.Settings.Clone();
    exportDoc.RawRegistersReceived.Clear();

    Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
    await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(exportDoc, jsonOptions), ct);
    Console.WriteLine($"Exported {result.Identity.Model.ToDisplayName()} ({result.Identity.FormattedVersion}) profile to {outPath}");
    return 0;
}

static async Task<int> RunImportAsync(
    GuliKitProtocolClient client,
    string[] args,
    string? selector,
    bool verify,
    Action<string>? logger,
    JsonSerializerOptions jsonOptions,
    CancellationToken ct)
{
    if (args.Length < 2 || args[1].StartsWith('-'))
        throw new ArgumentException("Usage: gulikit import <input.json> [--verify] [-d <id|slot>]");

    string inPath = Path.GetFullPath(args[1]);
    if (!File.Exists(inPath))
        throw new FileNotFoundException($"Profile file not found: {inPath}");

    var json = await File.ReadAllTextAsync(inPath, ct);
    var desired = JsonSerializer.Deserialize<Kk3MaxSettings>(json, jsonOptions)
        ?? throw new InvalidOperationException($"Failed to parse profile JSON from {inPath}");

    var resolved = await ResolveTargetControllerAsync(client, selector, logger, ct);

    // Read current settings first so we only transmit changed registers (fast & less NVRAM wear)
    var current = await client.ReadAllSettingsAsync(resolved.Candidate, logger, ct);
    var diffPatch = SettingsPatch.Diff(current.Settings, desired);
    var cmds = RegisterCodec.EncodePatch(diffPatch);

    if (cmds.Count == 0)
    {
        Console.WriteLine($"Controller on {resolved.Candidate.Id} already matches profile {inPath} (0 register diffs).");
        return 0;
    }

    var writeRes = await client.WritePatchAsync(resolved.Candidate, diffPatch, resolved.ScaleMode, logger, ct);
    Console.WriteLine($"Applied profile {inPath} ({writeRes.CommandsSent} changed register command(s) in {writeRes.Elapsed.TotalMilliseconds:F0} ms).");

    if (verify)
    {
        var readback = await client.ReadAllSettingsAsync(resolved.Candidate, logger, ct);
        PrintReadSummary(resolved.Candidate, readback, asJson: false, jsonOptions);
    }

    return 0;
}

static async Task<int> RunFactoryResetAsync(
    GuliKitProtocolClient client,
    string[] args,
    string? selector,
    bool verify,
    Action<string>? logger,
    JsonSerializerOptions jsonOptions,
    CancellationToken ct)
{
    if (!HasFlag(args, "--confirm"))
        throw new ArgumentException("Factory reset wipes all controller settings. Re-run with '--confirm' to proceed.");

    var resolved = await ResolveTargetControllerAsync(client, selector, logger, ct);
    var res = await client.FactoryResetAsync(resolved.Candidate, resolved.ScaleMode, logger, ct);
    Console.WriteLine($"Factory reset command (0x0F, 0x00) sent to {resolved.Candidate.Id} in {res.Elapsed.TotalMilliseconds:F0} ms.");

    if (verify)
    {
        await Task.Delay(150, ct);
        var readback = await client.ReadAllSettingsAsync(resolved.Candidate, logger, ct);
        PrintReadSummary(resolved.Candidate, readback, asJson: false, jsonOptions);
    }

    return 0;
}

static async Task<GamepadCandidateInfo> ResolveCandidateOnlyAsync(
    GuliKitProtocolClient client,
    string? selector,
    Action<string>? logger,
    CancellationToken ct)
{
    if (!string.IsNullOrWhiteSpace(selector))
    {
        var candidates = client.Backend.EnumerateCandidates(includeFiltered: false);
        return candidates.FirstOrDefault(c =>
            c.Id.Equals(selector, StringComparison.OrdinalIgnoreCase) ||
            (int.TryParse(selector, out int slot) && c.SlotIndex == slot) ||
            (c.DevicePath is not null && c.DevicePath.EndsWith(selector, StringComparison.OrdinalIgnoreCase)))
            ?? throw new InvalidOperationException($"Device '{selector}' not found.");
    }

    var discovered = await client.DiscoverControllersAsync(logger, ct);
    if (discovered.Count == 0)
        throw new InvalidOperationException("No GuliKit controller detected.");
    if (discovered.Count > 1)
        throw new InvalidOperationException("Multiple GuliKit controllers detected; specify --device <id>.");
    return discovered[0].Candidate;
}

static void PrintReadSummary(
    GamepadCandidateInfo target,
    ReadSettingsResult result,
    bool asJson,
    JsonSerializerOptions jsonOptions)
{
    var id = result.Identity;
    var s = result.Settings;

    if (asJson)
    {
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            DeviceId = target.Id,
            Model = id.Model.ToDisplayName(),
            Firmware = id.FormattedVersion,
            Transport = id.Transport.ToString(),
            DriverScale = result.ScaleMode.ToString(),
            ElapsedMs = (int)result.Elapsed.TotalMilliseconds,
            PostExitTriggers = new { Lt = result.PostExitTriggers.LeftTrigger, Rt = result.PostExitTriggers.RightTrigger },
            Settings = s
        }, jsonOptions));
        return;
    }

    Console.WriteLine($"=== {id.Model.ToDisplayName()} ({id.FormattedVersion} [0x{id.RawVersionByte:X2}], {FormatLinkLabel(target, id)}, {result.ScaleMode}) on {target.Id} ===");
    Console.WriteLine($"Read completed in {result.Elapsed.TotalMilliseconds:F0} ms ({s.RawRegistersReceived.Count} register records, post-exit LT/RT = 0x{result.PostExitTriggers.LeftTrigger:X2}/0x{result.PostExitTriggers.RightTrigger:X2})");
    Console.WriteLine();
    Console.WriteLine($"Vibration:        Mode = {s.VibrationMode}, Level = {s.VibrationLevel}");
    Console.WriteLine($"Sticks:           Deadzone = {(s.StickDeadzoneOn ? "On" : "Off")}, Left = {(int)s.LeftStickSensitivity}%, Right = {(int)s.RightStickSensitivity}%");
    Console.WriteLine($"D-Pad / Layout:   D-Pad = {s.DpadMode}, ABXY = {s.AbxyLayout}");
    Console.WriteLine($"Back Paddles:     G1 (L-Top) = {s.PaddleG1}, G2 (L-Bot) = {s.PaddleG2}, G3 (R-Top) = {s.PaddleG3}, G4 (R-Bot) = {s.PaddleG4}");
    Console.WriteLine($"Turbo:            A={s.TurboA}, B={s.TurboB}, X={s.TurboX}, Y={s.TurboY}, R(RB)={s.TurboR}, ZR(RT)={s.TurboZR}");
    Console.WriteLine($"PC Motion Aim:    L(LB)={s.MotionAimL}, ZL(LT)={s.MotionAimZL}");
    Console.WriteLine($"Star-Ring RGB:    Mode = {s.StarRingMode}");
    Console.WriteLine($"  Left Ring:      50%={s.LeftRing50Color.ToHex()}, 100%={s.LeftRing100Color.ToHex()}, 150%={s.LeftRing150Color.ToHex()}");
    Console.WriteLine($"  Right Ring:     50%={s.RightRing50Color.ToHex()}, 100%={s.RightRing100Color.ToHex()}, 150%={s.RightRing150Color.ToHex()}");
    Console.WriteLine($"Logo LED:         Active Bank = {s.LogoActiveBank}, Default = {s.LogoDefaultColor.ToHex()}, Special = {s.LogoSpecialColor.ToHex()}");
}

static SettingsPatch ParseSettingsPatchFromArgs(string[] args)
{
    var p = new SettingsPatch();

    if (GetOption(args, "--rumble-mode") is { } rm) p.VibrationMode = ParseVibrationMode(rm);
    if (GetOption(args, "--rumble-level") is { } rl) p.VibrationLevel = ParseVibrationLevel(rl);

    if (GetOption(args, "--deadzone") is { } dz) p.StickDeadzoneOn = ParseBoolToggle(dz, "--deadzone");
    if (GetOption(args, "--left-sens") is { } ls) p.LeftStickSensitivity = ParseStickSensitivity(ls);
    if (GetOption(args, "--right-sens") is { } rs) p.RightStickSensitivity = ParseStickSensitivity(rs);

    if (GetOption(args, "--dpad") is { } dp) p.DpadMode = ParseDpadMode(dp);
    if (GetOption(args, "--layout") is { } ly) p.AbxyLayout = ParseLayout(ly);

    if (GetOption(args, "--g1") is { } g1) p.PaddleG1 = ParsePaddleTarget(g1);
    if (GetOption(args, "--g2") is { } g2) p.PaddleG2 = ParsePaddleTarget(g2);
    if (GetOption(args, "--g3") is { } g3) p.PaddleG3 = ParsePaddleTarget(g3);
    if (GetOption(args, "--g4") is { } g4) p.PaddleG4 = ParsePaddleTarget(g4);

    if (GetOption(args, "--turbo-a") is { } ta) p.TurboA = ParseTurboMode(ta);
    if (GetOption(args, "--turbo-b") is { } tb) p.TurboB = ParseTurboMode(tb);
    if (GetOption(args, "--turbo-x") is { } tx) p.TurboX = ParseTurboMode(tx);
    if (GetOption(args, "--turbo-y") is { } ty) p.TurboY = ParseTurboMode(ty);
    if (GetOption(args, "--turbo-r") is { } tr) p.TurboR = ParseTurboMode(tr);
    if (GetOption(args, "--turbo-zr") is { } tzr) p.TurboZR = ParseTurboMode(tzr);

    if (GetOption(args, "--aim-l") is { } al) p.MotionAimL = ParseMotionAim(al);
    if (GetOption(args, "--aim-zl") is { } azl) p.MotionAimZL = ParseMotionAim(azl);

    if (GetOption(args, "--ring-mode") is { } rng) p.StarRingMode = ParseStarRingMode(rng);
    if (GetOption(args, "--ring-left-50") is { } rl50) p.LeftRing50Color = RgbColor.Parse(rl50);
    if (GetOption(args, "--ring-left-100") is { } rl100) p.LeftRing100Color = RgbColor.Parse(rl100);
    if (GetOption(args, "--ring-left-150") is { } rl150) p.LeftRing150Color = RgbColor.Parse(rl150);
    if (GetOption(args, "--ring-right-50") is { } rr50) p.RightRing50Color = RgbColor.Parse(rr50);
    if (GetOption(args, "--ring-right-100") is { } rr100) p.RightRing100Color = RgbColor.Parse(rr100);
    if (GetOption(args, "--ring-right-150") is { } rr150) p.RightRing150Color = RgbColor.Parse(rr150);

    if (GetOption(args, "--logo-bank") is { } lb) p.LogoActiveBank = ParseLogoBank(lb);
    if (GetOption(args, "--logo-default") is { } ld) p.LogoDefaultColor = RgbColor.Parse(ld);
    if (GetOption(args, "--logo-special") is { } lsp) p.LogoSpecialColor = RgbColor.Parse(lsp);

    return p;
}

static VibrationMode ParseVibrationMode(string v) => v.Trim().ToLowerInvariant() switch
{
    "hd" or "hdrumble" => VibrationMode.HdRumble,
    "maglev" or "super" or "superhaptic" or "superhapticmaglev" => VibrationMode.SuperHapticMaglev,
    "rotor" or "rotormotor" => VibrationMode.RotorMotor,
    _ => throw new ArgumentException($"Invalid vibration mode '{v}'. Expected: hd, maglev, rotor.")
};

static VibrationLevel ParseVibrationLevel(string v) => v.Trim().ToLowerInvariant() switch
{
    "off" or "0" or "none" => VibrationLevel.Off,
    "weak" or "low" or "1" => VibrationLevel.Weak,
    "medium" or "med" or "2" or "default" => VibrationLevel.Medium,
    "strong" or "high" or "3" or "max" => VibrationLevel.Strong,
    _ => throw new ArgumentException($"Invalid vibration level '{v}'. Expected: off, weak, medium, strong.")
};

static bool ParseBoolToggle(string v, string name) => v.Trim().ToLowerInvariant() switch
{
    "on" or "true" or "1" or "enable" or "enabled" => true,
    "off" or "false" or "0" or "disable" or "disabled" => false,
    _ => throw new ArgumentException($"Invalid toggle '{v}' for {name}. Expected: on, off.")
};

static StickSensitivity ParseStickSensitivity(string v) => v.Trim().TrimEnd('%') switch
{
    "50" or "low" => StickSensitivity.Low50,
    "100" or "default" or "med" or "medium" => StickSensitivity.Default100,
    "150" or "high" => StickSensitivity.High150,
    _ => throw new ArgumentException($"Invalid stick sensitivity '{v}'. Expected: 50, 100, 150.")
};

static DpadMode ParseDpadMode(string v) => v.Trim().ToLowerInvariant() switch
{
    "8" or "8way" or "8-way" or "eightway" => DpadMode.EightWay,
    "4" or "4way" or "4-way" or "fourway" => DpadMode.FourWay,
    _ => throw new ArgumentException($"Invalid D-Pad mode '{v}'. Expected: 8way, 4way.")
};

static AbxyLayout ParseLayout(string v) => v.Trim().ToLowerInvariant() switch
{
    "pc" or "xbox" or "pcxbox" or "abxy" => AbxyLayout.PcXbox,
    "switch" or "ns" or "nintendoswitch" or "bayx" => AbxyLayout.NintendoSwitch,
    _ => throw new ArgumentException($"Invalid ABXY layout '{v}'. Expected: pc, switch.")
};

static TurboMode ParseTurboMode(string v) => v.Trim().ToLowerInvariant() switch
{
    "off" or "none" or "0" => TurboMode.Off,
    "semi" or "semiauto" or "hold" => TurboMode.SemiAuto,
    "full" or "fullauto" or "toggle" or "auto" => TurboMode.FullAuto,
    _ => throw new ArgumentException($"Invalid turbo mode '{v}'. Expected: off, semi, full.")
};

static MotionAimLevel ParseMotionAim(string v) => v.Trim().ToLowerInvariant() switch
{
    "off" or "none" or "0" => MotionAimLevel.Off,
    "low" or "1" => MotionAimLevel.Low,
    "medium" or "med" or "2" => MotionAimLevel.Medium,
    "high" or "3" => MotionAimLevel.High,
    _ => throw new ArgumentException($"Invalid motion aim level '{v}'. Expected: off, low, medium, high.")
};

static StarRingLightMode ParseStarRingMode(string v) => v.Trim().ToLowerInvariant() switch
{
    "solid" or "solidon" or "on" => StarRingLightMode.SolidOn,
    "stick" or "stick-flow" or "joystick" or "joystickflow" => StarRingLightMode.JoystickFlow,
    "rumble" or "rumble-flow" or "vibration" or "vibrationflow" => StarRingLightMode.VibrationFlow,
    "trigger" or "trigger-flow" or "triggerflow" => StarRingLightMode.TriggerFlow,
    "off" or "none" => StarRingLightMode.Off,
    _ => throw new ArgumentException($"Invalid ring mode '{v}'. Expected: solid, stick-flow, rumble-flow, trigger-flow, off.")
};

static LogoLedBank ParseLogoBank(string v) => v.Trim().ToLowerInvariant() switch
{
    "default" or "normal" or "0" => LogoLedBank.Default,
    "special" or "active" or "1" => LogoLedBank.Special,
    _ => throw new ArgumentException($"Invalid logo bank '{v}'. Expected: default, special.")
};

static PaddleButtonTarget ParsePaddleTarget(string v) => v.Trim().ToLowerInvariant() switch
{
    "none" or "off" or "unset" or "0" => PaddleButtonTarget.None,
    "a" => PaddleButtonTarget.A,
    "b" => PaddleButtonTarget.B,
    "x" => PaddleButtonTarget.X,
    "y" => PaddleButtonTarget.Y,
    "up" or "dpadup" or "dpad-up" => PaddleButtonTarget.DpadUp,
    "down" or "dpaddown" or "dpad-down" => PaddleButtonTarget.DpadDown,
    "left" or "dpadleft" or "dpad-left" => PaddleButtonTarget.DpadLeft,
    "right" or "dpadright" or "dpad-right" => PaddleButtonTarget.DpadRight,
    "-" or "minus" or "sub" or "back" or "view" or "select" => PaddleButtonTarget.Minus,
    "+" or "plus" or "add" or "start" or "menu" => PaddleButtonTarget.Plus,
    "l" or "lb" or "l1" => PaddleButtonTarget.L,
    "zl" or "lt" or "l2" => PaddleButtonTarget.ZL,
    "r" or "rb" or "r1" => PaddleButtonTarget.R,
    "zr" or "rt" or "r2" => PaddleButtonTarget.ZR,
    "l3" or "ls" => PaddleButtonTarget.L3,
    "r3" or "rs" => PaddleButtonTarget.R3,
    _ => throw new ArgumentException(
        $"Invalid paddle target '{v}'. Expected: none, a, b, x, y, up, down, left, right, minus, plus, lb/l, lt/zl, rb/r, rt/zr, l3, r3.")
};

static bool HasFlag(string[] args, string flag) =>
    args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

static string? GetOption(string[] args, string name)
{
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            return args[i + 1];
    }
    return null;
}

static string FormatLinkLabel(GamepadCandidateInfo candidate, ControllerIdentity identity) =>
    candidate.IsWireless switch
    {
        false => "USB / Wired",
        true => identity.Transport == ConnectionTransport.Bluetooth ? "Bluetooth" : "Wireless",
        null => identity.Transport == ConnectionTransport.Bluetooth ? "Bluetooth" : "USB / 2.4G"
    };

static void PrintHelp()
{
    Console.WriteLine("""
        gulikit — Local Cross-Platform GuliKit KK3 Max Configurator (Windows & Linux)

        Commands:
          gulikit list [--all] [--json] [-v]
              Enumerate connected gamepads safely (filters out non-gamepad/UPS HID devices; never assumes index 0).

          gulikit info [-d <id|slot>] [--json] [-v]
              Non-destructive model, firmware version, and transport query.

          gulikit read [-d <id|slot>] [--json] [-v]
              Non-destructive full settings dump from the controller.

          gulikit fix-rumble [--level weak|medium|strong] [--mode hd|maglev|rotor] [--verify] [-d <id|slot>] [-v]
              Quick one-command vibration restore (fixes KK3 Max low-battery rumble shutoff quirk in ~0.4s).

          gulikit set [options...] [--verify] [-d <id|slot>] [--json] [-v]
              Atomically write one or more settings:
                --rumble-mode   hd | maglev | rotor
                --rumble-level  off | weak | medium | strong
                --deadzone      on | off
                --left-sens     50 | 100 | 150
                --right-sens    50 | 100 | 150
                --dpad          8way | 4way
                --layout        pc | switch
                --g1 .. --g4    none | a | b | x | y | up | down | left | right | minus | plus | lb | lt | rb | rt | l3 | r3
                --turbo-a/b/x/y/r/zr   off | semi | full
                --aim-l / --aim-zl     off | low | medium | high
                --ring-mode     solid | stick-flow | rumble-flow | trigger-flow | off
                --ring-left-50/100/150 <#RRGGBB>
                --ring-right-50/100/150 <#RRGGBB>
                --logo-bank     default | special
                --logo-default / --logo-special <#RRGGBB>

          gulikit export <profile.json> [-d <id|slot>] [-v]
              Save current controller settings to a JSON profile.

          gulikit import <profile.json> [--verify] [-d <id|slot>] [-v]
              Write only diffed settings from a JSON profile to the controller.

          gulikit factory-reset --confirm [--verify] [-d <id|slot>] [-v]
              Restore all controller settings to factory defaults.
        """);
}
