# S.A.S Selector v1.0.1 (Windows · Android · iOS)

**S.A.S Selector (by HiFiDigi Club)** 하드웨어를 **Windows PC**, **Android**, **iPhone (iOS)** 에서 제어할 수 있는 앱입니다.  
Windows 데스크톱 앱은 하드웨어 제어 + Windows 오디오 장치 전환·전역 단축키·이벤트 자동화·WASAPI 자동 전원을 모두 통합했고, 모바일 앱(`.NET 10 MAUI`)은 핵심 리모콘 기능(**제어 · 포트 별칭 · IP 자동 추적 · 사운드 체인 프로파일**)에 집중해 가볍게 구성했습니다.

> 📖 Windows 데스크톱 상세 설명서 및 스크린샷은 **[한글 사용설명서](docs/USER_GUIDE.ko.md)** 를 참고하세요.

---

## ✨ v1.0.1 변경 사항

### 💻 Windows Desktop
1. **Equalizer APO 연동 (프로필별 Include / Bypass)**
   - 사운드 체인 프로파일에 `변경 안 함` / `APO 바이패스` / `설정 파일 Include(.txt)` 모드를 지정할 수 있습니다.
   - 프로필 전환 시 Equalizer APO `config.txt`에 `Include: <preset>` 또는 바이패스 헤더를 기록하며, **최초 1회 원본을 `config.sas-backup.txt`로 자동 백업**합니다.
   - `config.txt` 경로는 레지스트리(`HKLM\SOFTWARE\EqualizerAPO`) → `%ProgramFiles%\EqualizerAPO\config` 순으로 자동 감지하며, 설정 화면에서 직접 지정·원본 복원이 가능합니다.
   - 프로필을 되돌리면 이전 APO 설정도 스냅샷으로 함께 복원됩니다.
2. **자동 업데이트 (GitHub Releases)**
   - 앱 시작 시(옵션) · 트레이 메뉴 · 설정 화면에서 새 버전을 확인합니다.
   - 새 버전이 있으면 설치본을 내려받아 **무인 설치(`/SILENT`) 후 자동 재실행**합니다. 설치 파일 URL은 GitHub 도메인(HTTPS)만 허용합니다.
3. **트레이 메뉴 개선**
   - **`Windows Playback` 서브메뉴**: 트레이에서 곧바로 Windows 기본 재생 장치를 전환할 수 있습니다.
   - **다크 테마 수정**: 서브메뉴 팝업이 흰 배경 + 흰 글씨로 보이던 문제를 수정하고, 기본 템플릿의 흰 아이콘 거터(gutter)를 제거했습니다. 7종 테마 모두에서 읽기 좋게 표시됩니다.

### 📱 Mobile (Android / iOS)
- v1.0.0과 동일한 기능 구성으로 재빌드되었습니다(모바일 기능 변경 없음).

### 🔧 빌드 / 배포
- **Windows 설치본 자동 빌드**: CI(`windows-latest`)가 Inno Setup으로 `SAS-Selector-Setup-1.0.1.exe`를 생성해 릴리즈에 자동 첨부합니다.
- 설치 프로그램에 **단일 인스턴스 Mutex**(`AppMutex`), **`RestartApplications`**, 무인 설치 후 자동 실행 파라미터(`/AUTOLAUNCH=1`)를 추가했습니다.

---

## 주요 기능

### 💻 Windows Desktop (`SAS-Selector-Setup-1.0.1.exe`)
1. **최초 실행 설정 (`InitialSetupWindow`) & MAC 기반 IP 복구**
   - `.NET 10` 런타임이 내장된 Self-Contained 빌드로 별도 런타임 설치 없이 실행됩니다.
   - 첫 실행 시 기기 IP/호스트명 입력 또는 로컬 `/24` 서브넷 자동 스캔을 지원하며, `/api/state` 검증 시 ARP(`SendARP`)로 기기 MAC 주소를 저장해 DHCP로 IP가 바뀌어도 자동 재탐색합니다.
