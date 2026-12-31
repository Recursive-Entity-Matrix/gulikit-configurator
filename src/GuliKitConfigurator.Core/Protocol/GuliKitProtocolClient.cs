using System.Diagnostics;
using GuliKitConfigurator.Core.Model;
using GuliKitConfigurator.Core.Transport;

namespace GuliKitConfigurator.Core.Protocol;

public sealed record DiscoveredController(
    GamepadCandidateInfo Candidate,
    ControllerIdentity Identity,
    RumbleScaleMode ScaleMode);

public sealed record ReadSettingsResult(
    ControllerIdentity Identity,
    RumbleScaleMode ScaleMode,
    Kk3MaxSettings Settings,
    (byte LeftTrigger, byte RightTrigger) PostExitTriggers,
    TimeSpan Elapsed);

public sealed record WriteSettingsResult(
    ControllerIdentity? Identity,
    RumbleScaleMode ScaleMode,
    int CommandsSent,
    TimeSpan Elapsed);

public sealed class GuliKitProtocolClient(IGamepadBackend? backend = null)
{
    private readonly IGamepadBackend _backend = backend ?? GamepadBackendFactory.CreateDefault();

    private const int StandardPulseMs = 55;
    private const int StandardGapMs = 55;
    private const int InitGapMs = 75;

    public IGamepadBackend Backend => _backend;

    public async Task<IReadOnlyList<DiscoveredController>> DiscoverControllersAsync(
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        var candidates = _backend.EnumerateCandidates(includeFiltered: false);
        var discovered = new List<DiscoveredController>();

        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            log?.Invoke($"Probing {candidate.Id} ({candidate.DisplayName})...");
            using var conn = _backend.Open(candidate);
            var probe = await TryProbeIdentityInternalAsync(conn, exitAfterProbe: true, log, ct);
            if (probe is not null)
            {
                discovered.Add(new DiscoveredController(candidate, probe.Value.Identity, probe.Value.ScaleMode));
            }
        }

