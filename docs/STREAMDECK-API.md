# Stream Deck local API v1

Enable **Settings → Stream Deck Integration** (**설정 → Stream Deck 연동**) in the normal Windows mixer. The setting starts off and is saved locally. The mixer opens one same-user named pipe when enabled. Elevated, read-only, mock and preview app modes never open the production pipe.

- Pipe name: `ToppingEnhanced.StreamDeck.v1`
- Node address: `\\.\pipe\ToppingEnhanced.StreamDeck.v1`
- Transport: UTF-8 compact JSON, one message per line, LF delimiter. CRLF requests are accepted.
- Local only, one client at a time. Reconnect with backoff and build the display from the new snapshot.

## State

The server sends a full snapshot on connect, on changes at up to about 11 updates per second, and roughly every two seconds while idle. Every snapshot replaces the previous one. The hardware lock does not prevent software mixer commands on otherwise writable targets.

~~~json
{"v":1,"type":"state","online":true,"locked":true,"targets":[{"id":"virtual:0","name":"Example Chat","available":true,"writable":true,"db":-3,"muted":false,"off":false,"minDb":-60,"maxDb":12,"peak":-14,"peakL":-23,"peakR":-14}]}
~~~

Use `available` and `writable` to distinguish missing targets and controls that cannot currently be changed. A target keeps its ID across renames, slot removal and mode changes. A fader can report a gain in dB, mute state, and an independent off state. Gates report `enabled` instead. The optional fader and gate values are omitted when unknown.

`peak` remains the hottest measured side, or the single measured level, in dBFS. It is null when there is no recent measurement. `peakL` and `peakR` are optional, nullable dBFS values from independent left and right measurements. A missing side is omitted. Mono inputs expose only `peak`. Unlinked side targets may report their measured side along with `peak`. Stream sends have no per-send meter. The mixer drops expired and unavailable readings without duplicating a mono value into stereo.

| ID | Source |
|---|---|
| `virtual:0` … `virtual:11` | Active virtual Playback slots |
| `loopback:0` … `loopback:11` | Enabled individual capture loopbacks of active slots |
| `bus:0` … `bus:3` | Playback masters, including DAW mode |
| `send:0` … `send:11`, `stream` | Sends from active slots and Stream Mix master while its recording endpoint is confirmed |
| `input:0` … `input:2` | Analog 1, Analog 2 and Mobile input |
| `output:0` … `output:2` | Main, Mobile and optical output |
| `hwloop:0` … `hwloop:2` | The three hardware loopback pairs |
| `gate:headphones`, `gate:trs`, `gate:aux` | Main physical output enable switches |

Linked output and hardware loopback pairs use the unsuffixed ID. Unlinked pairs expose only `:l` and `:r` as available. For example, `output:0:l` is the Main left output and `hwloop:2:r` is the third hardware loopback right side. Keep any saved binding when its target becomes unavailable.

## Commands

~~~json
{"v":1,"id":"key-42","op":"adjust","target":"virtual:0","value":-1}
{"v":1,"type":"result","id":"key-42","ok":true}
~~~

| Operation | Target | Value |
|---|---|---|
| `adjust` | Fader | Nonzero integer dB delta, clamped at the target's limits |
| `set` | Fader | Integer dB in the target's published range |
| `toggleMute`, `mute` | Fader | Omit for toggle, or send a boolean for `mute` |
| `toggleGate`, `gate` | Gate | Omit for toggle, or send a boolean for `gate` |
| `show`, `hide`, `snapshot` | Omit | Omit |

Use unique request IDs of 1–64 ASCII letters, digits, dots, dashes, underscores or colons. The server accepts operation values in the signed range −120 through 120 before applying target limits. It caps each request at 4,096 bytes and bounds the pending command queue. Oversized, unidentifiable or overloaded input closes the pipe. `snapshot` acknowledges the request and schedules a full state refresh.

A rejected command returns `ok:false` and a short code such as `invalid_request`, `invalid_version`, `invalid_target`, `invalid_value`, `unsupported`, `read_only`, `unavailable`, `locked`, `offline`, `busy`, or `failed`. `busy` means the mixer has a conflicting change in progress. Let the following snapshot drive the controls. Software fader edits are acknowledged after the DSP exchange and hardware edits after the hardware backend accepts them. A lost session drops queued commands. An already-started device operation can finish. Do not replay prior requests on reconnect.

This API controls gains, mutes, physical output gates and window visibility. It has no operation to change driver provisioning, arm the device, switch phantom power, enable endpoints, or change routing.

## Offline verification

The application tests create randomized pipes under `ToppingEnhanced.StreamDeck.test.*` and use a fake mixer on the WPF dispatcher. Set `TOPPING_STREAMDECK_NODE_TEST=1` along with `TOPPING_LIVE_SMOKE=0` to also run the Node `net` client in the WPF fixture. This uses the local Node executable and the same isolated pipe as the .NET client.