2. **통합 컨트롤 덱 & 시스템 트레이**
   - 단일 화면에서 `Power`, `Mode`(`SELECT` / `COMPARE` / `TEST` / `BYPASS`), **Windows Playback Device** 빠른 전환, `Source`(`IN 1..3`), `Amp`(`AMP 1..3`), `Speaker`(`SPK A..C`), `DISPLAY / VU METER`(`FFT`, `VU 1..4`, `NONE`), `Subwoofer` 토글, `Sound Chain Profiles` 버튼을 제공합니다.
   - 하드웨어 Subwoofer 모드가 켜지면(`v333 && sw`) `AMP 3`과 `Speaker C([SUB])`가 자동 잠금·제외됩니다.
   - 트레이 좌클릭(프로파일 빠른 전환) 및 우클릭(하드웨어 제어 + Windows 사운드 바로가기)을 지원합니다.
3. **사운드 체인 프로파일 · 전역 단축키 · 7종 테마 · 포트 별칭**
   - Windows 기본 재생·녹음·통신 장치와 S.A.S 하드웨어 라우팅(`Source · Amp · Speaker · Subwoofer`)을 하나의 프리셋으로 묶어 원클릭/단축키로 전환합니다.
   - `Source 1..3`, `Amp 1..3`, `Speaker A..C` 포트 별칭 및 7종 실시간 테마(`HiFi Midnight`, `Windows Dark`, `Windows Light`, `McIntosh Blue`, `Tube Amber`, `Emerald Studio`, `Crimson HiFi`)를 지원합니다.
4. **이벤트 트리거, WASAPI 자동 전원 & 알림 커스터마이즈**
   - **앱 실행/포커스**(종료·이탈 시 복귀 옵션 포함), **Windows 재생 장치 변경**, **S.A.S 하드웨어 전환** 규칙을 구성할 수 있습니다.
   - 매핑된 Windows 재생 장치의 오디오 재생/무음(`N`초)에 따라 자동 Power ON/OFF 동작하며, **제외 소스(`Exclude`)** 로 지정한 외부 입력(LP/CDP 등)이 활성화된 동안에는 PC 무음 시에도 전원을 끄지 않습니다.
   - Windows Toast 또는 커스텀 OSD 알림 항목(`Windows Playback`, `Sound Chain Profile`, `Source`, `Amp`, `Speaker`, `Subwoofer`, `Display`)을 개별 선택할 수 있습니다.

### 📱 Mobile App — Android & iPhone (`.NET 10 MAUI`)
- **리모트 컨트롤 덱**: 모바일 화면에서 `Power`, `Mode`, `Source` (`IN 1..3`), `Amp` (`AMP 1..3`), `Speaker` (`SPK A..C`), `DISPLAY / VU METER`, `Subwoofer` 토글 및 `Sound Chain Profiles` 원탭 전환을 제공합니다.
- **포트 별칭 (`Alias`)**: `Source 1..3`, `Amp 1..3`, `Speaker A..C`에 실제 연결된 장비 이름을 지정할 수 있습니다.
- **Wi-Fi 기반 IP 자동 탐색 & 추적**: 현재 Wi-Fi `/24` 대역을 병렬 HTTP `/api/state` 스캔해 기기를 찾으며, 연결이 끊기면(DHCP IP 변경 등) 현재 Wi-Fi 대역에서 기기를 자동 재탐색합니다.
- **사운드 체인 프로파일 & 오프라인 QR 설정 가져오기**: S.A.S 하드웨어 체인 프리셋(`Source · Amp · Speaker · Subwoofer`)을 추가·편집·실행하고, PC 앱의 **`모바일 QR 내보내기`** QR 코드를 카메라로 스캔하거나(카메라 권한 필요, 같은 Wi-Fi/서브넷 불필요) 텍스트 복사/붙여넣기로 기기 IP·별칭·프로파일을 한 번에 가져올 수 있습니다.

---

## 다운로드 및 설치 안내

