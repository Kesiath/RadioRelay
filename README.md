# RadioRelay

RadioRelay is a lightweight UDP voice relay built around tactical radio communication. It provides a Windows client with multiple configurable radios, per-radio push-to-talk bindings, frequency-based routing, optional per-radio passcodes, radio-style audio effects, and a small console server for relaying traffic between connected users.

The project is written in C# on .NET 8. The client is a Windows Forms application using NAudio for local audio I/O, SharpDX DirectInput for joystick/HOTAS button support, Concentus Opus for voice compression, and AES-256-GCM for encrypted radio traffic.

## Features

- Multi-radio Windows client
- Modern responsive dark UI with rounded cards, buttons, status badges, and DPI-safe custom sliders
- Frequency-based voice routing
- Independent PTT A / PTT B bindings per radio
- Keyboard, mouse, joystick, HOTAS, and gamepad PTT support
- Ctrl, Alt, and Shift combinations on any keyboard binding
- Per-radio power switch, on the radio card and bindable to a key
- One keybindings window covering PTT, power, every radio channel, volume, and ICP panel button
- Analog axis control of per-radio receive volume from a HOTAS slider, throttle, or rotary
- Per-radio volume, ear routing, passcode, HUD color, and HUD position
- Local transmit and receive click sounds
- Radio-band audio coloration for HF, VHF, UHF channels
- Optional encrypted radio nets using per-radio passcodes
- Server password support
- User presence and per-channel listener counts
- Transmission overlay / HUD for active TX and RX activity
- Always-visible status bar listing every radio's channel, frequency, and listener count
- Live subtitles: on-device speech-to-text of incoming traffic and your own transmissions
- Comms recorder writing a timestamped text log of a session's radio traffic
- Control lock mode for preventing accidental radio edits during gameplay
- Optional local WebSocket control API for driving every radio setting from another program
- Import/export of operational radio settings
- Server-side admin commands for clients, stats, kicks, bans, and banlist management
- Persistent server IP bans
- Local diagnostic logging
- xUnit test coverage for protocol, server behavior, UI policy, audio helpers, and settings

## Project layout

```text
Client/   Windows Forms client, UI, audio engine, PTT input, networking, control API, transcription
Server/   UDP relay server and admin console
Shared/   Shared protocol, audio codec, radio effects, security, diagnostics
Tests/    xUnit test project
```

## Requirements

### Running the client

- Windows
- A microphone and playback device
- .NET 8 Desktop Runtime, unless using a self-contained published build

### Running the server

- Windows, Linux, or another platform supported by .NET 8
- UDP port access through the host firewall/router
- .NET 8 Runtime, unless using a self-contained published build

### Building from source

- .NET 8 SDK
- Windows is required to build/run the WinForms client and the full test project because the client targets `net8.0-windows`.

## Quick start

### 1. Start the server

From the repository root:

```bash
dotnet run --project Server/RadioRelay.Server.csproj -- 2302
```

With a server password:

```bash
dotnet run --project Server/RadioRelay.Server.csproj -- 2302 myServerPassword
```

The first numeric argument is used as the UDP port. The first non-port argument is used as the server password. If no port is provided, the server defaults to port `2302`.

When running, the server console accepts admin commands:

```text
help
clients
stats
kick <client-id|callsign|ip>
ban <ip>
unban <ip>
banlist
quit
```

### 2. Start the client

From the repository root on Windows:

```bash
dotnet run --project Client/RadioRelay.Client.csproj
```

In the client:

1. Enter the server address.
2. Enter the server UDP port.
3. Enter the server password if the server requires one.
4. Set your callsign.
5. Select input and output audio devices.
6. Configure each radio frequency and passcode as needed.
7. Bind PTT A and/or PTT B for each radio.
8. Click **Connect**.

## Client usage

### Radios

Each radio row represents a separate tunable channel. Frequency determines who can hear whom. Users on the same frequency can hear each other if their passcode/net settings are compatible.

A radio can be configured with:

