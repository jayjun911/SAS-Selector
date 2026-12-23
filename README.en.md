# S.A.S Selector Desktop (Windows Native)

> 🌐 **[한국어 (README.md)](README.md)** | **English** | 📖 **[한글 사용설명서 (Korean User Guide)](docs/USER_GUIDE.ko.md)**

Native **.NET 10 WPF** desktop companion, Sound Chain manager, and Windows Setup installer for **S.A.S Selector (by HiFiDigi Club)** — combining full hardware control, Windows Playback switching, system tray quick-switching, SoundSwitch-style profiles, global hotkeys, event-driven triggers, WASAPI auto-power, and MAC-based DHCP recovery.

## Key Features

- **First-Run Setup & Zero Hardcoded Host**: Prompts on initial launch (`InitialSetupWindow`) for device IP/hostname (or scans local `/24` subnets automatically), verifies `/api/state`, and captures the hardware MAC address via ARP (`SendARP`) for DHCP recovery.
- **Unified Control Deck**:
  - Single-screen deck with `Power`, `Mode` (`SELECT` / `COMPARE` / `TEST` / `BYPASS`), **Windows Playback Device** quick switcher, `Source` (`IN 1..3`), `Amp` (`AMP 1..3`), `Speaker` (`SPK A..C`), `DISPLAY / VU METER` (`FFT`, `VU 1..4`, `NONE`), `Subwoofer` toggle, and quick `Sound Chain Profiles`.
  - When hardware **Subwoofer Mode** is ON (`v333 && sw`), only **`Speaker C` (`[SUB]`)** is locked and excluded from selectable Speaker/Shortcut/Profile options, while `Amp 3` and `Source 1..3` remain selectable. When Subwoofer Mode is OFF, `Speaker C` is active and `Subwoofer` is greyed out in Profile Chain Setup.
- **Live Themes (7 Presets)**: Switch live with DWM Dark/Light window titlebars and tray menu styling across `HiFi Midnight`, `Windows Dark`, `Windows Light`, `McIntosh Blue`, `Tube Amber`, `Emerald Studio`, and `Crimson HiFi`.
- **Custom Port Aliases**: Name `Source 1..3`, `Amp 1..3`, and `Speaker A..C` cleanly (`Source 1 (Alias)`, `Amp 2 (Alias)`, `Speaker A (Alias)`). Ports whose alias is **left blank or set to `미사용` (unused) are automatically disabled** in the main deck, tray menu, shortcuts, sound chain profiles and event rules.
- **System Tray Integration**:
  - **Left-Click**: Quick `Sound Chain Profiles` switcher + `S.A.S Selector 열기`.
  - **Right-Click**: Hardware controls + Windows Sound shortcuts (`Windows 사운드 설정`, `Playback Devices`, `Volume Mixer`) + `설정` / `종료`.
- **Sound Chain Profiles (`사운드 체인 프로파일`)**: Combine Windows Playback / Recording / Communication endpoints with S.A.S hardware routing (`Source · Amp · Speaker · Subwoofer`).
- **Global Keyboard Shortcuts (`전역 단축키`)**: Compact `Dropdown + Key Capture + + 추가` workflow supporting hardware switches, `현재 S.A.S 체인 상태 표시`, window toggle, and Profiles — with immediate Win32 hotkey registration and immediate deregistration upon deletion.
- **Event Triggers & Auto Power (`이벤트 트리거`)**:
  - Multi-action rules triggered on **App Launch / Foreground Focus** (with optional exit/blur restore), **Windows Playback Device Change**, or **S.A.S Hardware Switch** (with anti-recursion cascade suppression).
  - **WASAPI Auto Power Switching**: Independent **Auto ON** (Power ON once playback lasts the configured confirmation time in seconds, guarding against short false positives such as notification chimes) and **Auto OFF** (Power OFF after `N` seconds of silence) switches on mapped Windows playback devices, protected by explicit **Excluded Sources** (`Source 1..3`, e.g., LP / CDP) so non-PC listening is never interrupted.
- **Customizable Chain Status Notifications**: Choose Windows Toast or Custom Top-Left / Top-Right OSD, and individually toggle any combination of `Windows Playback`, `Sound Chain Profile`, `Source`, `Amp`, `Speaker`, `Subwoofer`, and `Display`.

## Project Layout

- `src/SasSelector.Core` — `.NET 10` domain models, REST client ([api-spec-verified.md](docs/api-spec-verified.md)), MAC discovery, config store, `AutoPowerController`, and `SoundChainEngine`.
- `src/SasSelector.App` — `.NET 10` WPF desktop application (`NAudio`, `H.NotifyIcon.Wpf`, `CommunityToolkit.Mvvm`, Win32 hotkeys/ARP/DWM/PolicyConfig COM).
- `tests/SasSelector.Core.Tests` — xUnit automated test suite with local TCP mock device simulator (`MockSasServer`).
- `installer/SasSelector.iss` — Inno Setup 6 Windows installer script (`--self-contained true` for `.NET 10`, no runtime download required).
- `docs/USER_GUIDE.ko.md` & `docs/images/` — Comprehensive Korean user manual with UI screenshots.
- `assets/` — App icon generator (`generate_icon.ps1`), `app.ico`, and preview PNG (`app-256.png`).

## Build & Package

```powershell
dotnet test tests/SasSelector.Core.Tests/SasSelector.Core.Tests.csproj -c Release
dotnet publish src/SasSelector.App/SasSelector.App.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer\SasSelector.iss
```