| 플랫폼 | 배포 파일 | 비고 |
| --- | --- | --- |
| **Windows 10 / 11 (x64)** | **`SAS-Selector-Setup-1.0.1.exe`** | Inno Setup 6 설치 프로그램 (`.NET 10` 런타임 내장, 바탕 화면 바로가기·시작 시 자동 실행 옵션) |
| **Android (`arm64-v8a`)** | **`SAS-Selector-Android.apk`** | 64비트 ARM 안드로이드 기기용 APK 직접 설치 |
| **iPhone / iPad (`arm64`)** | **`SAS-Selector-iOS-sideload.ipa`** | 미서명 사이드로딩 패키지 (**Sideloadly / AltStore / SideStore** 등으로 본인 Apple ID 서명 후 설치) |

---

## 제한 사항 (Limitations)

### 📱 모바일 앱 공통 (Android / iPhone)
- **기능 범위**: 모바일 버전은 **기기 제어 · 포트 별칭 · IP 자동 추적 · 사운드 체인 프로파일** 위주로 제공됩니다. Windows 전용 기능(Windows 재생 장치 전환, 전역 단축키, 앱 포커스 이벤트 트리거, WASAPI 자동 전원, 다중 테마)은 포함되지 않습니다.
- **ARP/MAC 기반 검색 미지원**: Android 10 이상 및 iOS 보안 정책상 일반 앱의 ARP 테이블 조회가 제한되므로 MAC 주소가 아닌 **현재 Wi-Fi `/24` 서브넷 병렬 HTTP `/api/state` 스캔**으로 기기를 찾습니다. 같은 네트워크에 S.A.S Selector 기기가 2대 이상 연결된 환경에서는 `[별칭 · 연결]` 탭에서 IP를 직접 지정해 주세요.
- **동일 로컬 Wi-Fi 필요**: 클라우드 중계 서버를 사용하지 않으므로 스마트폰과 S.A.S Selector가 **같은 로컬 네트워크/Wi-Fi 대역**에 연결되어 있어야 동작합니다.
- **JSON 공유 범위**: 클립보드 JSON 가져오기/내보내기는 포트 별칭과 S.A.S 하드웨어 체인 설정만 반영하며, PC 프로파일 내 Windows 오디오 장치 정보는 모바일에서 무시됩니다.

### 🍎 iPhone / iPad (`.ipa` 사이드로딩)
- **미서명 `.ipa` 배포**: App Store 정식 배포가 아니므로 **Sideloadly**, **AltStore**, **SideStore** 등을 통해 본인 Apple ID로 재서명해 설치해야 합니다.
- **7일 재서명 제한 (무료 Apple ID 기준)**: Apple 무료 개발자 서명 정책상 7일마다 PC 재서명 또는 AltStore/SideStore Wi-Fi 자동 갱신이 필요합니다.
- **로컬 네트워크 권한 필수**: 첫 실행 시 표시되는 iOS **`로컬 네트워크` 접근 권한** 팝업을 반드시 허용해야 탐색 및 제어가 정상 동작합니다.

### 🤖 Android (`.apk`)
- **Play 스토어 외부 설치**: 최초 설치 시 Android 설정에서 **"출처를 알 수 없는 앱 설치 허용"** 승인이 필요합니다.
- **지원 아키텍처**: `arm64-v8a` 전용 빌드이므로 구형 32비트 ARM 기기나 x86 에뮬레이터에서는 설치되지 않습니다.

### 💻 하드웨어 / 공통 참고 사항
- 기기 본체에서 **로컬 `SETTING` 메뉴(`menu == 1`)**가 열려 있는 동안에는 펌웨어 사양상 Power를 포함한 모든 원격 제어가 일시 잠금됩니다.
- 본 데스크톱·모바일 앱은 **메인 체인 전환 및 디스플레이/서브우퍼 제어**에 집중하며, 세부 게인/감쇠(`Attenuation`, `FFT Gain`, `Spk Gain`, `Volume Bypass`), `Auto-Tune` 실행 및 `Wi-Fi OFF` 기능은 기기 내장 웹 UI(`http://<기기 IP>/settings`)를 이용해 주세요.
