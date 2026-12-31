# GuliKit Web Configurator Wire Protocol (`setup.gulikit.com` / NS39 V5.9)

Reverse-engineered from `gamepadSetting.js` and live assets on `https://setup.gulikit.com/`.
Primary target: **GuliKit KK3 Max (`NS39`, model code `0x39`, firmware `V5.9`)** in PC XInput mode (wired USB, 2.4G Hyperlink dongle, or Bluetooth XInput).

---

## 1. Transport Layer

`setup.gulikit.com` does **not** use WebHID, WebUSB, or vendor-specific HID feature/output reports. Instead, it tunnels a bidirectional 2-byte register protocol entirely over **standard XInput** (exposed in browsers via the W3C Gamepad API):

| Direction | XInput Field | W3C Gamepad API Mapping | Width | Role |
| :--- | :--- | :--- | :--- | :--- |
| **Host → Controller (TX)** | `XINPUT_VIBRATION.wLeftMotorSpeed` | `vibrationActuator.playEffect("dual-rumble", { strongMagnitude })` | 8-bit (`0x00..0x63`) | **Byte 0:** Command / Register ID |
| **Host → Controller (TX)** | `XINPUT_VIBRATION.wRightMotorSpeed` | `vibrationActuator.playEffect("dual-rumble", { weakMagnitude })` | 8-bit (`0x00..0x63`) | **Byte 1:** Argument / Value |
| **Controller → Host (RX)** | `XINPUT_GAMEPAD.bLeftTrigger` (`LT`) | `gamepad.buttons[6].value` (`round(v * 255)`) | 8-bit (`0x00..0xFF`) | **Byte 0 (`hex1`):** Model ID, Sync Marker, or Register ID |
| **Controller → Host (RX)** | `XINPUT_GAMEPAD.bRightTrigger` (`RT`) | `gamepad.buttons[7].value` (`round(v * 255)`) | 8-bit (`0x00..0xFF`) | **Byte 1 (`hex2`):** Version/Transport Byte or Register Value |

### Why Every TX Byte Is `<= 99` (`0x63`): USB vs. Bluetooth Rumble Scaling

Standard USB/2.4G XInput output reports encode left and right rumble motor speeds as 8-bit unsigned integers (`0..255`), whereas Xbox Bluetooth HID rumble reports encode motor power as percentages (`0..100`).

To make the exact same protocol work over **both** USB/2.4G and Bluetooth XInput without custom drivers, GuliKit constrained every transmitted command ID and payload byte in the protocol to the decimal range **`0..99` (`0x00..0x63`)**, and scales outgoing floats differently depending on `connectionType`:

1. **USB / 2.4G Hyperlink Dongle (`connectionType == 0`):**
   - Browser float formula (`calculateOutValue`):
     $$\text{magnitude} = \frac{b}{255.0}$$
   - Native 16-bit XInput (`XINPUT_VIBRATION` / Linux `FF_RUMBLE` `0..65535`):
     $$w\text{MotorSpeed} = b \times 257 = (b \ll 8) \mid b$$
     Because Windows `xusb22.sys` and Linux `xpad` shift 16-bit rumble values right by 8 (`wMotorSpeed >> 8`) to form the 8-bit wire byte, `b * 257` reconstructs the exact byte `b` on the wire for all `b` in `0..255` (`0` maps to `0`).