        return discovered;
    }

    public async Task<(ControllerIdentity? Identity, RumbleScaleMode ScaleMode, (byte Lt, byte Rt) PostExitTriggers)> ProbeIdentityAsync(
        GamepadCandidateInfo candidate,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        using var conn = _backend.Open(candidate);
        var probe = await TryProbeIdentityInternalAsync(conn, exitAfterProbe: true, log, ct);
        var triggers = conn.ReadTriggers();
        return probe is not null
            ? (probe.Value.Identity, probe.Value.ScaleMode, triggers)
            : (null, RumbleScaleMode.Scale255, triggers);
    }

    public async Task<ReadSettingsResult> ReadAllSettingsAsync(
        GamepadCandidateInfo candidate,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        var swTotal = Stopwatch.StartNew();
        using var conn = _backend.Open(candidate);

        try
        {
            var probe = await TryProbeIdentityInternalAsync(conn, exitAfterProbe: false, log, ct)
                ?? throw new TimeoutException(
                    $"No GuliKit handshake response received on {candidate.Id} ({candidate.DisplayName}).");

            var identity = probe.Identity;
            var scale = probe.ScaleMode;
            log?.Invoke($"Detected {identity.Model.ToDisplayName()} {identity.FormattedVersion} (Report={identity.Transport}, DriverScale={scale}). Requesting settings dump...");

            bool exitedCleanly = false;
            try
            {
                // Enter State-Read (Dump) Mode: 0x01,0x25 -> 0x2F,0x02
                await SendPacketPulseAsync(conn, 0x01, 0x25, scale, StandardPulseMs, StandardGapMs, ct);
                await SendPacketPulseAsync(conn, 0x2F, 0x02, scale, StandardPulseMs, StandardGapMs, ct);

                var settings = new Kk3MaxSettings();
                bool inDump = false;
                (byte Lt, byte Rt)? lastPair = null;
                (byte Strong, byte Weak) activeAck = default;
                var stallWatch = Stopwatch.StartNew();
                var ackPulseWatch = new Stopwatch();

                while (stallWatch.ElapsedMilliseconds < 2500)
                {
                    ct.ThrowIfCancellationRequested();

                    var (lt, rt) = await ReadStableTriggersAsync(conn, ct);

                    if (!inDump)
                    {
                        if (lt == RegisterCodec.SyncStartLt && rt == RegisterCodec.SyncStartRt)
                        {
                            inDump = true;
                            lastPair = (lt, rt);
                            activeAck = RegisterCodec.ComputeDumpAck(lt, rt);
                            log?.Invoke("Received 0x11 0x22 start-of-dump marker; sending ACK...");
                            SetEncodedRumble(conn, activeAck.Strong, activeAck.Weak, scale);
                            ackPulseWatch.Restart();
                            stallWatch.Restart();
                        }
                    }
                    else
                    {
                        if (lt == RegisterCodec.SyncEndLt && rt == RegisterCodec.SyncEndRt)
                        {
                            conn.SetRumble(0, 0);
                            log?.Invoke($"Received 0x22 0x11 end-of-dump marker ({settings.RawRegistersReceived.Count} records). Exiting setup mode...");
                            await SendExitSequenceAsync(conn, scale, ct);
                            exitedCleanly = true;
                            break;
                        }

                        if (lastPair != (lt, rt) && RegisterCodec.IsValidDumpDataRegister(lt))
                        {
                            bool known = RegisterCodec.ApplyDumpRecord(settings, lt, rt);
                            lastPair = (lt, rt);
                            activeAck = RegisterCodec.ComputeDumpAck(lt, rt);
                            log?.Invoke($"  RX reg 0x{lt:X2} = 0x{rt:X2} (known={known}) -> ACK (0x{activeAck.Strong:X2}, 0x{activeAck.Weak:X2})");
                            SetEncodedRumble(conn, activeAck.Strong, activeAck.Weak, scale);
                            ackPulseWatch.Restart();
                            stallWatch.Restart();
                        }
                        else if (lastPair == (lt, rt) && ackPulseWatch.ElapsedMilliseconds >= StandardPulseMs)
                        {
                            // Match Chromium's 50ms playEffect expiry + next rAF re-trigger if firmware hasn't advanced yet
                            conn.SetRumble(0, 0);
                            await Task.Delay(15, ct);
                            SetEncodedRumble(conn, activeAck.Strong, activeAck.Weak, scale);
                            ackPulseWatch.Restart();
                        }
                    }

                    await Task.Delay(8, ct);
                }

                if (!exitedCleanly)
                {
                    conn.SetRumble(0, 0);
                    await SendExitSequenceAsync(conn, scale, ct);
                    throw new TimeoutException(
                        $"Timed out waiting for settings dump completion on {candidate.Id} (inDump={inDump}, records={settings.RawRegistersReceived.Count}).");
                }

                var postTriggers = await WaitForZeroTriggersAsync(conn, 300, ct);
                return new ReadSettingsResult(identity, scale, settings, postTriggers, swTotal.Elapsed);
            }
            finally
            {
                conn.SetRumble(0, 0);
                if (!exitedCleanly)
                {
                    try { await SendExitSequenceAsync(conn, scale, CancellationToken.None); }
                    catch { /* Best-effort cleanup */ }
                }
            }
        }
        finally
        {
            conn.SetRumble(0, 0);
        }
    }

    public async Task<WriteSettingsResult> WritePatchAsync(
        GamepadCandidateInfo candidate,
        SettingsPatch patch,
        RumbleScaleMode? knownScale = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        var commands = RegisterCodec.EncodePatch(patch);
        return await ExecuteWriteCommandsAsync(candidate, commands, knownScale, log, ct);
    }

    public async Task<WriteSettingsResult> RestoreRumbleAsync(
        GamepadCandidateInfo candidate,
        VibrationLevel level = VibrationLevel.Medium,
        VibrationMode? mode = null,
        RumbleScaleMode? knownScale = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        if (level == VibrationLevel.Off)
            throw new ArgumentException("RestoreRumbleAsync requires a non-Off vibration level.", nameof(level));

        var patch = new SettingsPatch
        {
            VibrationMode = mode,
            VibrationLevel = level
        };
        return await WritePatchAsync(candidate, patch, knownScale, log, ct);
    }

    public async Task<WriteSettingsResult> FactoryResetAsync(
        GamepadCandidateInfo candidate,
        RumbleScaleMode? knownScale = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        return await ExecuteWriteCommandsAsync(candidate, [(0x0F, 0x00)], knownScale, log, ct);
    }

    private async Task<WriteSettingsResult> ExecuteWriteCommandsAsync(
        GamepadCandidateInfo candidate,
        IReadOnlyList<(byte Reg, byte Val)> commands,
        RumbleScaleMode? knownScale,
        Action<string>? log,
        CancellationToken ct)
    {
        if (commands.Count == 0)
            return new WriteSettingsResult(null, knownScale ?? RumbleScaleMode.Scale255, 0, TimeSpan.Zero);

        var sw = Stopwatch.StartNew();
        using var conn = _backend.Open(candidate);

        try
        {
            ControllerIdentity? identity = null;
            RumbleScaleMode scale;

            if (knownScale.HasValue)
            {
                if (conn.PostOpenSettleMs > 0)
                    await Task.Delay(conn.PostOpenSettleMs, ct);
                scale = knownScale.Value;
            }
            else
            {
                var probe = await TryProbeIdentityInternalAsync(conn, exitAfterProbe: true, log, ct)
                    ?? throw new TimeoutException(
                        $"Device {candidate.Id} ({candidate.DisplayName}) did not respond to GuliKit handshake; aborting write.");
                identity = probe.Identity;
                scale = probe.ScaleMode;
            }

            log?.Invoke($"Entering write mode on {candidate.Id} (Scale={scale}, {commands.Count} command(s))...");
            await SendPacketPulseAsync(conn, 0x01, 0x35, scale, StandardPulseMs, StandardGapMs, ct);
            await SendPacketPulseAsync(conn, 0x3A, 0x04, scale, StandardPulseMs, StandardGapMs, ct);

            try
            {
                foreach (var (reg, val) in commands)
                {
                    ct.ThrowIfCancellationRequested();
                    log?.Invoke($"  TX write reg 0x{reg:X2} = 0x{val:X2}");
                    await SendPacketPulseAsync(conn, reg, val, scale, StandardPulseMs, StandardGapMs, ct);
                }
            }
            finally
            {
                log?.Invoke("Exiting write mode (committing settings)...");
                await SendExitSequenceAsync(conn, scale, CancellationToken.None);
                conn.SetRumble(0, 0);
            }

            return new WriteSettingsResult(identity, scale, commands.Count, sw.Elapsed);
        }
        finally
        {
            conn.SetRumble(0, 0);
        }
    }

    private static async Task<(ControllerIdentity Identity, RumbleScaleMode ScaleMode)?> TryProbeIdentityInternalAsync(
        IGamepadConnection conn,
        bool exitAfterProbe,
        Action<string>? log,
        CancellationToken ct)
    {
        try
        {
            await Task.Delay(Math.Max(100, conn.PostOpenSettleMs), ct);

            // If controller was left holding version bytes on LT/RT from an unfinished session, exit it cleanly first
            // so we calibrate which driver RumbleScaleMode actually reaches the controller.
            var initial = conn.ReadTriggers();
            if (GuliKitModelExtensions.IsKnownModel(initial.LeftTrigger) && initial.RightTrigger > 0)
            {
                var preExisting = RegisterCodec.DecodeIdentity(initial.LeftTrigger, initial.RightTrigger);
                log?.Invoke($"Controller already holding version on triggers (LT=0x{initial.LeftTrigger:X2} RT=0x{initial.RightTrigger:X2}); clearing to calibrate driver scaling...");

                await SendExitSequenceAsync(conn, RumbleScaleMode.Scale255, ct);
                var after255 = await WaitForZeroTriggersAsync(conn, 250, ct);
                if (after255.Lt == 0 && after255.Rt == 0)
                {
                    log?.Invoke("Cleared version mode via Scale255.");
                    if (exitAfterProbe)
                        return (preExisting, RumbleScaleMode.Scale255);
                }
                else
                {
                    await SendExitSequenceAsync(conn, RumbleScaleMode.Scale100, ct);
                    var after100 = await WaitForZeroTriggersAsync(conn, 250, ct);
                    if (after100.Lt == 0 && after100.Rt == 0)
                    {
                        log?.Invoke("Cleared version mode via Scale100.");
                        if (exitAfterProbe)
                            return (preExisting, RumbleScaleMode.Scale100);
                    }
                }
            }

            for (int attempt = 1; attempt <= 2; attempt++)
            {
                // 1) Probe with Scale255 (native Windows XInput & Linux xpad)
                await SendPacketPulseAsync(conn, 0x01, 0x45, RumbleScaleMode.Scale255, StandardPulseMs, InitGapMs, ct);
                await SendPacketPulseAsync(conn, 0x17, 0x03, RumbleScaleMode.Scale255, StandardPulseMs, InitGapMs, ct);

                var id = await PollForIdentityAsync(conn, 300, ct);
                if (id is not null)
                {
                    log?.Invoke($"Handshake response (Scale255, attempt {attempt}): LT=0x{id.RawModelByte:X2}, RT=0x{id.RawVersionByte:X2}");
                    if (exitAfterProbe)
                    {
                        await SendExitSequenceAsync(conn, RumbleScaleMode.Scale255, ct);
                        await WaitForZeroTriggersAsync(conn, 300, ct);
                    }
                    return (id, RumbleScaleMode.Scale255);
                }

                // 2) Fallback probe with Scale100 (direct 0..100% BT HID drivers such as Linux xpadneo)
                await SendPacketPulseAsync(conn, 0x01, 0x45, RumbleScaleMode.Scale100, StandardPulseMs, InitGapMs, ct);
                await SendPacketPulseAsync(conn, 0x17, 0x03, RumbleScaleMode.Scale100, StandardPulseMs, InitGapMs, ct);

                id = await PollForIdentityAsync(conn, 400, ct);
                if (id is not null)
                {
                    log?.Invoke($"Handshake response (Scale100, attempt {attempt}): LT=0x{id.RawModelByte:X2}, RT=0x{id.RawVersionByte:X2}");
                    if (exitAfterProbe)
                    {
                        await SendExitSequenceAsync(conn, RumbleScaleMode.Scale100, ct);
                        await WaitForZeroTriggersAsync(conn, 300, ct);
                    }
                    return (id, RumbleScaleMode.Scale100);
                }
            }

            return null;
        }
        finally
        {
            conn.SetRumble(0, 0);
        }
    }

    private static async Task<ControllerIdentity?> PollForIdentityAsync(
        IGamepadConnection conn,
        int timeoutMs,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            var (lt, rt) = await ReadStableTriggersAsync(conn, ct);
            if (GuliKitModelExtensions.IsKnownModel(lt) && (rt & 0x7F) > 0)
            {
                return RegisterCodec.DecodeIdentity(lt, rt);
            }
            await Task.Delay(12, ct);
        }
        return null;
    }

    private static async Task<(byte Lt, byte Rt)> ReadStableTriggersAsync(
        IGamepadConnection conn,
        CancellationToken ct)
    {
        var first = conn.ReadTriggers();
        await Task.Delay(4, ct);
        var second = conn.ReadTriggers();
        if (first == second)
            return second;

        await Task.Delay(4, ct);
        return conn.ReadTriggers();
    }

    private static async Task<(byte Lt, byte Rt)> WaitForZeroTriggersAsync(
        IGamepadConnection conn,
        int timeoutMs,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        (byte Lt, byte Rt) last = conn.ReadTriggers();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (last.Lt == 0 && last.Rt == 0)
                return last;
            await Task.Delay(15, ct);
            last = conn.ReadTriggers();
        }
        return last;
    }

    private static async Task SendExitSequenceAsync(
        IGamepadConnection conn,
        RumbleScaleMode scaleMode,
        CancellationToken ct)
    {
        await SendPacketPulseAsync(conn, 0x02, 0x35, scaleMode, StandardPulseMs, StandardGapMs, ct);
        await SendPacketPulseAsync(conn, 0x41, 0x01, scaleMode, StandardPulseMs, StandardGapMs, ct);
    }

    private static async Task SendPacketPulseAsync(
        IGamepadConnection conn,
        byte cmdStrong,
        byte argWeak,
        RumbleScaleMode scaleMode,
        int pulseMs,
        int gapMs,
        CancellationToken ct)
    {
        SetEncodedRumble(conn, cmdStrong, argWeak, scaleMode);
        await Task.Delay(pulseMs, ct);
        conn.SetRumble(0, 0);
        if (gapMs > 0)
            await Task.Delay(gapMs, ct);
    }

    private static void SetEncodedRumble(
        IGamepadConnection conn,
        byte strongByte,
        byte weakByte,
        RumbleScaleMode scaleMode)
    {
        ushort left = RegisterCodec.EncodeMotorSpeed(strongByte, scaleMode);
        ushort right = RegisterCodec.EncodeMotorSpeed(weakByte, scaleMode);
        conn.SetRumble(left, right);
    }
}