- Per-channel names and presets
- Frequency
- Volume
- Ear routing
- Per-radio passcode
- HUD color
- PTT A binding
- PTT B binding

### Radio power

Each radio card carries a **PWR** button that switches that radio on or off. A switched-off
radio is silent, stops being counted in channel presence, and cannot transmit, so its PTT
does nothing while it is off.

The power switch is the only thing that switches a radio off. Turning the volume down to
zero simply makes a radio inaudible: it stays on, stays counted in presence, and can still
transmit. That also means a volume control moved all the way down never leaves a radio
unable to come back — moving it up again is enough.

Power is tracked separately from volume, so switching off keeps the level on the volume
slider and switching back on restores it. Power is not a way of losing a carefully set
level.

Power can also be bound to a key, as a toggle or as separate on and off actions — see
[Keybindings](#keybindings). Power state is saved with local settings and is not part of an
operational profile export.

### Frequencies

The server routes voice by frequency. If two users are not on the same frequency, their audio is not relayed to each other for that radio. Frequency matching allows a small tolerance so normal decimal entry differences do not break routing.

### Passcodes and encrypted nets

A blank passcode means the radio is open/unencrypted. A non-blank passcode creates a private encrypted radio net. Only clients using the same passcode on the same frequency can decrypt and hear that traffic. Per-radio passcodes are not sent to the server. The server only sees frequency and a short derived net identifier used for routing/presence. Actual voice payload encryption is handled client-side with AES-256-GCM.

### PTT bindings

Each radio supports two independent PTT slots:

- PTT A
- PTT B

Either binding can key the radio. This allows setups such as a HOTAS button plus a keyboard fallback. Holding both at once still counts as one active transmission; releasing one while the other is still held does not end the transmission. PTT bindings can use supported keyboard, mouse, joystick, HOTAS, or gamepad input, and keyboard bindings can include Ctrl, Alt, and Shift — see [Key combinations](#key-combinations).

Both slots can also be bound from the [Keybindings](#keybindings) window, which shows the same two bindings as the radio cards.

### Keybindings

**Bindings** in the Controls section opens a window that gathers every binding in one
place, assignable to keyboard keys, mouse side buttons, or joystick/HOTAS buttons:

- Each radio's **PTT A** and **PTT B** slots, the same two bindings shown on the radio
  cards; changing one updates the other immediately
- Each radio's power switch, as **toggle**, **on**, and **off** actions
- Each radio's nine channel presets, so a channel can be selected directly
- Each radio's receive volume, as separate up and down steps of 5%
- Each radio's receive volume as an **analog axis** (see below)
- Each ICP panel button: the three radio selectors, the nine keypad keys, ENTER, and EXIT
- **Subtitles**, as **toggle**, **on**, and **off** actions, plus **RECORD COMMS** to
  start and stop a comms log. On and off suit a two-position HOTAS switch, which has to
  end up in a known state however many times it is flipped; toggle suits a spare key.

Click a slot, then press the input to bind it. Pressing Escape while a slot is
listening clears that binding instead. Slots sharing one input with another action are
highlighted so accidental double bindings are visible. Channel and volume hotkeys stay
active while controls are locked, matching the ICP panel. These bindings are stored with
local settings and are not part of an operational profile export.

#### Key combinations

Any keyboard binding can be qualified with **Ctrl**, **Alt**, and **Shift** in any
combination. Hold the modifiers while binding and press the key: the slot records, for
example, `Ctrl+1` or `Ctrl+Alt+Shift+F5`. This is what makes a single key row usable more
than once, so `1` through `9` can select one radio's channels while `Ctrl+1` through
`Ctrl+9` select another's.

Matching is exact. `Ctrl+1` fires only while Ctrl alone is held, and a binding with no
modifiers fires only while none are held — otherwise `1` and `Ctrl+1` could not tell
themselves apart. Note this also means a plain binding no longer fires while an unrelated
modifier happens to be down.

Releasing is never gated: a PTT combination ends its transmission on the key release even
if the modifier was let go first, so a radio cannot be left keyed.

A modifier on its own is still bindable, which keeps PTT on a bare Ctrl or Shift working.
Since a held modifier may be on its way to a combination, such a binding is recorded when
the modifier is released rather than when it is pressed. Mouse and joystick bindings ignore
modifier state entirely, so a HOTAS PTT keeps working whatever the keyboard is doing.

#### Volume axes

Each radio has a **Volume axis** slot that accepts an analog control such as a HOTAS
slider, throttle, or rotary. Click the slot, then move the axis toward the position you
want to read as maximum volume — that direction is recorded, so an axis that rests at the
"wrong" end still works without a separate invert setting.

Full axis travel spans the same 0% to 300% range as the on-screen volume slider, so the
axis behaves like holding that slider. A bound axis takes over only when it is moved: the
saved volume is kept on startup rather than being snapped to wherever the hardware happens
to be resting. The on-screen slider and the volume step hotkeys stay usable, and the next
axis movement takes control again. Volume changes driven by an axis are written to settings
when the client closes.

### Audio controls

The client includes controls for:

- Input device
- Output device
- Input gain
- TX click volume
- RX click volume
- Talk-over/interference warning volume
- Per-radio receive volume, where zero means inaudible rather than switched off

The audio engine applies radio-style filtering and compression to simulate different bands and channel types.

### HUD / transmission overlay

The overlay shows active transmit and receive activity. Each radio can have its own HUD color. HUD positions can be customized and are saved with local settings.

Use **Customize HUD** to reposition HUD elements, then finish customization when done.

### Radio status bar

A single always-visible status line summarises every radio at a glance:

```text
RADIO 1 CH1 251.000 3 u | RADIO 2 CH2 305.000 0 u | RADIO 3 CH1 100.000 1 u
```

Each entry shows the radio name, its selected channel, its tuned frequency, and how many
users are on that frequency. The name is drawn in that radio's HUD color, and a
switched-off radio is dimmed so gaps in coverage are obvious at a glance.

The bar is click-through, so it never intercepts mouse input meant for a game. It stays
centred at the top of the screen until it is moved: use **Customize HUD** to drag it
anywhere, and its position is saved with local settings. **Hide Status Bar** /
**Show Status Bar** toggles it, and that choice is saved too.

### Subtitles

Subtitles transcribe radio traffic and show it on screen, so a call you were too busy to
catch is still readable a moment later:

```text
VIPER 1-1: Contact, two bandits, bullseye 270 for 40.
> YOU:     Copy, engaging.
TOWER:     Cleared for takeoff runway two seven.
```

Each line is prefixed with the speaker's callsign, coloured by the radio the traffic
arrived on, and fades out after a few seconds. Your own transmissions are marked with
`>`. Like the other overlays it is click-through, positioned with **Customize HUD**, and
its placement is saved with local settings.

**Transcription runs entirely on this machine.** No audio and no text is sent anywhere,
there is no account and no API key, and it works offline once the model is downloaded.

Text appears when the sender unkeys rather than word-by-word while they speak. Radio
traffic is short bursts, so in practice a line lands about half a second to a second and a
half after someone stops talking, and waiting for the full transmission is both far more
accurate and far cheaper on CPU. The speaker's callsign appears immediately with a `…`
placeholder, so you always know who is talking before the words arrive.

#### Setting it up

Press **Subtitles Off** in the Controls strip. The first time, a setup window offers a
speech model to download into `%AppData%\RadioRelay\models\`:

| Model | Size | Notes |
|---|---|---|
| Tiny (English) | 75 MB | Fastest, lowest CPU. Struggles with callsigns and heavy accents. |
| **Base (English)** | **141 MB** | **Recommended.** Good accuracy at a modest CPU cost. |
| Small (English) | 465 MB | Best accuracy, noticeably heavier. |

Downloads resume if interrupted and are checksum-verified before use, so a truncated or
corrupted file is never loaded. If you already have a `ggml-*.bin` file, **Use Existing
File…** imports it instead, which is handy on a machine with no internet access.

Transcription only runs while someone is actually talking, so it costs nothing when the
net is quiet. During a transmission it will use up to a few CPU cores for a fraction of a
second. If that is noticeable in a game, drop to the Tiny model.

Subtitle settings are local to the machine and are deliberately left out of exported
profiles: the model is a per-machine download and the CPU cost is a per-machine decision.

### Comms recorder

With subtitles on, **Record Off** starts a comms log for the session and writes it to
`%AppData%\RadioRelay\transcripts\`:

```text
=== RadioRelay comms log — 2026-08-17 14:31:02 ===
=== Callsign: VIPER 1-2 | RadioRelay 1.6.7 ===
=== RADIO 1 251.000 | RADIO 2 305.000 | RADIO 3 100.000 ===

[14:32:05] RADIO 1  251.000   VIPER 1-1  : Contact, two bandits,
                                           bullseye 270 for 40.
[14:32:11] RADIO 1  251.000   > YOU      : Copy, engaging.
[14:32:19] RADIO 2  305.000   TOWER      : Cleared for takeoff
                                           runway two seven.

=== Session ended 14:58:44 — 37 transmissions ===
```

Each recording is its own timestamped file, so one sortie is one file and nothing grows
without limit. Lines are written as they happen, so a crash keeps everything up to that
moment. **Open Comms Logs** in the subtitles window opens the folder.

Recording never starts on its own — it is always a deliberate choice, and it stops when
subtitles are switched off or the client closes. It can be bound to a key or a HOTAS
button as **Subtitles → RECORD COMMS** in the keybindings window, which is easier than
alt-tabbing before a sortie.

Both subtitles and recording report their state over the [control API](docs/control-api.md)
via `transcription.get` and the `transcription.changed` event, so an external panel or
Stream Deck can show whether they are running. Transcript text is never sent over the API.

Comms logs are plain text records of what people said, kept until you delete them, and
they are never touched by profile export.

### Control lock

Control lock prevents accidental changes to radio controls while the app is in use. This is useful once the correct frequencies, passcodes, and PTT bindings are configured.

### Settings import/export

The client stores local settings under:

```text
%AppData%\RadioRelay\settings.json
```

The export/import feature is designed for operational radio settings, including:

- Server IP
- Port
- Server password
- Radio names
- Frequencies
- Radio passcodes

It intentionally does not have to replace every local preference, such as personal device choices, HUD placement, or subtitle and comms-log settings.

## Control API

The client can expose a local WebSocket API so another program — a game integration,
a Stream Deck plugin, a hardware panel, a script — can drive the radios. Anything the
radio cards do is available: channel, frequency, passcode, volume, power, ear routing,
HUD color, presets, and push-to-talk, plus connection, audio, and app settings.

The API is **off by default**. It grants full control of the radios to anything that
can reach its port, so it is only ever running because it was switched on deliberately.

Switch it on in `%AppData%\RadioRelay\settings.json`:

```json
{
  "ControlApi": {
    "Enabled": true,
    "Port": 8765,
    "BindAddress": "127.0.0.1",
    "Token": ""
  }
}
```

or on the command line, which overrides the saved settings for that run only:

```text
RadioRelay.exe --api                                      Listen on 127.0.0.1:8765
RadioRelay.exe --api-port 9100                            Use a different port
RadioRelay.exe --api-token <token>                        Require a token
RadioRelay.exe --api-bind 0.0.0.0 --api-token <token>     Listen on the network
RadioRelay.exe --no-api                                   Force it off for this run
```

The endpoint is written to the client log when it starts. Loopback needs no token;
binding beyond it requires one of at least 16 characters, and the client refuses to
listen without it.

The protocol is JSON text frames, one response per request:

```json
{ "id": 1, "command": "radio.setFrequency", "params": { "radio": 0, "frequency": 251.000 } }
```

```json
{ "type": "response", "id": 1, "command": "radio.setFrequency", "ok": true, "result": { "radio": {} } }
```

See **[docs/control-api.md](docs/control-api.md)** for the full command and event
reference, authentication, state objects, worked examples in Python, Node, and C#, and
troubleshooting.

## License

MIT License