2. **Bluetooth XInput (`connectionType == 1`):**
   - Browser float formula (`calculateOutValue`):
     $$\text{magnitude} = \begin{cases} 0 & \text{if } b = 0 \\ \left(\frac{b}{255.0} \times 2.55\right) + 0.005 = \frac{b}{100.0} + 0.005 & \text{if } b > 0 \end{cases}$$
     The `+ 0.005` bias prevents floating-point truncation when Chromium's Bluetooth HID backend (`XboxHidController`) converts `0.0..1.0` to an integer percentage `trunc(mag * 100)`.
   - **Barrot 2.4G Hyperlink Dongle (`045E:028E` `u16 >> 8` + `100/255`) & Linux `hid-microsoft` vs. `xpadneo` Quantization:** Even though GuliKit's 2.4G Hyperlink USB dongle (`Barrot gamepad`) enumerates as an Xbox 360 USB XInput pad (`045E:028E`, where `xpad` / `XInputSetState` first truncates `u8 = u16 >> 8`), the Barrot dongle bridges to the controller using Bluetooth `0..100` scaling (`(u8 * 100) / 255`) and sets `RT` bit 7 = `1` (`0xB9`). Because `65535 == 255 * 257`, encoding `Scale100` as `u8 = (b * 255 + 99) / 100` (`ceil(b * 255 / 100)`) and `u16 = u8 * 257` (`(u8 << 8) | u8`) satisfies `u16 >> 8 == u8` and `u16 / 65535 == u8 / 255` simultaneously — reconstructing the exact integer `b` for every `b` in `0..99` across `xpad >> 8 + Barrot 2.4G` (`(u8 * 100) / 255`), `hid-microsoft` (`(u16 * 100) / 65535`), `xpadneo` (`(u16 * 100 + 32767) / 65535`), and Chromium float truncation.
   - **Empirical Native XInput Rule (Verified on Windows 11 + NS39):** Unlike Chromium's direct Bluetooth HID backend, Windows' native `xinput1_4.dll` (`XInputSetState`) **always** shifts `wMotorSpeed >> 8` (`b * 257`, `Scale255`), even when the controller sets `RT` bit 7 = `1`. Furthermore, NS39 firmware can report bit 7 = `1` even over a wired USB XInput connection (`BATTERY_TYPE_WIRED`). Native clients should **lock onto whichever rumble scaling (`Scale255` vs. `Scale100`) succeeded during the initial handshake** rather than switching scaling based on `RT` bit 7, and query OS bus/battery metadata when displaying wired vs. wireless status.

*(This `0..99` ceiling is also why RGB channel writes divide `0..255` by `3` (`255 / 3 = 85 = 0x55 <= 99`), why Blue RGB register IDs use `0x48..0x4F` (`72..79`) instead of `0x88..0x8F`, and why the highest discrete command argument is `0x60` (`96`).)*

---

## 2. Why `setup.gulikit.com` Fails on Multi-HID Systems (0-Button Gamepad Bug)

`gamepadSetting.js` breaks completely whenever any non-gamepad HID peripheral (such as a USB UPS battery backup, foot pedal, or sensor device) enumerates in `navigator.getGamepads()` at slot `0` with `buttons.length === 0`:

1. **Multi-device discovery crash (`scangamepads`):** When `connectedGamepads.size > 1`, `scangamepads()` sends the version query to all slots that expose `vibrationActuator`, then on the next `requestAnimationFrame` iterates `for (let i = 0; i < gamepads.length; i++)` and unconditionally evaluates:
   ```js
   valueConversion(gamepads[i].buttons[6].value, gamepads[i].buttons[7].value)
   ```
   At `i = 0` (any 0-button HID device), `buttons[6]` is `undefined`. Reading `.value` throws `TypeError: Cannot read properties of undefined (reading 'value')` inside an `async` function **before** the loop reaches later slots and **before** `rAF(scangamepads)` reschedules polling.
2. **Single-device index-0 assumption (`scangamepads`):** When `connectedGamepads.size === 1`, it executes `gamepads.filter(g => g !== null).find(g => g.connected)`, latching onto the first non-null slot regardless of button count, rumble capability, or VID/PID.
3. **Console blackout:** The final statement of `gamepadSetting.js` overwrites every method on `window.console` with a no-op function, hiding the exception in browser DevTools.

**Safe Enumeration Requirements for Local Implementations:**
- Never hardcode slot/index `0`.
- Filter out known non-gamepad HID power/UPS vendors and any device lacking standard gamepad buttons, analog triggers, or rumble actuators.
- Probe every eligible gamepad candidate with the non-destructive version handshake and verify the returned model byte (`LT == 0x39` for KK3 Max) before targeting.

---

## 3. Packet Framing, Timing & Protocol State Machine

### 3.1 Individual Packet Structure & Timing

Every Host → Controller packet consists of **2 bytes** `(cmd, arg)` transmitted simultaneously as a dual-rumble pulse (`strong = cmd`, `weak = arg`). There are **no packet headers, sequence numbers, or CRCs/checksums**; instead, state transitions are guarded by 2-packet magic unlock/lock sequences.

