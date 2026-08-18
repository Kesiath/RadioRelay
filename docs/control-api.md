# RadioRelay Control API

The RadioRelay client can expose a local WebSocket API so another program can drive the
radios: a game integration, a Stream Deck plugin, a hardware panel, a voice assistant,
or a script. Anything the radio cards do is available — channel, frequency, passcode,
volume, power, ear routing, HUD colour, presets, and push-to-talk — plus the relay
connection, audio devices and levels, and app settings.

The API is **off by default**. It hands full control of the radios to anything that can
reach its port, so it only ever runs because it was switched on deliberately.

- [Enabling the API](#enabling-the-api)
- [Connecting](#connecting)
- [Authentication](#authentication)
- [Message format](#message-format)
- [Addressing radios](#addressing-radios)
- [Values and ranges](#values-and-ranges)
- [Command reference](#command-reference)
- [Event reference](#event-reference)
- [State objects](#state-objects)
- [Examples](#examples)
- [Behaviour worth knowing](#behaviour-worth-knowing)
- [Limits](#limits)
- [Troubleshooting](#troubleshooting)

## Enabling the API

### From settings

Add a `ControlApi` block to `%AppData%\RadioRelay\settings.json` and restart the client:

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

| Field | Default | Meaning |
| --- | --- | --- |
| `Enabled` | `false` | Whether the listener starts at all |
| `Port` | `8765` | TCP port, 1-65535 |
| `BindAddress` | `"127.0.0.1"` | `127.0.0.1`, `localhost`, `any`, `0.0.0.0`, or any local IP |
| `Token` | `""` | Blank means no authentication; required beyond loopback |

The token is stored in plain text, exactly as radio passcodes and the server password
already are.

### From the command line

Command-line switches override the saved settings for that run only, which suits a
launcher or a per-game profile:

```text
RadioRelay.exe --api                                      Listen on 127.0.0.1:8765
RadioRelay.exe --api-port 9100                            Use a different port
RadioRelay.exe --api-token <token>                        Require a token
RadioRelay.exe --api-bind 0.0.0.0 --api-token <token>     Listen on the network
RadioRelay.exe --no-api                                   Force it off for this run
```

Any `--api-*` switch implies `--api`, so a launcher only needs the settings it cares
about. Both `--api-port 9100` and `--api-port=9100` work; use the `=` form if a value
could start with a dash. `--api=false` switches the API off even when other `--api-*`
switches are present.

The endpoint appears in the client log when it starts:

```text
14:22:07  Control API listening on ws://127.0.0.1:8765/.
```

An unrecognised switch is named in the log rather than silently ignored.

### Listening beyond loopback

Binding to anything other than loopback requires a token of at least 16 characters. The
client refuses to start the listener without one and says so in the log:

```text
14:22:07  Control API not started: Control API bound to 0.0.0.0 needs a token of at least 16 characters.
```

## Connecting

Open a WebSocket to the endpoint. The path is not significant, so `/` is fine:

```text
ws://127.0.0.1:8765/
```

The first message is always an `api.ready` event, sent before any request and regardless
of subscriptions:

```json
{
  "type": "event",
  "event": "api.ready",
  "data": {
    "name": "RadioRelay",
    "version": "1.6.7",
    "protocolVersion": 1,
    "authRequired": false,
    "authenticated": true,
    "events": ["radios", "activity", "presence", "connection", "log"]
  }
}
```

Read `protocolVersion` if you intend to support more than one client build. `api.hello`
returns the same information on demand, plus `radioCount`.

## Authentication

When no token is configured, every session is authenticated from the moment it connects.
When a token is configured, present it in any of three ways.

**During the handshake, as a header.** The session is authenticated before its first
request:

```http
Authorization: Bearer <token>
```

**During the handshake, in the query string.** For clients that cannot set handshake
headers — browsers, mainly:

```text
ws://127.0.0.1:8765/?token=<token>
```

**After connecting, as a command.** Useful when the token is fetched asynchronously:

```json
{ "id": 1, "command": "api.authenticate", "params": { "token": "<token>" } }
```

Until a session authenticates, only `api.hello`, `api.ping`, and `api.authenticate` are
answered. Everything else returns `unauthorized`. A session that connects and never
authenticates is closed after 15 seconds.

Tokens are compared in fixed time, so a wrong token cannot be narrowed down by measuring
how long the rejection takes.

### Browsers

A web page on any site can open a WebSocket to loopback; the same-origin policy does not
prevent it. So a handshake carrying an `Origin` header is refused with **403** unless a
token is configured. To drive the API from a page, configure a token and pass it in the
query string.

## Message format

JSON text frames. Binary frames close the connection.

### Requests

```json
{ "id": 1, "command": "radio.setFrequency", "params": { "radio": 0, "frequency": 251.000 } }
```

| Field | Required | Notes |
| --- | --- | --- |
| `command` | yes | Case-insensitive |
| `id` | no | Any JSON value; echoed back so replies can be matched to calls |
| `params` | depends | Object; property names are case-insensitive |

### Responses

Every request gets exactly one response.

```json
{
  "type": "response",
  "id": 1,
  "command": "radio.setFrequency",
  "ok": true,
  "result": { "radio": { "index": 0, "frequency": 251.0, "...": "..." } }
}
```

```json
{
  "type": "response",
  "id": 1,
  "command": "radio.setFrequency",
  "ok": false,
  "error": { "code": "invalid_params", "message": "Frequency must be 2-999 MHz." }
}
```

| Error code | Meaning |
| --- | --- |
| `invalid_message` | Not valid JSON, or no `command` field |
| `unknown_command` | No such command |
| `invalid_params` | A parameter was missing, malformed, or out of range |
| `unauthorized` | A token is configured and this session has not presented it |
| `unavailable` | The client is starting up or shutting down |
| `failed` | Understood, but the client could not carry it out |

A bad message is answered and the connection stays open. Nothing a caller sends will
drop the session.

### Events

Unsolicited state changes. They can arrive at any time, including between a request and
its response, so match responses by `type` rather than assuming the next frame is yours.

```json
{ "type": "event", "event": "radio.activity", "data": { "index": 0, "activity": "receiving", "...": "..." } }
```

## Addressing radios

Commands that act on one radio take a `radio` parameter, given as either an index or a
name:

```json
{ "radio": 0 }
{ "radio": "RADIO 2" }
{ "radio": "TASK" }
```

Names match either the fixed slot name (`RADIO 1`, `RADIO 2`, `RADIO 3`) or the operator
label typed on the card, ignoring case. Indexes are zero-based and follow the order the
cards appear in. An unknown name lists the ones that do exist:

```json
{ "code": "invalid_params", "message": "No radio named 'SATCOM'. Known radios: \"RADIO 1\", \"RADIO 2\", \"RADIO 3\"." }
```

Slot names are stable; operator labels are not, so prefer the index or the slot name in
anything long-lived.

## Values and ranges

| Value | Range | Notes |
| --- | --- | --- |
| `frequency` | 2.000-999.000 MHz | Rounded to three decimals |
| `channel` | 1-9 | Preset slots |
| `volumePercent` | 0-300 | The slider, where 100 is unity |
| `volume` | 0.0-3.0 | The same level as a gain |
| `ear` | `left`, `right`, `both` | Also accepts `l`, `r`, `centre`, `center`, `stereo` |
| `hudColor` | `#RRGGBB` or `#AARRGGBB` | The `#` is optional; always reported as `#RRGGBB` |
| `passcode` | any string | Blank means an unencrypted net |
| `pttReleaseDelayMs` | 0-2000 | |
| `port` | 1-65535 | |
| `inputGain`, `inputClickVolume`, `outputClickVolume`, `talkOverWarningVolume`, `passthroughVolume` | 0.0-3.0 | 1.0 is unity |
| `applicationAmbienceGain` | 0.0-1.0 | Narrower than the other levels |

Out-of-range values are refused with `invalid_params` rather than clamped, so a bug in a
controller shows up instead of quietly producing the wrong setting. The one exception is
`radio.adjustVolume`, which is a relative nudge and stops at the ends of the slider.

## Command reference

Commands are case-insensitive. Parameters marked *optional* may be omitted; commands
that take several optional fields need at least one.

### Session

| Command | Parameters | Result |
| --- | --- | --- |
| `api.hello` | — | `name`, `version`, `protocolVersion`, `authRequired`, `authenticated`, `radioCount`, `events` |
| `api.ping` | — | `{ "pong": true }` |
| `api.authenticate` | `token` | `{ "authenticated": true }` |
| `api.subscribe` | `events` | `{ "subscriptions": [...] }` |
| `api.unsubscribe` | `events` | `{ "subscriptions": [...] }` |

`events` is a stream name or an array of them: `radios`, `activity`, `presence`,
`connection`, `log`. `"*"` or `"all"` means every stream. Sessions start subscribed to
everything.

### State

| Command | Parameters | Result |
| --- | --- | --- |
| `state.get` | — | `app`, `connection`, `audio`, `transcription`, `radios` |

### Radios

| Command | Parameters | Result |
| --- | --- | --- |
| `radio.list` | — | `{ "radios": [...] }` |
| `radio.get` | `radio` | `{ "radio": {...} }` |
| `radio.set` | `radio`, plus any of `channel`, `frequency`, `passcode`, `channelName`, `name`, `volumePercent` or `volume`, `poweredOn`, `ear`, `hudColor` | `{ "radio": {...} }` |
| `radio.setFrequency` | `radio`, `frequency` | `{ "radio": {...} }` |
| `radio.setChannel` | `radio`, `channel` | `{ "radio": {...} }` |
| `radio.setChannelName` | `radio`, `name` | `{ "radio": {...} }` |
| `radio.setName` | `radio`, `name` | `{ "radio": {...} }` |
| `radio.setPasscode` | `radio`, `passcode` | `{ "radio": {...} }` |
| `radio.setVolume` | `radio`, `volumePercent` or `volume` | `{ "radio": {...} }` |
| `radio.adjustVolume` | `radio`, `deltaPercent` | `{ "radio": {...} }` |
| `radio.setPower` | `radio`, `on` | `{ "radio": {...} }` |
| `radio.togglePower` | `radio` | `{ "radio": {...} }` |
| `radio.setEar` | `radio`, `ear` | `{ "radio": {...} }` |
| `radio.setHudColor` | `radio`, `color` | `{ "radio": {...} }` |
| `radio.getPresets` | `radio` | `index`, `name`, `presets` |
| `radio.setPreset` | `radio`, `channel`, plus any of `name`, `frequency`, `passcode` | `{ "radio": {...} }` |
| `radio.transmit` | `radio`, `transmit` | `{ "radio": {...} }` |

In `radio.set`, `channel` is applied first, because selecting a preset loads its
frequency and passcode — so a `frequency` in the same call overrides what the preset
brought in. That makes "go to channel 3, but on this frequency" a single call.

`radio.setPreset` edits a stored preset **without** tuning to it, unless it happens to be
the one currently selected, in which case the radio moves with it.

`radio.transmit` keys the radio exactly as a bound PTT would, including the local click
and the release tail. Keying a switched-off radio fails with `failed` rather than
transmitting into nothing.

### Connection

| Command | Parameters | Result |
| --- | --- | --- |
| `connection.get` | — | Connection state |
| `connection.set` | any of `host`, `port`, `password`, `callsign` | Connection state |
| `connection.connect` | — | Connection state |
| `connection.disconnect` | — | Connection state |

`server` is accepted as an alias for `host`. The server password is write-only; state
reports `hasPassword` instead.

### Audio

| Command | Parameters | Result |
| --- | --- | --- |
| `audio.get` | — | Audio state |
| `audio.getDevices` | — | `inputs`, `outputs`, `passthroughEndpoints` |
| `audio.set` | any of `inputDeviceIndex`, `outputDeviceIndex`, `inputGain`, `inputClickVolume`, `outputClickVolume`, `talkOverWarningVolume`, `passthroughVolume`, `applicationAmbienceGain`, `micTestActive` | Audio state |
| `audio.setMicTest` | `active` | Audio state |

Device indexes come from `audio.getDevices`. Index `-1` is the system default. An index
with no matching device is refused rather than falling back to the first one.

### App

| Command | Parameters | Result |
| --- | --- | --- |
| `app.get` | — | App state |
| `app.set` | any of `controlLocked`, `statusBarVisible`, `pttReleaseDelayMs` | App state |
| `app.saveSettings` | — | `{ "saved": true }` |

### Transcription

| Command | Parameters | Result |
| --- | --- | --- |
| `transcription.get` | — | Transcription state |

Read-only. Subtitles and comms recording are switched on from the client, either with the
toolbar buttons or with the bindable **Subtitles** actions.

## Event reference

| Event | Stream | Sent when |
| --- | --- | --- |
| `api.ready` | always | On connect, before any request |
| `radios.changed` | `radios` | Any radio setting changes, from the API or the UI |
| `radio.activity` | `activity` | A radio starts or stops transmitting or receiving |
| `presence.changed` | `presence` | The relay reports new listener counts |
| `connection.changed` | `connection` | The relay connection status changes |
| `log.message` | `log` | A line is added to the client log |
| `transcription.changed` | `transcription` | Subtitles or comms recording start or stop |

`transcription.changed` carries the same object as `transcription.get`. It is sent
immediately rather than coalesced, so a panel lamp follows the button without a delay,
and identical state is never resent.

`radios.changed` carries the full radio list, not a delta:

```json
{ "type": "event", "event": "radios.changed", "data": { "radios": [ { "index": 0, "...": "..." } ] } }
```

`radio.activity` is per-radio and immediate:

```json
{
  "type": "event",
  "event": "radio.activity",
  "data": {
    "index": 0,
    "name": "RADIO 1",
    "displayName": "CMD",
    "activity": "receiving",
    "transmitting": false,
    "receiving": true,
    "poweredOn": true
  }
}
```

`presence.changed` reports who is on each frequency, when the relay supplies names:

```json
{
  "type": "event",
  "event": "presence.changed",
  "data": {
    "totalUsers": 4,
    "radios": [
      { "index": 0, "name": "RADIO 1", "frequency": 251.0, "userCount": 3, "members": ["HAWK", "VIPER"] }
    ]
  }
}
```

## State objects

### Radio

```json
{
  "index": 0,
  "name": "RADIO 1",
  "displayName": "CMD",
  "localName": "CMD",
  "frequency": 251.0,
  "defaultFrequency": 251.0,
  "channel": 1,
  "channelName": "VOID COMMON",
  "passcode": "",
  "encrypted": false,
  "poweredOn": true,
  "volumePercent": 100,
  "volume": 1.0,
  "ear": "both",
  "hudColor": "#5AA0EB",
  "isIntercom": false,
  "userCount": 3,
  "activity": "idle",
  "transmitting": false,
  "pttPrimary": "Joystick button 13",
  "pttSecondary": "",
  "presets": [
    { "channel": 1, "name": "VOID COMMON", "frequency": 251.0, "passcode": "", "encrypted": false }
  ]
}
```

`name` is the fixed slot name and is always addressable. `localName` is the operator
label, and `displayName` is whichever of the two is shown on the card. `activity` is
`idle`, `transmitting`, or `receiving`. `pttPrimary` and `pttSecondary` are read-only
descriptions of the bound inputs; bindings are set in the client, not over the API.

### Connection

```json
{
  "status": "connected",
  "connected": true,
  "host": "relay.example.com",
  "port": 2302,
  "callsign": "HAWK",
  "hasPassword": true,
  "totalUsers": 4
}
```

`status` is `disconnected`, `connecting`, `connected`, or `error`.

### Audio

```json
{
  "inputDeviceIndex": 0,
  "inputDeviceName": "Microphone (USB Audio)",
  "outputDeviceIndex": -1,
  "outputDeviceName": "Default speakers",
  "passthroughDeviceId": null,
  "passthroughDeviceName": "None",
  "inputGain": 1.0,
  "inputClickVolume": 1.0,
  "outputClickVolume": 1.0,
  "talkOverWarningVolume": 1.0,
  "passthroughVolume": 1.0,
  "applicationAmbienceGain": 0.38,
  "micTestActive": false
}
```

### App

```json
{
  "version": "1.6.7",
  "controlLocked": false,
  "statusBarVisible": true,
  "hudEditMode": false,
  "pttReleaseDelayMs": 200,
  "radioCount": 3
}
```

### Transcription

```json
{
  "subtitlesEnabled": true,
  "subtitlesStarting": false,
  "modelInstalled": true,
  "model": "base.en",
  "modelDisplayName": "Base (English)",
  "transcribeReceive": true,
  "transcribeTransmit": true,
  "recording": true,
  "recordingPath": "C:\\Users\\you\\AppData\\Roaming\\RadioRelay\\transcripts\\comms-2026-08-17_143102.txt",
  "recordedTransmissions": 37
}
```

| Field | Meaning |
| --- | --- |
| `subtitlesEnabled` | The speech engine is running and audio is being transcribed |
| `subtitlesStarting` | The model is loading; neither on nor off yet |
| `modelInstalled` | False when the selected model has not been downloaded |
| `model` / `modelDisplayName` | Selected tier, e.g. `tiny.en`, `base.en`, `small.en` |
| `transcribeReceive` / `transcribeTransmit` | Which directions are transcribed |
| `recording` | A comms log is being written |
| `recordingPath` | Log in progress; absent when not recording |
| `recordedTransmissions` | Transmissions written to the log in progress |

`subtitlesStarting` exists so a controller can tell "off" from "still loading": the larger
models take a moment to read from disk, and a lamp that goes straight from off to on would
look like the button had not registered.

## Examples

### Python

```python
import asyncio
import json
import websockets


class RadioRelay:
    def __init__(self, url="ws://127.0.0.1:8765/", token=None):
        self.url = url
        self.token = token
        self.next_id = 0

    async def __aenter__(self):
        self.ws = await websockets.connect(self.url)
        self.ready = json.loads(await self.ws.recv())["data"]
        if self.ready["authRequired"] and not self.ready["authenticated"]:
            await self.call("api.authenticate", token=self.token)
        return self

    async def __aexit__(self, *exc):
        await self.ws.close()

    async def call(self, command, **params):
        self.next_id += 1
        request_id = self.next_id
        await self.ws.send(json.dumps({
            "id": request_id,
            "command": command,
            "params": params or None,
        }))

        while True:
            message = json.loads(await self.ws.recv())
            if message["type"] != "response" or message.get("id") != request_id:
                continue                      # An event, or a reply to something else.
            if not message["ok"]:
                raise RuntimeError(f"{message['error']['code']}: {message['error']['message']}")
            return message.get("result")


async def main():
    async with RadioRelay() as radio:
        state = await radio.call("state.get")
        for entry in state["radios"]:
            print(f"{entry['name']}: ch{entry['channel']} {entry['frequency']:.3f} MHz")

        await radio.call("radio.setChannel", radio="RADIO 1", channel=3)
        await radio.call("radio.setVolume", radio=0, volumePercent=150)

        await radio.call("radio.transmit", radio=0, transmit=True)
        await asyncio.sleep(2)
        await radio.call("radio.transmit", radio=0, transmit=False)


asyncio.run(main())
```

Watching events instead of issuing commands:

```python
async def watch():
    async with websockets.connect("ws://127.0.0.1:8765/") as ws:
        await ws.send(json.dumps({"command": "api.unsubscribe", "params": {"events": "*"}}))
        await ws.send(json.dumps({"command": "api.subscribe", "params": {"events": "activity"}}))

        async for raw in ws:
            message = json.loads(raw)
            if message.get("event") == "radio.activity":
                data = message["data"]
                print(f"{data['displayName']}: {data['activity']}")
```

### Node.js

```js
import WebSocket from "ws";

const ws = new WebSocket("ws://127.0.0.1:8765/");
const pending = new Map();
let nextId = 0;

ws.on("message", (raw) => {
  const message = JSON.parse(raw);
  if (message.type === "event") {
    if (message.event === "radios.changed") console.log(message.data.radios.length, "radios");
    return;
  }
  const resolver = pending.get(message.id);
  if (!resolver) return;
  pending.delete(message.id);
  message.ok ? resolver.resolve(message.result) : resolver.reject(new Error(message.error.message));
});

function call(command, params) {
  const id = ++nextId;
  ws.send(JSON.stringify({ id, command, params }));
  return new Promise((resolve, reject) => pending.set(id, { resolve, reject }));
}

ws.on("open", async () => {
  await call("radio.setFrequency", { radio: "RADIO 2", frequency: 305.0 });
  await call("radio.setPower", { radio: 2, on: false });
  console.log(await call("state.get"));
});
```

### C#

```csharp
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

using var socket = new ClientWebSocket();
// socket.Options.SetRequestHeader("Authorization", "Bearer <token>");
await socket.ConnectAsync(new Uri("ws://127.0.0.1:8765/"), CancellationToken.None);

async Task<JsonElement> ReceiveAsync()
{
    var buffer = new byte[64 * 1024];
    using var message = new MemoryStream();
    WebSocketReceiveResult result;
    do
    {
        result = await socket.ReceiveAsync(buffer, CancellationToken.None);
        message.Write(buffer, 0, result.Count);
    }
    while (!result.EndOfMessage);

    return JsonDocument.Parse(message.ToArray()).RootElement.Clone();
}

async Task<JsonElement> CallAsync(string request)
{
    await socket.SendAsync(Encoding.UTF8.GetBytes(request), WebSocketMessageType.Text, true, CancellationToken.None);
    while (true)
    {
        var message = await ReceiveAsync();
        if (message.GetProperty("type").GetString() == "response") return message;
    }
}

await ReceiveAsync(); // api.ready
var response = await CallAsync("""{"id":1,"command":"radio.setVolume","params":{"radio":0,"volume":1.5}}""");
Console.WriteLine(response);
```

### Browser

A page needs a configured token, because untokened handshakes carrying an `Origin`
header are refused:

```js
const ws = new WebSocket("ws://127.0.0.1:8765/?token=" + encodeURIComponent(token));

ws.onmessage = (event) => {
  const message = JSON.parse(event.data);
  if (message.event === "radios.changed") render(message.data.radios);
};

ws.onopen = () => ws.send(JSON.stringify({ command: "state.get" }));
```

## Behaviour worth knowing

**The API and the UI are the same path.** `radio.setFrequency` moves the same control a
person would, so a command and a mouse click cannot drift apart, and every API change
shows up on the card, the HUD, and the status bar immediately.

**The control lock does not gate the API.** That lock guards against stray clicks during
gameplay — exactly when a controlling program is expected to be driving the radios.
Read or change it with `app.get` and `app.set`.

**`transmitting` includes the release tail.** After `radio.transmit` with `false`, the
radio keeps transmitting for `pttReleaseDelayMs` so the end of speech is not clipped. The
state reflects what is actually going out, so `transmitting` stays true briefly after the
call returns. Watch `radio.activity` for the real end.

**`radios.changed` is coalesced.** Radio state is published at most every 100 ms, and
identical state is not resent. A volume knob sweeping the slider produces a manageable
stream rather than one event per step. `radio.activity`, `presence.changed`,
`connection.changed`, and `log.message` are sent immediately.

**Settings are written lazily.** Changes made over the API are saved about a second after
the last one, so a high-rate controller does not write to disk on every command. Call
`app.saveSettings` to flush immediately. Settings are also saved when the client exits.

**Keyed radios are released if you disappear.** If a controller disconnects or crashes
while a radio is keyed, the client unkeys it. A dead script cannot hold the microphone
open.

**Several controllers can connect at once.** They all see the same state and the same
events. There is no locking between them, so the last command wins.

**Radio bindings, HUD placement, and settings import/export are not exposed.** They are
set up in the client.

**Transcription is reported but not driven.** Subtitles and comms recording are switched
on from the toolbar or from the bindable **Subtitles** actions, and the API observes the
result. Transcript text itself is never sent over the API: it stays on the machine that
produced it.

## Limits

| Limit | Value | On breach |
| --- | --- | --- |
| Concurrent sessions | 16 | Handshake refused with **503** |
| Message size | 256 KB | Connection closed, `MessageTooBig` |
| Handshake time | 10 s | Connection closed |
| Time to authenticate | 15 s | Connection closed |
| Keep-alive ping | 20 s | — |

Handshake refusals use ordinary HTTP statuses: **400** malformed or not an upgrade,
**403** browser origin without a token, **405** not a GET, **426** WebSocket version
other than 13, **431** headers too large, **503** too many sessions.

## Troubleshooting

**Connection refused.** The API is off, or on a different port. Check the client log for
`Control API listening on ...`. If nothing is there, `Enabled` is false and no `--api`
switch was passed.

**`Control API not started: ... needs a token of at least 16 characters.`** The bind
address is not loopback. Set a longer token or bind to `127.0.0.1`.

**`Control API failed to start: ...`** Usually the port is already in use. Pick another
with `--api-port`.

**Handshake returns 403.** The request carried an `Origin` header and no token is
configured. Configure a token, or connect from a client that does not send `Origin`.

**Every command returns `unauthorized`.** A token is configured and the session has not
presented one. Check `authRequired` and `authenticated` in `api.ready`.

**Commands return `unavailable`.** The client is still starting up or is shutting down.
Reconnect once the window is up.

**Changes do not appear in `settings.json`.** Writes are debounced by about a second.
Call `app.saveSettings` to flush.

**No events arrive.** The session may have unsubscribed. `api.subscribe` with
`{"events": "*"}` restores every stream.
