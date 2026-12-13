# S.A.S Selector v1.2.0 (Windows · Android · iOS)

**S.A.S Selector (by HiFiDigi Club)** 하드웨어를 **Windows PC**, **Android**, **iPhone (iOS)** 에서 제어하는 통합 릴리스입니다.  
Windows 데스크톱은 하드웨어 제어 + Windows 오디오 체인 관리, 모바일은 기기 제어·별칭·IP 자동 추적·사운드 체인에 집중합니다.

> 📖 Windows 상세 설명서: **[한글 사용설명서](docs/USER_GUIDE.ko.md)**

---

## ✨ v1.2.0 변경 사항

### 💻 Windows Desktop
1. **새 앱 아이콘 적용** — EXE·작업표시줄·트레이·설치본 아이콘을 새 S.A.S 랙 이미지로 교체했습니다.
2. **런타임 스킨 세트** — `Skins\Default`와 `Skins\McIntosh`를 설치본에 포함했습니다. MORE 드로어의 `SKIN` 콤보에서 전환할 수 있고, McIntosh 스킨에는 전용 패널 프레임·폰트(Orbitron)가 포함됩니다.
3. **설치본/버전** — Windows 설치본을 **1.2.0**으로 재빌드했습니다. 기존 설치본 위에 덮어 설치하면 됩니다.

### 📱 Android
- **새 앱 아이콘** 적용.
- 기존 **폰 MediaSession 미디어 바/패널**은 그대로 유지됩니다(Spotify·Apple Music·YouTube Music 등).
- 버전 표기 **1.2.0** (versionCode 5).

### 🍎 iPhone / iPad
- **새 앱 아이콘** 적용.
- **폰 마이크 VU 지원** — 설정 → `VU 미터` 탭에서 `VU 미터 · 폰 마이크`를 켜면 iOS 마이크 권한을 요청하고, 수음 레벨로 랙 VU 바늘이 움직입니다.
  - 직접 설치: **S.A.S Selector** 권한 팝업/설정
  - LiveContainer 설치: **LiveContainer** 권한(호스트 전역)으로 표시되며, 한 번 허용하면 LiveContainer 안의 앱에 공통 적용됩니다.
- **iOS 미디어 컨트롤 제거** — iOS는 다른 앱의 Now Playing 정보를 읽는 공개 API가 없어, 하단 미디어 바/패널/설정 카드를 iOS에서 숨겼습니다. Android의 미디어 바는 유지됩니다.
- 버전 표기 **1.2.0** (build 5).

---

## 다운로드

| 플랫폼 | 배포 파일 | 비고 |
| --- | --- | --- |
| **Windows 10 / 11 (x64)** | **`SAS-Selector-Setup-1.2.0.exe`** | Inno Setup 6, `.NET 10` 런타임 내장, 시작 시 자동 실행 옵션 |
| **Android (`arm64-v8a`)** | **`SAS-Selector-Android.apk`** | 64비트 ARM 기기용 APK 직접 설치 |
| **iPhone / iPad (`arm64`)** | **`SAS-Selector-iOS-sideload.ipa`** | 미서명 IPA — **Sideloadly / AltStore / SideStore**로 본인 Apple ID 서명 후 설치 |

---

## 설치 및 권한 안내

### 💻 Windows
- 기존 앱을 종료한 뒤 새 설치본을 실행하세요.
- 작업표시줄에 옛 아이콘이 남으면 **고정 해제 → 새 바로가기 재고정** 또는 **재부팅**으로 Windows 아이콘 캐시를 갱신하세요.
- 설치 폴더에 `Skins\Default`, `Skins\McIntosh`가 포함됩니다.

### 🤖 Android
- 최초 설치 시 **출처를 알 수 없는 앱 설치 허용**이 필요합니다.
- `arm64-v8a` 전용입니다.

### 🍎 iOS
- 미서명 IPA이므로 **Sideloadly / AltStore / SideStore**로 재서명해 설치하세요.
- 무료 Apple ID는 **7일마다 재서명**이 필요합니다.
- 첫 실행 시 **로컬 네트워크 권한**을 허용해야 기기 탐색/제어가 동작합니다.
- 마이크 VU를 켤 때 **마이크 권한**을 허용하세요. 거부한 경우 설정 → 개인정보 보호 및 보안 → 마이크에서 직접 켜야 합니다.

---

## 제한 사항

- **iOS 미디어 컨트롤 미지원**: iOS 공개 API 정책상 다른 앱의 재생 정보를 읽을 수 없습니다. Android는 기존 미디어 바를 사용합니다.
- **LiveContainer 마이크 권한은 전역**: LiveContainer 호스트에 허용되며 앱별 개별 제어는 지원되지 않습니다. 앱별 권한이 필요하면 직접 설치하세요.
- **모바일 기능 범위**: Windows 전용 기능(Windows 재생 장치 전환, 전역 단축키, 이벤트 트리거, WASAPI 자동 전원, 다중 테마)은 모바일에 포함되지 않습니다.
- **ARP/MAC 검색 미지원**: 모바일은 현재 Wi-Fi `/24` 서브넷 HTTP 스캔으로 기기를 찾습니다.
- 기기 본체의 로컬 `SETTING` 메뉴가 열려 있는 동안에는 펌웨어 사양상 원격 제어가 잠깁니다.