In Chromium's W3C Gamepad implementation, `await actuator.playEffect("dual-rumble", { startDelay: 0, duration: 50, strongMagnitude, weakMagnitude })` sets motor speeds `(cmd, arg)` for **50 ms**, then zeroes motor speeds `(0x00, 0x00)` when the 50 ms duration expires and resolves the Promise, followed by an explicit `setTimeout` gap:

| Helper in `gamepadSetting.js` | Active Pulse `(cmd, arg)` | Post-Pulse Zero `(0, 0)` Gap | Used For |
| :--- | :--- | :--- | :--- |
| `initSendReportCommand` | `50 ms` | `70 ms` | Initial model/version probe (single pad) |
| `initSendVersion` | `50 ms` | `100 ms` (on 2nd packet of pair) | Multi-pad discovery probe & probe-exit |
| `sendReportCommand` | `50 ms` | `50 ms` | Entering/exiting modes & writing settings |
| `sendReponseData` | `50 ms` (unawaited) | `0 ms` (polled at ~60 Hz `rAF`) | Echo-ACK during controller state dump |

> **Native Implementation Note:** Unlike `vibrationActuator.playEffect(..., { duration: 50 })`, raw `XInputSetState` / `evdev` rumble latches motor speeds indefinitely until updated. Native callers **must** explicitly send `(0, 0)` after the `50 ms` active pulse and hold `(0, 0)` for the `50 ms` (`70 ms` on init) inter-packet gap so back-to-back identical packets and end-of-transaction boundaries produce clean edges and never leave motors energized. On Linux `evdev`, `EVIOCSFF` (`ml_ff_upload` in `ff-memless.c`) clears `FF_EFFECT_PLAYING` without invoking the driver's `play_effect`; writing `EV_FF` with `value = 0` immediately afterward skips `FF_EFFECT_ABORTING` and deletes the expiry timer without sending a `(0, 0)` report to the controller. Always play the uploaded `(0, 0)` effect with `EV_FF` `value = 1` first (matching SDL3) before stopping the effect with `value = 0`.

---

### 3.2 Two-Packet Magic Control Sequences

| Operation | Packet 1 `(Strong, Weak)` | Packet 2 `(Strong, Weak)` | Script Log Annotation |
| :--- | :--- | :--- | :--- |
| **Query Model & Firmware Version** | `(0x01, 0x45)` | `(0x17, 0x03)` | `查询型号和固件版本` |
| **Enter State-Read (Dump) Mode** | `(0x01, 0x25)` | `(0x2F, 0x02)` | `进入设置模式` (triggers full state dump) |
| **Enter Write Mode** | `(0x01, 0x35)` | `(0x3A, 0x04)` | `进入设置模式(...)` (precedes setting writes) |
| **Exit Mode / Commit** | `(0x02, 0x35)` | `(0x41, 0x01)` | `退出设置模式` / `查询版本号结束` |

---

### 3.3 Phase A: Model & Firmware Version Handshake (Non-Destructive)

1. Wait `~300–400 ms` after opening the controller handle.
2. Send `(0x01, 0x45)` → `(0x17, 0x03)`.
   - Because `connectionType` (USB vs. Bluetooth) is not yet known, `gamepadSetting.js` sends the pair first using **USB scaling** (`connType = 0`, 50 ms pulse + 70 ms gap each) and immediately again using **Bluetooth scaling** (`connType = 1`, 50 ms pulse + 70 ms gap each). Only the active transport decodes the magic pair cleanly.
   - If no valid model byte appears on `LT` within `2000 ms`, retry the probe.
