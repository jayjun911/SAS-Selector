# S.A.S Selector Desktop v1.0.0 (Initial Release)

**S.A.S Selector (by HiFiDigi Club)** 하드웨어를 Windows PC에서 네이티브로 제어하고, Windows 재생 장치 전환·사운드 체인 프로파일·전역 단축키·이벤트 자동화·WASAPI 자동 전원 제어를 하나로 통합한 첫 정식 릴리즈입니다.

> 📖 자세한 화면별 설정 방법과 스크린샷 안내는 **[한글 사용설명서](docs/USER_GUIDE.ko.md)** 를 참고하세요.

---

## 주요 기능

### 1. 설치 및 최초 기기 연결 (`InitialSetupWindow`)
- **Self-Contained 빌드**: `.NET 10` 런타임이 내장되어 별도 런타임 다운로드 없이 바로 실행됩니다.
- **하드코딩 없는 초기 설정**: 첫 실행 시 IP/호스트명을 입력하거나 로컬 `/24` 서브넷을 자동 스캔해 기기를 탐색합니다.
- **MAC 기반 DHCP 복구**: 연결 검증(`/api/state`) 시 ARP(`SendARP`)로 기기 MAC 주소를 자동 캡처·저장해 공유기 재할당으로 IP가 바뀌어도 자동으로 재탐색합니다.

### 2. 통합 컨트롤 덱 & 트레이 제어
- **메인 제어 화면**: `Power`, `Mode`(`SELECT` / `COMPARE` / `TEST` / `BYPASS`), **Windows Playback Device** 빠른 전환, `Source`(`IN 1..3`), `Amp`(`AMP 1..3`), `Speaker`(`SPK A..C`), `DISPLAY / VU METER`(`FFT`, `VU 1..4`, `NONE`), `Subwoofer` 토글, `Sound Chain Profiles` 버튼을 단일 창에서 제공합니다.
- **서브우퍼 모드 자동 연동**: 하드웨어 Subwoofer 모드가 켜지면(`v333 && sw`) `AMP 3`과 `Speaker C([SUB])`가 자동 잠금·제외되어 오작동을 방지합니다.
- **시스템 트레이 통합**:
  - **좌클릭**: `사운드 체인 프로파일` 빠른 전환 + `S.A.S Selector 열기`
  - **우클릭**: 하드웨어 직접 제어 + Windows 사운드 바로가기(`Windows 사운드 설정`, `Playback Devices`, `Volume Mixer`) + `설정` / `종료`

### 3. 사운드 체인 프로파일 · 단축키 · 테마 · 포트 별칭
- **사운드 체인 프로파일**: Windows 기본 재생·녹음·통신 장치와 S.A.S 라우팅(`Source · Amp · Speaker · Subwoofer`)을 하나의 프리셋으로 묶어 원클릭/단축키로 전환합니다.
- **포트 별칭**: `Source 1..3`, `Amp 1..3`, `Speaker A..C`에 실제 연결된 장비 이름을 지정해 표시할 수 있습니다.
- **전역 단축키**: 대상 선택 + 키 조합 캡처 방식으로 하드웨어 전환, 프로파일 전환, 메인 창 토글, `현재 S.A.S 체인 상태 표시` 단축키를 즉시 등록/해제합니다.
- **7종 실시간 테마**: `HiFi Midnight`, `Windows Dark`, `Windows Light`, `McIntosh Blue`, `Tube Amber`, `Emerald Studio`, `Crimson HiFi` (DWM 다크/라이트 창 제목 표시줄 및 트레이 메뉴 연동)

### 4. 이벤트 트리거, WASAPI 자동 전원 & 알림 커스터마이즈
- **이벤트 기반 규칙**: **앱 실행 / 포커스**(종료·이탈 시 복귀 옵션 포함), **Windows 재생 장치 변경**, **S.A.S 하드웨어 전환**에 연동되는 다중 액션을 구성할 수 있습니다.
- **WASAPI 자동 전원 전환**: 매핑된 Windows 재생 장치의 오디오 재생/무음(`N`초)에 따라 자동으로 전원을 ON/OFF 합니다. LP/CDP 등 외부 입력용 **제외 소스(`Exclude`, `Source 1..3`)** 가 활성화된 동안에는 PC 무음 시에도 전원을 끄지 않습니다.
- **체인 상태 알림 커스터마이즈**: Windows Toast 또는 좌측/우측 상단 커스텀 OSD를 선택하고, `Windows Playback`, `Sound Chain Profile`, `Source`, `Amp`, `Speaker`, `Subwoofer`, `Display` 표시 여부를 개별 설정할 수 있습니다.

---

## 다운로드 및 설치 안내

| 배포 파일 | 설명 | 권장 대상 |
| --- | --- | --- |
| **`SAS-Selector-Setup-1.0.0.exe`** | Inno Setup 6 설치 프로그램 (바탕 화면 바로가기 및 Windows 시작 시 트레이 자동 실행 옵션 포함) | 일반 사용자 (권장) |
| **`SAS-Selector.exe`** (포터블) | 설치 없이 실행 가능한 단일 실행 파일 (`publish/win-x64`) | 무설치 실행 선호 사용자 |

- **지원 환경**: Windows 10 / 11 (x64)
- **요구 사항**: 별도 `.NET` 런타임 설치 불필요 (자체 포함 빌드)
