# S.A.S Selector Desktop (Windows Native)

> 🌐 **한국어** | **[English (README.en.md)](README.en.md)** | 📖 **[상세 한글 사용설명서 (스크린샷 포함)](docs/USER_GUIDE.ko.md)**

**S.A.S Selector (by HiFiDigi Club)** 하드웨어를 위한 네이티브 **.NET 10 WPF** Windows 데스크톱 제어 앱, 사운드 체인 관리자 및 Windows 설치 패키지 프로젝트입니다.  
하드웨어 전체 제어, Windows 기본 재생 장치 전환, 시스템 트레이 빠른 전환, SoundSwitch 스타일 프로파일, 전역 단축키, 앱·장치 이벤트 트리거, WASAPI 무음 감지 자동 전원 제어, MAC 기반 DHCP IP 복구 기능을 하나로 통합했습니다.

## 주요 기능

- **최초 실행 설정 & 하드코딩 없는 연결**: 첫 실행 시 `InitialSetupWindow`에서 기기 IP/호스트명을 입력하거나 로컬 `/24` 서브넷을 자동 스캔하며, `/api/state` 응답을 검증한 뒤 ARP(`SendARP`)로 하드웨어 MAC 주소를 캡처해 저장합니다.
- **통합 컨트롤 덱 (Unified Control Deck)**:
  - 단일 화면에서 `Power`, `Mode`(`SELECT` / `COMPARE` / `TEST` / `BYPASS`), **Windows Playback Device** 빠른 전환, `Source`(`IN 1..3`), `Amp`(`AMP 1..3`), `Speaker`(`SPK A..C`), `DISPLAY / VU METER`(`FFT`, `VU 1..4`, `NONE`), `Subwoofer` 토글, `Sound Chain Profiles` 버튼을 바로 조작할 수 있습니다.
  - 하드웨어 **서브우퍼 모드(Subwoofer Mode)**가 켜지면(`v333 && sw`) **`Speaker C`(`[SUB]`)만 잠겨** 스피커·단축키·프로파일 대상에서 제외되며, `Amp 3`과 `Source 1..3`은 계속 사용할 수 있습니다. 서브우퍼 모드가 꺼져 있으면 `Speaker C`가 활성화되고 프로파일 체인 설정의 `Subwoofer` 옵션은 비활성화됩니다.
- **실시간 테마 전환 (7종 프리셋)**: `HiFi Midnight`, `Windows Dark`, `Windows Light`, `McIntosh Blue`, `Tube Amber`, `Emerald Studio`, `Crimson HiFi` 테마를 DWM 다크/라이트 창 제목 표시줄 및 트레이 메뉴 스타일과 함께 즉시 반영합니다.
- **포트 별칭 (Custom Port Aliases)**: `Source 1..3`, `Amp 1..3`, `Speaker A..C`에 기기·앰프·스피커 이름을 지정해 `Source 1 (별칭)`, `Amp 2 (별칭)`, `Speaker A (별칭)` 형태로 표시할 수 있습니다. 별칭을 **비워 두거나 `미사용`으로 입력한 포트는 메인 화면 · 트레이 · 단축키 · 사운드 체인/이벤트 규칙에서 자동으로 비활성화**되어 선택할 수 없습니다.
- **시스템 트레이 통합**:
  - **좌클릭**: 빠른 `사운드 체인 프로파일` 전환 메뉴 + `S.A.S Selector 열기`
  - **우클릭**: 하드웨어 직접 제어(전원/모드/소스/앰프/스피커/디스플레이/서브우퍼) + Windows 사운드 바로가기(`Windows 사운드 설정`, `Playback Devices`, `Volume Mixer`) + `설정` / `종료`
- **사운드 체인 프로파일 (`Sound Chain Profiles`)**: Windows 기본 재생·녹음·통신 장치와 S.A.S 하드웨어 라우팅(`Source · Amp · Speaker · Subwoofer`)을 하나의 프리셋으로 묶어 원클릭/단축키로 전환합니다.
- **전역 단축키 (`Global Keyboard Shortcuts`)**: `대상 선택 드롭다운 + 키 조합 입력 + + 추가` 방식으로 하드웨어 전환, `현재 S.A.S 체인 상태 표시`, 메인 창 토글, 프로파일 전환 단축키를 등록하며 Win32 전역 핫키가 즉시 등록·삭제 시 즉시 해제됩니다.
- **이벤트 트리거 & 자동 전원 (`이벤트 트리거`)**:
  - **앱 실행 / 포커스**, **Windows 재생 장치 변경**, **S.A.S 하드웨어 전환**에 반응하는 다중 액션 규칙을 구성할 수 있으며(종료/포커스 이탈 시 복귀 옵션 및 상호 재귀 방지 루프 억제 포함),
  - **WASAPI 자동 전원 전환**: **자동 ON**(재생이 설정한 재생 지속 확인 시간(초) 이상 이어지면 Power ON — 알림음 같은 짧은 소리로 잘못 켜지는 것 방지)과 **자동 OFF**(설정한 무음 시간 `N`초 경과 시 Power OFF)를 각각 별도 스위치로 켜고 끌 수 있습니다. LP/CDP 등 비PC 입력을 위한 **제외 소스(`Exclude`, `Source 1..3`)** 지정 시 해당 소스가 활성화되어 있으면 PC 무음 상태에서도 전원을 끄지 않습니다.
- **체인 상태 알림 커스터마이즈**: Windows Toast 알림 또는 화면 좌측 상단/우측 상단 커스텀 OSD 오버레이를 선택하고, 표시 항목(`Windows Playback`, `Sound Chain Profile`, `Source`, `Amp`, `Speaker`, `Subwoofer`, `Display`)을 개별 토글할 수 있습니다.

## 프로젝트 구조

- `src/SasSelector.Core` — `.NET 10` 도메인 모델, REST 클라이언트([api-spec-verified.md](docs/api-spec-verified.md)), MAC 기반 IP 검색, 설정 저장소, `AutoPowerController`, `SoundChainEngine`
- `src/SasSelector.App` — `.NET 10` WPF 데스크톱 앱(`NAudio`, `H.NotifyIcon.Wpf`, `CommunityToolkit.Mvvm`, Win32 전역 단축키/ARP/DWM/PolicyConfig COM 연동)
- `tests/SasSelector.Core.Tests` — 로컬 TCP 모의 장치 시뮬레이터(`MockSasServer`)를 포함한 xUnit 자동화 테스트 스위트
- `installer/SasSelector.iss` — Inno Setup 6 Windows 설치 패키지 스크립트(`.NET 10` `--self-contained true`, 별도 런타임 설치 불필요)
- `docs/USER_GUIDE.ko.md` & `docs/images/` — 실제 UI 스크린샷이 포함된 상세 한글 사용설명서
- `assets/` — 앱 아이콘 생성 스크립트(`generate_icon.ps1`), `app.ico`, 미리보기 이미지(`app-256.png`)

## 빌드 및 패키징

```powershell
dotnet test tests/SasSelector.Core.Tests/SasSelector.Core.Tests.csproj -c Release
dotnet publish src/SasSelector.App/SasSelector.App.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer\SasSelector.iss
```
