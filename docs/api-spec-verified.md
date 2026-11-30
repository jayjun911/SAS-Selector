# S.A.S Selector Verified REST & Web UI Contract

> **Sources Verified**:
> - `/` Web UI HTML/JS: `source html.txt`
> - `/settings` Web UI HTML/JS: `source settings.txt`
> - Original notes: `REST.txt`

---

## 1. Polling & Transport

- **State Endpoint**: `GET http://<host>/api/state` (`Cache-Control: no-store`). Web UI polls every `800 ms`, plus `200 ms` after issuing a command.
- **Command Endpoint**: `POST http://<host>/api/cmd?c=<c>&a=<a>&b=<b>&k=<k>` (empty body, returns `OK`).

## 2. `GET /api/state` JSON Schema

```json
{
  "p": 1,
  "menu": 0,
  "m": 0,
  "src": 1,
  "amp": 0,
  "spk": 1,
  "d": 0,
  "vb": 1,
  "sh": 0,
  "sw": 0,
  "fg": 0,
  "g1": 0,
  "g2": 0,
  "g3": 0,
  "tv": 0,
  "tn": 0,
  "tm": "",
  "l": -99.0,
  "r": -99.0,
  "ch": 3,
  "v333": 1,
  "ssid": "Your-WiFi-SSID",
  "ip": "192.0.2.50"
}
```

### Field Meanings & Lock Rules

| Key | Type | Meaning | UI / Control Rules |
| :--- | :--- | :--- | :--- |
| `p` | `int` | Power (`0`=OFF, `1`=ON) | When `0`, all controls except Power are disabled. |
| `menu` | `int` | Hardware local SETTING menu active (`0`/`1`) | When `1`, **ALL remote controls including Power are disabled** (`lock = S.menu`). |
| `m` | `int` | Mode (`0`=SELECT, `1`=BYPASS [`!v333` only], `2`=COMPARE, `3`=TEST) | When `3`, Source/Amp/Spk hide and TEST UI appears; on `v333==1`, `/settings` Display options are hidden. |
| `src` | `int` | Active Source (`0..ch-1` -> `IN 1..3`) | Disabled when `!p \|\| menu \|\| (m == 1)`. |
| `amp` | `int` | Active Amp (`0..ch-1` -> `AMP 1..3`) | Disabled when `!p \|\| menu`. |
| `spk` | `int` | Active Speaker (`0..ch-1` -> `SPK A..C`) | When `v333 && sw && index > 1`, `SPK C (SUB)` is disabled. |
| `d` | `int` | Display mode | Normal: `0`=FFT, `4`=VU 1, `5`=VU 2, `6`=VU 3, `7`=VU 4, `2`=NONE. Legacy TEST (`!v333 && m==3`): `2`=NONE, `3`=TXT. |
| `vb` | `int` | **Volume Bypass** (`1` = Bypass ON = **Volume OFF**; `0` = Bypass OFF = **Volume ON**) | Polarity is inverted relative to UI `Volume` label! |
| `sh` | `int` | Speaker Gain (`0`=LOW, `1`=HI) | Disabled when `!p \|\| menu`. |
| `sw` | `int` | Subwoofer mode (`0`=OFF, `1`=ON) | Visible when `v333 == 1`; locks `SPK C` as `(SUB)` when `1`. |
| `fg` | `int` | FFT Gain (`0`=0 dB, `1`=+10 dB, `2`=+20 dB) | Disabled when `!p \|\| menu`. |
| `g1`, `g2`, `g3` | `int` | Attenuation (`0..190`, `dB = -v / 2.0`) | For `v333 == 1`: AMP 1 = REF (`0`), `g2` = AMP 2, `g3` = AMP 3. Disabled when `!p \|\| menu \|\| tn`. |
| `tv` | `int` | Test View (`0`=OFF, `1`=AMP 1·2, `2`=AMP 2·3) | Used when `v333 == 1 && m == 3`. |
| `tn` | `int` | Auto-Tune active (`0`/`1`) | Disables Attenuation editing while `1`. |
| `tm` | `string` | Auto-Tune status message | Shown in TEST view when non-empty. |
| `l`, `r` | `double` | Left / Right dB levels | Values `<= -90` display as `--- dB`. |
| `ch` | `int` | Channel count (`3` for `v333 == 1`) | Bounds Source/Amp/Speaker lists. |
| `v333` | `int` | Hardware model flag (`1` = 3-ch S.A.S Selector) | Drives `TEST VIEW`, `Subwoofer`, `AMP 2/3` layout. |
| `ssid` | `string` | Wi-Fi SSID | Read-only status. |
| `ip` | `string` | Device LAN IPv4 | Read-only status. |

## 3. `POST /api/cmd` Command Matrix

| Command (`c`) | `a` | `b` | `k` | Firmware Notes |
| :--- | :--- | :--- | :--- | :--- |
| `power` | `0` | `0` | `0` | **Toggle only!** Explicit On/Off must inspect `p` first and only invoke when `p != target`. Blocked when `menu == 1`. |
| `mode` | `0`, `1`, `2`, `3` | `0` | `0` | `0`=SELECT, `1`=BYPASS (`!v333`), `2`=COMPARE, `3`=TEST. |
| `src` | `0..ch-1` | `0` | `0` | Source `IN 1..3`. |
| `amp` | `0..ch-1` | `0` | `0` | Amp `AMP 1..3`. |
| `spk` | `0..ch-1` | `0` | `0` | Speaker `SPK A..C`; `a > 1` disallowed while `v333 && sw`. |
| `disp` | `0,2,3,4,5,6,7` | `0` | `0` | **Note**: `NONE` is **`2`** (NOT `1` as listed in `REST`). |
| `fftgain` | `0, 1, 2` | `0` | `0` | `0`=0 dB, `1`=+10 dB, `2`=+20 dB. |
| `volbyp` | `0, 1` | `0` | `0` | **`1` = Volume OFF (Bypass ON)**, **`0` = Volume ON (Bypass OFF)**. |
| `spkgain` | `0, 1` | `0` | `0` | `0`=LOW, `1`=HI. |
| `sub` | `0, 1` | `0` | `0` | `0`=OFF, `1`=ON. |
| `att` | `2` or `3` (`1,2` if `!v333`) | `0..190` | `0` / `1` | `0.5 dB` step (`0.0` to `-95.0 dB`). Send `k=0` while dragging (`>120ms` throttle), then `k=1` after `700ms` settle to commit! |
| `view` | `0, 1, 2` | `0` | `0` | Test view selector in `TEST` mode. |
| `tune` | `0, 1, 2` | `0` | `0` | `0`=RESET, `1`=AUTO TUNE, `2`=STOP. |
| `wifioff` | `0` | `0` | `0` | Intentionally excluded from desktop app. |