3. Poll triggers `(LT, RT)` = `(bLeftTrigger, bRightTrigger)`:
   - **`LT` (`hex1`) — Controller Model Code:**

     | `LT` Hex | Decimal | `deviceType` | Model Name (EN / CN) | Notes |
     | :--- | :--- | :--- | :--- | :--- |
     | `0x39` | `57` | `2` | **KK3 Max** (`金刚3 Max` / **NS39**) | 4 back paddles (`G1`–`G4`), Star-Ring RGB, Logo RGB, Aim Assist, Maglev |
     | `0x38` | `56` | `4` | **KK3 Pro** (`金刚3 Pro` / NS38) | 4 back paddles (`G1`–`G4`), Star-Ring RGB, Logo RGB, no Aim Assist |
     | `0x59` | `89` | `1` | **Elves 2 Pro** (`精灵2 Pro`) | Logo RGB, Aim Assist, Maglev, no back paddles/ring RGB |
     | `0x58` | `88` | `3` | **Elves 2** (`精灵2`) | Maglev, no Logo/Ring RGB, no Aim Assist, no back paddles |
     | `0x09` | `9` | `5` | **KK2 T** (`金刚2 T`) | Aim Assist, no motor mode/level UI, no RGB, no back paddles |

   - **`RT` (`hex2`, integer `v`) — Transport Flag & Firmware Version:**
     - **Bit 7 (`(v >> 7) & 1`):** `connectionType`
       - `0` = **USB or 2.4G Hyperlink Dongle** (`USB连接`)
       - `1` = **Bluetooth** (`蓝牙连接`)
     - **Bits 6..0 (`(v & 0x7F) / 10.0`):** Firmware version number.
       - Example for KK3 Max on **V5.9**:
         - Over USB / 2.4G: `LT = 0x39`, `RT = 0x3B` (`59` decimal → `connType = 0`, `59 / 10 = 5.9`).
         - Over Bluetooth: `LT = 0x39`, `RT = 0xBB` (`0x80 | 59` = `187` decimal → `connType = 1`, `59 / 10 = 5.9`).
4. **Ending or Continuing after Version Query:**
   - **Version-only probe (no state dump):** Send Exit Mode `(0x02, 0x35)` → `(0x41, 0x01)` using the detected `connectionType` scaling (as done in `initSelectVersion`). This releases `LT`/`RT` back to normal analog trigger reporting without touching NVRAM.
   - **Proceed to full settings read:** Send Enter State-Read Mode `(0x01, 0x25)` → `(0x2F, 0x02)` using the detected `connectionType` scaling.

---

### 3.4 Phase B: Reading All Current Settings (Lockstep Trigger-Stream + Rumble-ACK)

1. Host sends Enter State-Read Mode: `(0x01, 0x25)` → `(0x2F, 0x02)`.
2. Host polls `(LT, RT)` at ~60–125 Hz:
   - **Start-of-Dump Marker (`LT == 0x11, RT == 0x22`):**
     - Controller outputs `(0x11, 0x22)` on `(LT, RT)`.
     - Host sets `inDump = true` and **echo-ACKs** `(0x11, 0x22)` via rumble (`strong = 0x11, weak = 0x22`).
   - **Data Records (`inDump == true`):**
     - Controller outputs `(reg, val)` on `(LT, RT)` and **holds that pair on the triggers until it receives the matching rumble ACK**:
       - For **discrete registers `0x01..0x0E`**:
         - `val` is the exact discrete option code (`0x00..0x60`).
         - **Required Host ACK:** `(reg, val)` verbatim.
         - Note: Multi-field registers (`0x01`, `0x02`, `0x03`, `0x04`) are emitted **multiple times** in one dump—once per sub-field (e.g., `0x01` is sent 3 times: once for `A`, once for `B`, once for `X`).
       - For **RGB color channel registers `0x18..0x4F`**:
         - `val` (`bRightTrigger`) is the **full 8-bit color intensity `0..255` (`0x00..0xFF`)**.
         - **Required Host ACK:** `(reg, trunc(val / 3))`!
           > **Critical Asymmetry:** Because Bluetooth rumble cannot carry values `> 100`, the firmware divides `RT` by `3` (`integer division`) when checking the host's rumble ACK: `ack_weak == trunc(bRightTrigger / 3)`. Echoing raw `val` when `val >= 3` will stall the dump!
   - **End-of-Dump Marker (`LT == 0x22, RT == 0x11`):**
     - Controller outputs `(0x22, 0x11)` on `(LT, RT)` when all registers have been streamed.
     - Host sets `inDump = false` and sends **Exit Mode**: `(0x02, 0x35)` → `(0x41, 0x01)`.
     - Controller resumes normal gamepad trigger operation.

