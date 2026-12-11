# S.A.S Selector v1.1.1 (Windows 설치본 단독)

**S.A.S Selector (by HiFiDigi Club)** 하드웨어를 **Windows PC**, **Android**, **iPhone (iOS)** 에서 제어할 수 있는 앱입니다.  
Windows 데스크톱 앱은 하드웨어 제어 + Windows 오디오 장치 전환·전역 단축키·이벤트 자동화·WASAPI 자동 전원을 모두 통합했고, 모바일 앱(`.NET 10 MAUI`)은 핵심 리모콘 기능(**제어 · 포트 별칭 · IP 자동 추적 · 사운드 체인 프로파일**)에 집중해 가볍게 구성했습니다.

> 📖 Windows 데스크톱 상세 설명서 및 스크린샷은 **[한글 사용설명서](docs/USER_GUIDE.ko.md)** 를 참고하세요.

---

> ℹ️ 이번 릴리스는 **Windows 데스크톱 설치본 단독**(`SAS-Selector-Setup-1.1.1.exe`)입니다. Android · iOS 앱은 다음 정식 릴리스에서 함께 배포합니다.

---

## ✨ v1.1.1 변경 사항 (Windows)

### 💻 Windows Desktop

1. **포트 별칭 정책 변경 — 빈칸은 이제 "사용 중"**
   - 별칭 칸을 비워두면 **기본 이름(`IN 1` · `AMP 1` · `SPK A`)으로 포트가 그대로 사용**됩니다. 기존에는 빈칸을 '미사용'으로 간주해 포트 타일·단축키·사운드 체인이 모두 비활성화되어, **"기기는 켜져 있는데 S.A.S가 제어되지 않는다"** 는 증상이 발생했습니다.
   - 포트를 끄려면 별칭에 **`미사용`** 을 입력하세요. `disable` · `disabled` · `unused` · `none` · `사용안함` · `없음` 도 같은 의미이며, 대소문자를 구분하지 않고 `(미사용)` 처럼 괄호로 감싸도 인식합니다.
2. **ALBUM 앨범 아트 뷰 개선**
   - 앨범 아트를 **156×156** 으로 키워 랙 섹션 높이를 채우고 **상·하 패딩을 균등**하게 정렬했습니다.
   - 흐린 앨범 아트 배경이 **좌·우 vertical divider 선까지** 이어져 섹션 전체에 아트가 비칩니다(텍스트 가독성을 위한 알파 그라데이션 조정).
3. **자동 전원 — Roon 등 독점 모드(exclusive) 재생 중 전원 꺼짐 수정**
   - WASAPI 엔드포인트 피크가 0으로 보이는 독점 모드 플레이어에서도 GSMTC 재생 세션을 함께 확인해 **재생 중에는 자동 전원이 꺼지지 않습니다.**

### 🔧 빌드 / 배포
- **Windows 설치본 단독**으로 빌드했습니다: `SAS-Selector-Setup-1.1.1.exe`. 자동 업데이트는 없으며, 설치본을 내려받아 덮어 설치하면 됩니다.

---

## ✨ v1.1.0 변경 사항

### 💻 Windows Desktop

1. **McIntosh 1열 랙 스킨 + 라이브 VU 미터**
   - MORE 드로어의 `SKIN` 콤보로 **기본 스킨 / McIntosh 랙 스킨** 전환 (스킨별 점등·미등 로고 포함).
   - WASAPI 재생 레벨 기반 **라이브 VU 바늘**(좌/우). 무음·POWER OFF 시 **왼쪽 스톱(−60°)** 에 정확히 주차되고, 실제 계기처럼 공격/릴리즈·슬루 제한 볼리스틱이 적용됩니다.
   - **VU 감도(dB) 설정** 추가 — 설정 → `오디오 · 포트 별칭` 탭에서 −36 ~ 0 dB 슬라이더로 조정(기본 −15 dB). 재생 중 바늘이 너무 높이 올라가면 값을 낮추면 됩니다.
2. **트레이 메뉴 전면 재설계 + 크래시 수정**
   - **더블클릭 후 좌클릭 프로필 메뉴가 남던 문제**, **`Source / Amp / Speaker 전환` 서브메뉴 선택이 끊기던 문제**를 수정했습니다.
   - 트레이 메뉴를 별도 창으로 렌더: 클릭으로 펼치는 서브메뉴, 항목 선택 후에도 메뉴가 열린 채로 **연속 전환 가능**, 바깥 클릭·`Esc`로 닫힘, 커서 위쪽에 표시(모니터/Dpi 클램프).
   - **크래시 수정**: 트레이 아이콘을 연속 더블클릭하면 `ObjectDisposedException`으로 앱이 종료되던 문제.
   - **크래시 수정**: 앱이 이미 실행 중일 때 실행 파일을 다시 실행하면 `Mutex` 예외로 종료되던 문제.