---

### 3.5 Phase C: Writing Settings

Every write transaction wraps one or more `(reg, val)` commands inside the Write Mode framing:

1. **Enter Write Mode:**
   - Send `(0x01, 0x35)` (`50 ms` pulse + `50 ms` zero)
   - Send `(0x3A, 0x04)` (`50 ms` pulse + `50 ms` zero)
2. **Payload Command(s):**
   - Send one or more `(reg, val)` pairs (`50 ms` pulse + `50 ms` zero each).
   - Multiple related registers can be updated in a single transaction (for example, `confirmMotorSetting` writes `0x06` mode + `0x07` intensity together; `confirmInnerRingSetting` writes `0x04` deadzone + `0x04` stick sensitivity together; RGB updates write `0x1x` R + `0x2x` G + `0x4x` B together).
3. **Exit Write Mode / Commit:**
   - Send `(0x02, 0x35)` (`50 ms` pulse + `50 ms` zero)
   - Send `(0x41, 0x01)` (`50 ms` pulse + `50 ms` zero)

---

## 4. Complete KK3 Max (`NS39`) Register & Settings Map

All registers below are supported on **KK3 Max (`NS39`, `deviceType = 2`)**.
*(Icon meanings verified directly against `setup.gulikit.com/img/settings/*.png` assets, correcting two inverted Chinese debug strings in GuliKit's JS.)*

### 4.1 Register Summary

| Reg | Category | Sub-fields / Sharing | Read Value (`RT`) | Write Value (`Weak`) |
| :--- | :--- | :--- | :--- | :--- |
| `0x01` | Turbo Group 1 | Shared by `A`, `B`, `X` (disjoint codes) | Option code | Option code |
| `0x02` | Turbo Group 2 | Shared by `Y`, `R` (`RB`), `ZR` (`RT`) | Option code | Option code |
| `0x03` | PC Motion Aim Assist | Shared by `L` (`LB`) and `ZL` (`LT`) | Option code | Option code |
| `0x04` | Stick Sensitivity & Deadzone | Shared by Left Sens, Right Sens, Deadzone | Option code | Option code |
| `0x05` | Star-Ring Lighting Mode | Both stick rings | Mode code | Mode code |
| `0x06` | Vibration Mode | Maglev actuator mode | Mode code | Mode code |
| `0x07` | Vibration Intensity | Off / Weak / Medium / Strong | Level code | Level code |
| `0x08` | D-Pad Gate Mode | 8-way vs. 4-way | Mode code | Mode code |
| `0x09` | ABXY Button Layout | PC (Xbox) vs. Switch swap | Layout code | Layout code |
| `0x0A` | Back Paddle **G1** (Left Top) | Target button code | Button code | Button code |
| `0x0B` | Back Paddle **G2** (Left Bottom) | Target button code | Button code | Button code |
| `0x0C` | Back Paddle **G4** (Right Bottom) | Target button code *(note order!)* | Button code | Button code |
| `0x0D` | Back Paddle **G3** (Right Top) | Target button code *(note order!)* | Button code | Button code |
| `0x0E` | Logo LED Active Bank | Normal vs. Special-Function color bank | `0x00` / `0x01` | `0x00` / `0x01` |
| `0x0F` | Factory Reset | Write-only command (`0x00`) | *(not dumped)* | `0x00` |
| `0x18, 0x28, 0x48` | Logo LED — Default RGB | `R, G, B` when all settings are default | `0x00..0xFF` (`0..255`) | `trunc(c / 3)` (`0x00..0x55`) |
| `0x19, 0x29, 0x49` | Logo LED — Special RGB | `R, G, B` when any non-default setting active | `0x00..0xFF` (`0..255`) | `trunc(c / 3)` (`0x00..0x55`) |
| `0x1A, 0x2A, 0x4A` | Left Ring RGB (50% Sens) | `R, G, B` for Left Stick 50% sensitivity | `0x00..0xFF` (`0..255`) | `trunc(c / 3)` (`0x00..0x55`) |
| `0x1B, 0x2B, 0x4B` | Left Ring RGB (100% Sens) | `R, G, B` for Left Stick 100% sensitivity | `0x00..0xFF` (`0..255`) | `trunc(c / 3)` (`0x00..0x55`) |
| `0x1C, 0x2C, 0x4C` | Left Ring RGB (150% Sens) | `R, G, B` for Left Stick 150% sensitivity | `0x00..0xFF` (`0..255`) | `trunc(c / 3)` (`0x00..0x55`) |
| `0x1D, 0x2D, 0x4D` | Right Ring RGB (50% Sens) | `R, G, B` for Right Stick 50% sensitivity | `0x00..0xFF` (`0..255`) | `trunc(c / 3)` (`0x00..0x55`) |
| `0x1E, 0x2E, 0x4E` | Right Ring RGB (100% Sens) | `R, G, B` for Right Stick 100% sensitivity | `0x00..0xFF` (`0..255`) | `trunc(c / 3)` (`0x00..0x55`) |
| `0x1F, 0x2F, 0x4F` | Right Ring RGB (150% Sens) | `R, G, B` for Right Stick 150% sensitivity | `0x00..0xFF` (`0..255`) | `trunc(c / 3)` (`0x00..0x55`) |

---

### 4.2 Detailed Value Tables

#### Vibration Mode (`0x06`) & Vibration Intensity (`0x07`)

| Register | Value | Meaning | UI Icon Asset | Default? |
| :--- | :--- | :--- | :--- | :--- |
| `0x06` | `0x00` | **HD Rumble Mode** (`震动HD模式`) | `motor-hd.png` ("HD") | |
| `0x06` | `0x01` | **Super Haptic / Maglev Mode** (`震动超触觉模式`) | `motor-shake.png` (vertical actuator) | **Default** |
| `0x06` | `0x02` | **Rotor Motor Mode** (`震动转子马达模式`) | `motor-semicircle.png` (eccentric weight) | |
| `0x07` | `0x04` | **Off / Disabled** (`马达不震动`) | `motor-one.png` (`⊘` crossed-out motor) | *(Set on low-battery drop!)* |
| `0x07` | `0x00` | **Low / Weak** (Level 1 — 1 wave arc)* | `motor-two.png` (`((o))` 1 wave ring) | |
| `0x07` | `0x01` | **Medium** (Level 2 — 2 wave arcs) | `motor-three.png` (2 wave rings) | **Default** |
| `0x07` | `0x02` | **High / Strong** (Level 3 — 3 wave arcs)* | `motor-four.png` (3 wave rings) | |

*\*Note on GuliKit JS log typo: The web UI lays out the 4 intensity icons left-to-right as `#motor-right-four` (`0x04`, Off), `#motor-right-three` (`0x00`, 1 wave arc), `#motor-right-two` (`0x01`, 2 wave arcs), `#motor-right-one` (`0x02`, 3 wave arcs). GuliKit's JS developer mislabeled `0x00` and `0x02` in internal `console.log` strings after the reversed DOM IDs; the actual visual icons and monotonic firmware values `0x00 → 0x01 → 0x02` are Weak → Medium → Strong.*

> **Low-Battery Rumble Drop Fix:** When the KK3 Max battery drops below threshold, firmware persists `(0x07, 0x04)` (Vibration Off). Sending Write Mode `(0x01, 0x35), (0x3A, 0x04)` → `(0x07, 0x01)` (or `0x02` for Strong, optionally preceded by `(0x06, 0x01)`) → Exit Mode `(0x02, 0x35), (0x41, 0x01)` immediately restores rumble in ~0.4 s.

---

#### Stick Sensitivity & Center Deadzone (`0x04`)

| Register | Value | Target | Meaning | Default? |
| :--- | :--- | :--- | :--- | :--- |
| `0x04` | `0x00` | Left Stick | **50%** Sensitivity (activates Left Ring Color 1) | |
| `0x04` | `0x01` | Left Stick | **100%** Sensitivity (activates Left Ring Color 2) | **Default** |
| `0x04` | `0x02` | Left Stick | **150%** Sensitivity (activates Left Ring Color 3) | |
| `0x04` | `0x04` | Right Stick | **50%** Sensitivity (activates Right Ring Color 1) | |
| `0x04` | `0x08` | Right Stick | **100%** Sensitivity (activates Right Ring Color 2) | **Default** |
| `0x04` | `0x10` | Right Stick | **150%** Sensitivity (activates Right Ring Color 3) | |
| `0x04` | `0x40` | Both Sticks | **Deadzone On** (standard center deadzone) | **Default** |
| `0x04` | `0x20` | Both Sticks | **Deadzone Off** (zero-deadzone mode) | |

---

#### Face, Bumper & Trigger Turbo / Rapid-Fire (`0x01`, `0x02`)

| Button | Register | Off (Default) | Semi-Auto Turbo (Hold) | Full-Auto Turbo (Toggle) |
| :--- | :--- | :--- | :--- | :--- |
| **A** | `0x01` | `0x00` | `0x11` | `0x18` |
| **B** | `0x01` | `0x04` | `0x08` | `0x10` |
| **X** | `0x01` | `0x20` | `0x40` | `0x60` |
| **Y** | `0x02` | `0x00` | `0x01` | `0x12` |
| **R (`RB` / `R1`)** | `0x02` | `0x04` | `0x08` | `0x10` |
| **ZR (`RT` / `R2`)** | `0x02` | `0x20` | `0x40` | `0x60` |

*(Note: `L` / `LB` and `ZL` / `LT` do not support Turbo; they are dedicated to PC Motion Aim Assist activation below.)*

---

#### PC Motion Aim Assist (`0x03` — `L` / `LB` and `ZL` / `LT` Gyro Trigger)

| Activation Input | Register | Off (Default, `shoulder-four.png`) | Low (1 arc, `shoulder-three.png`) | Medium (2 arcs, `shoulder-two.png`) | High (3 arcs, `shoulder-one.png`) |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **L (`LB` / `L1`)** | `0x03` | `0x00` | `0x01` | `0x02` | `0x04` |
| **ZL (`LT` / `L2`)** | `0x03` | `0x08` | `0x10` | `0x20` | `0x40` |

---

#### D-Pad Mode (`0x08`) & ABXY Layout (`0x09`)

| Register | Value | Setting | Meaning | Default? |
| :--- | :--- | :--- | :--- | :--- |
| `0x08` | `0x00` | D-Pad Mode | **8-Direction** (diagonals enabled, `direction-two.png`) | **Default** |
| `0x08` | `0x01` | D-Pad Mode | **4-Direction** (cardinals only, no diagonals, `direction-one.png`) | |
| `0x09` | `0x00` | ABXY Layout | **PC / Xbox Layout** (`A`=South, `B`=East, `X`=West, `Y`=North) | **Default** |
| `0x09` | `0x01` | ABXY Layout | **Nintendo Switch Layout** (`B`=South, `A`=East, `Y`=West, `X`=North) | |

---

#### Back Paddles `G1`–`G4` Remapping (`0x0A`–`0x0D`)

**Paddle Register Assignment:**
- `0x0A` → **G1** (Left Top Paddle, SVG `#assistant-left-t`)
- `0x0B` → **G2** (Left Bottom Paddle, SVG `#assistant-left-b`)
- `0x0D` → **G3** (Right Top Paddle, SVG `#assistant-right-t`)
- `0x0C` → **G4** (Right Bottom Paddle, SVG `#assistant-right-b`)

*(Note: `0x0C` is G4 and `0x0D` is G3 in both readback `scangamepads()` and write `confirmAssistantSetting()`.)*

**Assignable Target Button Values (identical across `0x0A`, `0x0B`, `0x0C`, `0x0D`):**

| Value | Target Button | Value | Target Button |
| :--- | :--- | :--- | :--- |
| `0x00` | **Unmapped / Disabled** (Default) | `0x25` | **`-` (`SUB` / View / Back)** |
| `0x02` | **`A`** | `0x26` | **`+` (`ADD` / Menu / Start)** |
| `0x03` | **`B`** | `0x2C` | **`L` (`LB` / `L1`)** |
| `0x04` | **`X`** | `0x2D` | **`ZL` (`LT` / `L2`)** |
| `0x05` | **`Y`** | `0x2E` | **`R` (`RB` / `R1`)** |
| `0x20` | **`D-Pad Up`** | `0x2F` | **`ZR` (`RT` / `R2`)** |
| `0x21` | **`D-Pad Down`** | `0x30` | **`L3` (Left Stick Click)** |
| `0x22` | **`D-Pad Left`** | `0x31` | **`R3` (Right Stick Click)** |
| `0x23` | **`D-Pad Right`** | | |

---

#### Star-Ring RGB Mode (`0x05`), Logo LED Mode (`0x0E`) & RGB Color Channels (`0x18..0x4F`)

1. **Star-Ring (Joystick Outer Ring) Mode (`0x05`):**
   - `0x00`: **Solid On** (Default — displays the active sensitivity tier's RGB color on each stick)
   - `0x01`: **Joystick Tracing Light** (`摇杆流光模式` — reactive to stick deflection)
   - `0x02`: **Vibration Tracing Light** (`震动流光模式` — reactive to motor rumble)
   - `0x04`: **Trigger Tracing Light** (`扳机流光模式` — reactive to analog trigger pull)
   - `0x08`: **Off** (`常灭`)

2. **Logo / Status LED Bank Select (`0x0E`):**
   - `0x00`: Select / preview **Normal (Default) Logo Color** (`0x18/0x28/0x48`, default `#FFFFFF`) — active when all settings match factory defaults.
   - `0x01`: Select / preview **Special-Function Logo Color** (`0x19/0x29/0x49`, default `#00C2FF`) — active whenever any non-default setting (turbo, paddle mapping, deadzone off, sensitivity != 100%, etc.) is enabled.

3. **Orthogonal RGB Register Encoding (`0x18..0x4F`):**
   Every RGB channel register ID follows `(channel_mask << 4) | bank_id`:
   - High nibble `channel_mask`: `0x1_` = **Red**, `0x2_` = **Green**, `0x4_` = **Blue**
   - Low nibble `bank_id`:
     - `0x_8`: Logo Default Color (Factory default: `#FFFFFF`)
     - `0x_9`: Logo Special-Function Color (Factory default: `#00C2FF`)
     - `0x_A`: Left Stick Ring — 50% Sensitivity (Factory default: `#FF4242`)
     - `0x_B`: Left Stick Ring — 100% Sensitivity (Factory default: `#00C2FF`)
     - `0x_C`: Left Stick Ring — 150% Sensitivity (Factory default: `#2EFF61`)
     - `0x_D`: Right Stick Ring — 50% Sensitivity (Factory default: `#FF4242`)
     - `0x_E`: Right Stick Ring — 100% Sensitivity (Factory default: `#00C2FF`)
     - `0x_F`: Right Stick Ring — 150% Sensitivity (Factory default: `#2EFF61`)
   - **Payload scaling:**
     - **Write (`Host → Controller`):** `weakByte = trunc(color_8bit / 3)` (`0..85` / `0x00..0x55`).
     - **Read (`Controller → Host`):** `bRightTrigger` is full `0..255` (`0x00..0xFF`); **ACK `weakByte`** must be `trunc(bRightTrigger / 3)`.

---

#### Factory Reset (`0x0F`)

- Write `(0x01, 0x35)` → `(0x3A, 0x04)` → **`(0x0F, 0x00)`** → `(0x02, 0x35)` → `(0x41, 0x01)`.
- Restores all settings above to factory defaults on the controller.

---

### 4.3 Hardware-Only / Unsupported Features (Confirmed Absent from Protocol)

The following KK3 Max features have **no registers** in `gamepadSetting.js` and are hardware-only or on-controller shortcuts:
- **SmartTrigger Digital/Analog Hair-Trigger Switch:** Physical mechanical switches on the rear shell for `ZL`/`ZR`.
- **Custom Multi-Point Stick Curves:** Firmware only exposes the 3 discrete sensitivity tiers (`50%`, `100%`, `150%`) and center deadzone On/Off (`0x04`).
- **Auto-Off / Sleep Timer, Polling Rate, Stick/Gyro Calibration, APG Macro Recording, Global LED Brightness Step:** Handled locally by controller button chords (`Gear + ...`), not exposed over the XInput rumble tunnel.