3. **ALBUM 앨범 아트 뷰 (신규)**
   - MORE 좌측 **`ALBUM` 램프**로 중앙 섹션을 **VU 미터 ↔ 앨범 아트**로 전환(켜짐/꺼짐 상태 저장).
   - PC 재생 세션(GSMTC — Spotify · TIDAL · Apple Music · 브라우저 등)의 **앨범 아트 · 곡명 · 아티스트 · 앨범명 · 진행바 · 재생 시간**을 표시.
   - **앨범 아트를 흐린 배경(블러 + 알파)** 으로 깔아 배경화하고, 아트 비율은 **왜곡·자름 없이** 원본 그대로 유지.
   - **풀 미디어 컨트롤**: ⏮ 이전 곡 · ▶/⏸ 재생·일시정지 · ⏭ 다음 곡(플레이어가 지원하지 않으면 버튼 숨김), **진행바 클릭·드래그로 위치 이동(seek)**.
   - 긴 곡명은 **롤링(마퀴)** 으로 흐르고, 재생 중인 앱 배지(`SPOTIFY`, `CHROME` 등)를 앨범 아트 위에 표시. 세션/아트가 없으면 스킨 로고와 `재생 정보 없음`을 보여 줍니다.

### 📱 Mobile (Android / iOS)
- 이번 릴리스는 Windows 데스크톱 중심 업데이트입니다. 모바일 앱은 버전 표기를 `1.1.0`으로 맞춰 함께 재빌드했습니다(동작 변경 없음).

### 🔧 빌드 / 배포
- Windows 설치본 · Android APK · iOS 사이드로드 IPA를 `v1.1.0`으로 다시 빌드해 첨부했습니다.

---

## 🕘 v1.0.2 변경 사항

### 💻 Windows Desktop
1. **Subwoofer 모드에서도 AMP 3 계속 사용 가능**
   - 하드웨어 Subwoofer 모드(`v333 && sw`)가 켜져도 **`SPK C (SUB)`만 잠기고 `AMP 3`은 정상적으로 선택·전환**됩니다. (기존 버전에서 `AMP 3`까지 함께 비활성화되던 문제를 수정했습니다.)
   - 메인 컨트롤 덱 타일, 트레이 우클릭 메뉴(`Amp 전환`), 상태 알림, 트레이 툴팁에서 `AMP 3`의 `(SUB)` 잠금 표기를 제거하고 `Amp 3`을 일반 셀렉터 채널로 표시합니다.
2. **단축키 · 사운드 체인 프로파일 · 이벤트 규칙**
   - 전역 단축키 `다음 Amp 순환`이 Subwoofer ON 상태에서도 `AMP 1~3`을 모두 순환합니다.
   - 단축키 대상 목록, 사운드 체인 프로파일 편집기, 이벤트 규칙 편집기에서 `Amp 3`이 다시 선택 가능하며 `Speaker C [SUB]`만 선택 대상에서 제외됩니다.
   - 프로파일·이벤트 규칙 적용 시 Subwoofer ON 상태에서도 `Amp 3` 설정이 실제로 기기에 전송됩니다.

### 📱 Mobile (Android / iOS)
- 모바일 컨트롤 덱에서도 `AMP 3` 버튼이 항상 활성화되며, `Subwoofer ON`은 `SPK C`만 잠급니다. 앱 내 안내 문구(`ON 시 Speaker C가 [SUB]로 잠깁니다. (Amp 3은 계속 사용 가능)`)도 함께 수정했습니다.

### 🔧 빌드 / 배포
- Windows 설치본 · Android APK · iOS 사이드로드 IPA를 `v1.0.2`로 다시 빌드해 첨부했습니다.

---

## 주요 기능

### 💻 Windows Desktop (`SAS-Selector-Setup-1.1.1.exe`)
1. **최초 실행 설정 (`InitialSetupWindow`) & MAC 기반 IP 복구**
   - `.NET 10` 런타임이 내장된 Self-Contained 빌드로 별도 런타임 설치 없이 실행됩니다.
   - 첫 실행 시 기기 IP/호스트명 입력 또는 로컬 `/24` 서브넷 자동 스캔을 지원하며, `/api/state` 검증 시 ARP(`SendARP`)로 기기 MAC 주소를 저장해 DHCP로 IP가 바뀌어도 자동 재탐색합니다.
2. **통합 컨트롤 덱 & 시스템 트레이**
   - 단일 화면에서 `Power`, `Mode`(`SELECT` / `COMPARE` / `TEST` / `BYPASS`), **Windows Playback Device** 빠른 전환, `Source`(`IN 1..3`), `Amp`(`AMP 1..3`), `Speaker`(`SPK A..C`), `DISPLAY / VU METER`(`FFT`, `VU 1..4`, `NONE`), `Subwoofer` 토글, `Sound Chain Profiles` 버튼을 제공합니다.
   - 하드웨어 Subwoofer 모드가 켜지면(`v333 && sw`) `Speaker C([SUB])`만 자동 잠금·제외되고 `AMP 3`은 계속 사용할 수 있습니다.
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
| **Windows 10 / 11 (x64)** | **`SAS-Selector-Setup-1.1.1.exe`** | Inno Setup 6 설치 프로그램 (`.NET 10` 런타임 내장, 바탕 화면 바로가기·시작 시 자동 실행 옵션) |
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
