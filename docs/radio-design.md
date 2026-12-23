# S.A.S Selector — FM 라디오 기능 설계 문서

> 작성: 2026-12-23 (KST) · 상태: **구현 전 리뷰용** · 대상 repo: `C:\Code\sas-selector` (main, v1.2.5-win 릴리스 이후)
> 이 문서는 구현 담당자(사람/AI)가 이 문서만 보고 이어받을 수 있도록, 결정 사항·근거·미결 사항을 분리해 적는다.
> 리뷰어에게: §12의 검증 질문에 답하는 형태로 검토해 주면 된다.

![McIntosh 스타일 라디오 패널 목업](radio-mock-mcintosh.png)

---

## 1. 목적과 범위

S.A.S Selector(Windows 앱)에 **한국 FM 인터넷 라디오** 재생 기능을 추가한다.
HiFi Rose의 Rose Radio 패널 느낌을 가져오되, 첫 스킨은 **McIntosh 스타일**로 간다.

### 1.1 확정된 요구사항 (Jay 결정)

| 항목 | 결정 |
|---|---|
| 방송국 범위 | 한국만. 기본 목록 **10개 이하** (전수 수집 안 함) |
| 방송국 관리 | 텍스트 파일(JSON)로 관리. 실제 FM 주파수 + 스트림 URL + 방송국 이름 |
| UI | Rose 패널 레이아웃 그대로. FM 바늘부(다이얼)와 VU는 McIntosh 푸른색. 백패널·버튼은 일체감 있게 |
| DIM 버튼 | 있음 (패널 밝기 조절) |
| On/Off 버튼 | **없음** (패널 열기/닫기와 재생 토글로 대체) |
| VU 미터 | 실제 재생 레벨로 움직임 |
| 숏컷 | 지정 가능 (기존 글로벌 숏컷 시스템 확장) |
| TUNE 다이얼 | 마우스로 작동. 실제 주파수에 맞으면 해당 URL 재생, 벗어나면 실제 라디오처럼 치지직 노이즈 |
| 스킨 | Skinnable. 기존 스킨 체계(`assets/skins/<Name>/`)에 얹는다 |

### 1.2 비범위 (이번에 하지 않음)

- 해외 방송국, 방송국 검색/디렉터리 연동 (radioko 등 외부 목록 자동 동기화 없음)
- 녹음, 예약, 프로그램 가이드(EPG)
- 모바일(MAUI) 라디오 — Windows 먼저, 모바일은 별도 판단
- AM, DAB

---

## 2. 현재 코드베이스 접점 (구현 시 참조)

확인된 사실 (2026-12-23 기준):

- 솔루션: `src/SasSelector.App` (WPF, net10.0-windows), `src/SasSelector.Core`, `src/SasSelector.Mobile` (MAUI), `tests/SasSelector.Core.Tests` (xunit)
- App 패키지: CommunityToolkit.Mvvm 8.4.0, Microsoft.Extensions.DependencyInjection 10.0.0, H.NotifyIcon.Wpf 2.3.0, **NAudio 2.2.1**, QRCoder 1.8.1
- 스킨: `assets/skins/{Default, Default-Amber, McIntosh}/`, 각 폴더에 `skin.json`(name, needle, baseColor, frame, selected), `style.json`(텍스트 스타일), PNG 자산(bg-panel, button-on/off, logo-on/off, power-on/off, vu-on/off, panel-frame-left/right, more-panel 등)
  - 로딩: `SasSelector.App/Services/SkinService.cs` (`SkinInfo`, `NeedleSpec`, `SkinTextStyle`)
  - 선택값: `AppConfig.RackSkin` (문자열, 기본 `"Default"`)
- 오디오: `SasSelector.Core/Services/IWindowsAudioController.cs`
  - `TryGetPlaybackPeakLevels(out float left, out float right)` — 기존 VU 구동원
  - `SetDefaultDevice(...)`, `IsAudioPlaying(...)` (AutoPower 연동)
  - 구현: `SasSelector.App/Services/WasapiAudioService.cs`
- 숏컷: `SasSelector.Core/Models/ShortcutBinding.cs` — `ShortcutAction` enum + `ShortcutBinding { Id, Action, ProfileId, Modifiers, VirtualKey, Enabled }`, 등록은 `SasSelector.App/Services/HotKeyManager.cs` + `Interop/Win32HotKey.cs`
- 설정: `SasSelector.Core/Models/AppConfig.cs` (`ConfigVersion = 2`, `UiScale`, `VuSensitivityDb` 등), 저장 `ConfigService`
- 뷰모델: `SasSelector.App/ViewModels/MainViewModel.cs`, 뷰 `Views/MainWindow.xaml(.cs)`
- 기존 패널 패턴: ALBUM 뷰, MORE 패널, Sound Chain 행 — 라디오 패널은 이 드로어 패턴을 따른다
- 테스트: Core 단위 테스트 존재 (v1.2.5 시점 131개 통과 보고됨)

---

## 3. UX 설계

### 3.1 패널 배치

- 메인 윈도우 하단 드로어로 연다 (ALBUM/MORE와 같은 방식). 상단 셀렉터 행은 그대로 유지.
- 여는 방법: MORE 패널의 `RADIO` 버튼 + 글로벌 숏컷 토글.
- 패널을 닫아도 재생은 계속된다. 재생 중 표시는 패널 개폐와 무관하게 항상 다음 세 곳에 나타난다.
  - 라디오 패널 자체 (방송국·주파수·램프)
  - 메인 윈도우 VU (라디오 레벨로 구동)
  - Album View: 방송국 로고 + 현재 채널 정보 (방송국명, 주파수)

### 3.2 패널 구성 (목업 기준, 위→아래)

1. **FM 다이얼**: 88–108 MHz 눈금, 바늘(빨강) 이동. 좌측 TUNING 인디케이터.
2. **상태 행**: TUNING 램프(락온 시 점등), STEREO 램프, 방송국 표시창(`CBS FM - aac 32bits 44.1kHz 2ch` 형식: 이름 + 코덱/샘플레이트/채널), 지역 표시(`대한민국` 고정).
3. **하단 행**: VU 미터(좌), 프리셋 버튼 6개(주파수 라벨), TUNE 슬라이더 + ◀ ▶ 미세조정, 우측 DIM.
4. On/Off 없음. 재생 시작/정지는 프리셋·다이얼 락온·숏컷으로.

### 3.3 조작

| 조작 | 동작 |
|---|---|
| 다이얼 드래그 | 주파수 연속 이동. 방송국 근처에서 노이즈 감소, 락온 시 재생 |
| 다이얼 휠 | 0.1 MHz 단위 이동 |
| TUNE 슬라이더 드래그 | 다이얼과 동일 (연동) |
| ◀ ▶ | 0.1 MHz 미세조정 |
| 프리셋 클릭 | 해당 방송국으로 즉시 이동+재생 |
| 프리셋 우클릭 | 현재 방송국을 그 슬롯에 저장 |
| DIM 클릭 | 패널 밝기 단계 순환 (예: 100% → 70% → 40%) |
| 표시창 클릭 | 재생/일시정지 토글 **[미결]** |

### 3.4 튜닝 감각 (핵심)

실제 FM 수신처럼 주파수 거리 `d = |현재 주파수 − 방송국 주파수|` (MHz)에 따라 소리가 변한다.

| 구간 | 소리 |
|---|---|
| d ≤ 0.03 | 방송 100%, 노이즈 없음, STEREO 램프 점등 |
| 0.03 < d ≤ 0.15 | 방송 + 노이즈 혼합, 고역 감소(lowpass), 스테레오 폭 축소(모노에 가까워짐) |
| 0.15 < d ≤ 0.3 | 노이즈 우세, 방송 희미하게 |
| d > 0.3 | 노이즈만 (치지직) |

- 노이즈는 PCM으로 생성하는 백색/핑크 노이즈 + 간헐적 크래클. 볼륨은 방송 레벨과 균형 맞춤.
- 다이얼을 빠르게 돌리는 동안 스트림을 매번 재시작하지 않는다. 가장 가까운 방송국 스트림 하나만 유지하고, 믹스 비율만 실시간 조절한다. 락온 후보가 바뀌면 그때 스트림 교체.
- HLS 버퍼링(2–6초) 동안은 노이즈가 먼저 나고 방송이 페이드인 — 실제 라디오의 탐색감과 일치하므로 숨기지 않는다.

---

## 4. 방송국 데이터

### 4.1 파일 형식: `stations.json`

위치: 앱 설정 폴더(`%AppData%\SasSelector\stations.json` — 실제 설정 경로 규칙은 `ConfigService`를 따른다). 파일이 없으면 기본 목록으로 생성. 사용자가 직접 편집 가능.

```json
{
  "version": 1,
  "stations": [
    {
      "frequency": 93.1,
      "name": "KBS Classic FM",
      "url": "https://.../stream.m3u8",
      "resolver": "kbs",
      "preset": 4
    },
    {
      "frequency": 93.9,
      "name": "CBS 음악FM",
      "url": "https://.../stream.m3u8",
      "preset": 5
    }
  ]
}
```

| 필드 | 필수 | 설명 |
|---|---|---|
| `frequency` | O | 실제 FM 주파수 (MHz, 소수 1자리). 다이얼 위치 결정 |
| `name` | O | 표시 이름 |
| `url` | △ | 스트림 URL. `resolver`가 있으면 비울 수 있음 |
| `resolver` | X | 서명 URL 발급이 필요한 방송국용 리졸버 ID (§4.3) |
| `preset` | X | 프리셋 슬롯 1–6. 없으면 프리셋 미배정 |
| `region` | X | 기본 `"대한민국"` |
| `logo` | X | 방송국 로고 이미지 경로/URL. Album View 표시용 |

검증 규칙: 주파수 87.5–108.0 범위, 중복 주파수 허용 안 함(경고 후 첫 항목 사용), 잘못된 항목은 건너뛰고 로그(`DiagnosticsLog`)에 남긴다. 파일 전체가 깨졌으면 기본 목록으로 폴백하고 사용자에게 알린다.

### 4.2 기본 목록 (서울, 10개 이하)

| 주파수 | 방송국 | 비고 |
|---|---|---|
| 89.1 | KBS Cool FM | 리졸버 필요 추정 |
| 91.9 | MBC FM4U | 리졸버 필요 추정 |
| 93.1 | KBS Classic FM | 리졸버 필요 추정 |
| 93.9 | CBS 음악FM | |
| 95.1 | TBS FM | |
| 95.9 | MBC 표준FM | 리졸버 필요 추정 |
| 98.1 | CBS 표준FM | |
| 103.5 | SBS Love FM | 리졸버 필요 추정 |
| 104.5 | EBS FM | |
| 107.7 | SBS Power FM | 리졸버 필요 추정 |

실제 스트림 URL은 구현 단계에서 각 방송국 공식 경로로 확인해 채운다. 참고 목록: https://radioko.com/kr/ (74곳 정리, 단 기본 탑재는 위 10개 이하).

### 4.3 서명 URL 문제와 리졸버

KBS 등 일부 방송국은 만료 시간이 박힌 서명 URL(예: `...m3u8?Policy=...&Signature=...`)을 쓴다. 고정 URL을 파일에 넣으면 만료 후 죽는다.

- `resolver` 필드가 있는 방송국은 재생 직전에 방송국별 발급 엔드포인트를 호출해 새 URL을 받는다.
- 리졸버는 방송국당 작은 클래스 하나 (`IRadioStreamResolver.ResolveAsync(station) → Uri`).
- 발급 실패 시: 노이즈 상태 유지 + 표시창에 오류 표시, 재시도 버튼 역할은 프리셋 재클릭.
- **리졸버는 1차 구현에 포함한다** (Jay 결정, 2026-12-23). 제외할 이유는 구현 공수와 발급 방식 변경 리스크뿐인데, KBS 등 핵심 방송국이 서명 URL이라 없으면 기능 자체가 반쪽이 된다.

---

## 5. 재생 엔진

### 5.1 요구 조건

- 입력: HLS(m3u8, AAC), MP3/Icecast, AAC 직접 스트림 혼재
- PCM 샘플에 접근 가능해야 함 (노이즈 믹싱, lowpass, 스테레오 폭, VU 레벨, 페이드)
- 출력 장치 선택 가능 (기존 PLAYBACK 장치 선택과 연동)
- 볼륨/페이드 제어, 빠른 중단

### 5.2 후보 비교

| 후보 | 장점 | 단점 |
|---|---|---|
| **ffmpeg 번들 → PCM 파이프 → NAudio 출력** (추천) | 모든 포맷, PCM 완전 제어, 기존 NAudio와 결합 | 설치 +30MB 안팎, 프로세스 관리, LGPL 라이선스 고지 필요 |
| LibVLCSharp + VideoLAN.LibVLC.Windows | 재생 자체는 가장 쉬움 | PCM 탭이 어려워 노이즈 믹싱/VU 구현이 우회적, +40MB 안팎 |
| NAudio MediaFoundationReader 단독 | 추가 번들 없음 | HLS 지원 불안정 — KBS류 m3u8에서 실패 가능성 높음 |

**결정안: ffmpeg 번들.** `ffmpeg -i <url> -f f32le -ar 48000 -ac 2 pipe:1` 로 PCM을 받아 링버퍼 → 믹서(방송+노이즈+DSP) → NAudio `WasapiOut`(선택 장치). 프로세스는 방송국 교체 시 재시작, 종료 시 확실히 kill.

- ffmpeg 빌드: LGPL 정적 빌드 사용, 라이선스 파일 동봉. **[검증 필요: 배포 형태와 라이선스 조건]**
- 네트워크 재연결: ffmpeg 종료/무음 감지 시 지수 백오프 재시작 (최대 간격 캡).
- 버퍼: HLS 세그먼트 지연을 감안해 1–2초 링버퍼. 언더런 시 노이즈로 메움(실제 라디오답게).

### 5.3 DSP 체인 (믹서 내부, 샘플 단위)

```
방송 PCM ──► gain(거리 기반) ──► lowpass(거리 기반 cutoff) ──┐
                                                              ├─► 합산 ─► 마스터 볼륨 ─► WasapiOut
노이즈 생성 ─► gain(거리 기반) ────────────────────────────────┘
스테레오 폭: L/R을 mid/side로 변환해 side gain을 거리 기반으로 조절
VU 레벨: 합산 후 피크/RMS를 기존 VuMeterScale 경로로 전달
```

거리→파라미터 매핑은 §3.4 표를 연속 함수로 구현하고, 단위 테스트로 고정한다 (§10).

---

## 6. 상태 머신

```
[정지] ──프리셋/숏컷/다이얼 락온──► [탐색] ──버퍼 확보──► [재생]
  ▲                                  │  ▲                    │
  └──────────── 정지 토글 ───────────┘  └── 다이얼 이동 ──────┘
[오류] ◄── 스트림/리졸버 실패 (탐색·재생에서 전이, 재시도 시 탐색으로)
```

- 상태는 Core에 두고(`RadioEngine` 또는 동등), UI는 바인딩만 한다. 튜닝 거리 계산·믹스 파라미터는 순수 함수로 분리해 테스트 가능하게.
- 패널 닫힘 ≠ 정지. 앱 종료 시에만 엔진 정지.
- AutoPower와의 관계: 라디오 재생 중에는 `IsAudioPlaying`이 참이 되므로 셀렉터 자동 전원과 충돌하지 않는지 확인 필요. **[검증 필요]**
- 출력 장치는 Spotify 등 다른 재생과 동일하게 현재 출력(기본 장치/Sound Chain 적용 결과)을 그대로 따른다 (Jay 결정, 2026-12-23). 라디오 전용 장치 고정 없음.

---

## 7. 스킨 자산 설계

기존 스킨 폴더에 라디오 자산 추가 (없는 스킨은 기본 자산 폴백):

```
assets/skins/<Name>/
  radio-dial.png        # FM 다이얼 페이스 (눈금·숫자 포함, 바늘 제외)
  radio-dial-off.png    # DIM/꺼짐 상태 (선택)
  radio-vu.png          # 라디오 VU 페이스
  radio-vu-off.png
  radio-preset-on.png   # 프리셋 버튼 (선택 상태)
  radio-preset-off.png
  radio-tune.png        # TUNE 슬라이더
  radio-dim.png         # DIM 버튼
  skin.json             # radio 섹션 추가: needle 색/굵기, dial 좌표계(88–108 매핑 구간), lamp 색
```

- 바늘은 자산이 아니라 코드로 그린다 (기존 VU needle 방식과 동일하게 `skin.json`에 스펙).
- 다이얼 좌표계: 자산 이미지 안에서 88.0과 108.0의 x 위치를 `skin.json`에 명시해, 스킨마다 눈금 위치가 달라도 바늘이 맞게 한다.
- McIntosh 스킨 자산은 목업(`sas-radio-mock-mcintosh_2231.png`) 기준으로 제작: 다이얼/VU는 McIntosh 블루, 백패널 검정 유리, 버튼 실버.
- 자산 제작 원칙 (기존 합의): 실제 사진 자산은 잘라서 쓰고 다시 그리지 않는다. 다이얼 페이스는 Rose 패널 사진에서 잘라 색만 바꾼 목업이 출발점.

---

## 7.5 세컨드 모니터 (바 디스플레이) 분리 표시

모니터 아래에 11.3인치 바 디스플레이(예: Wisecoco 1920×440, HDMI) 같은 세컨드 모니터를 두고 라디오 UI만 따로 띄우는 사용을 상정한다.

- **프로세스 분리는 하지 않는다.** 같은 프로세스에서 별도 `Window`로 분리한다. 재생 엔진 상태를 직접 공유하므로 메인 창·바 창 동기화에 IPC가 필요 없다.
- 프로세스 분리가 필요한 경우는 크래시 격리, 또는 메인 앱 종료 후에도 라디오만 유지해야 할 때뿐이며, 현재 요구에는 없다.
- 라디오 패널에 "떼어내기/붙이기" 토글을 둔다. 분리 시 테두리 없는 창으로 표시.
- 1920×440급 바 해상도 모니터를 자동 감지해 그쪽에 배치하고, 마지막 위치를 기억한다.
- 바 전용 레이아웃: 가로로 긴 화면에 맞춰 다이얼을 길게 펴고 프리셋·VU를 재배치한다. 터치 지원 모델에서는 다이얼 드래그가 터치로도 동작해야 한다.
- DIM은 바 창에도 동일 적용. 메인 창을 트레이로 최소화해도 바 창은 유지된다. **[검증 필요: 기존 트레이 최소화 동작과의 관계]**

## 8. 설정과 숏컷

### 8.1 AppConfig 추가 필드 (제안)

```csharp
public bool RadioPanelOpen { get; set; }
public double RadioFrequency { get; set; } = 93.1;   // 마지막 주파수
public double RadioVolume { get; set; } = 0.8;
public int RadioDimLevel { get; set; }               // 0=밝음
// 자동 재개 없음: 시작 시 항상 정지 상태, 매번 직접 켠다 (Jay 결정, 2026-12-23)
```

`ConfigVersion` 증가 여부와 마이그레이션은 기존 `ConfigService` 규칙을 따른다.

### 8.2 ShortcutAction 추가 (제안)

```csharp
RadioToggle,        // 재생/정지
RadioPanelToggle,   // 패널 열기/닫기
RadioPreset1..6,    // 또는 RadioPreset + ProfileId 방식 재사용 검토
RadioTuneUp, RadioTuneDown  // 0.1 MHz
```

기존 `ApplyProfile`이 `ProfileId`를 쓰는 패턴이 있으므로, 프리셋도 `RadioPreset` + 슬롯 번호 필드 재사용이 가능한지 검토. **[검증 필요: ShortcutBinding 구조 확장 방식]**

---

## 9. 구현 단계 (제안)

| 단계 | 내용 | 완료 기준 |
|---|---|---|
| 1 | Core: 방송국 모델, `stations.json` 로딩/검증, 튜닝 거리→믹스 파라미터 순수 함수 + 테스트 | 테스트 통과 |
| 2 | 재생 엔진: ffmpeg PCM 파이프, 링버퍼, 믹서(노이즈/DSP), WasapiOut 출력 | 고정 URL 방송국 1곳 재생 + 노이즈 믹싱 청취 확인 |
| 3 | UI: 라디오 드로어, 다이얼/바늘, 프리셋, TUNE, DIM, VU 연동 (McIntosh 자산) | 목업과 비교해 Jay 확인 |
| 4 | 숏컷, 설정 저장, 패널 열림 상태 복원 | 재시작 후 상태 유지 |
| 5 | 리졸버 (KBS 등 서명 URL, 1차 포함) + Album View 로고/채널 표시 | 만료 URL 방송국 재생, Album View 표시 확인 |
| 7 | 세컨드 모니터 분리 창 (바 디스플레이) | 1920×440 모니터 자동 배치, 떼어내기/붙이기 |
| 6 | 스킨 폴백, Default/Default-Amber 자산, 릴리스 노트 | 스킨 전환 시 깨지지 않음 |

각 단계는 독립 커밋. 릴리스 버전은 Jay가 정한다 (직전 v1.2.5-win).

---

## 10. 테스트 계획

- Core 단위 테스트: stations.json 파싱/검증/폴백, 거리→gain/lowpass/폭 매핑 경계값, 락온 히스테리시스, 프리셋 저장/복원
- 수동 청취 테스트: 락온, 다이얼 스윕 시 노이즈 전이, 방송국 교체, 네트워크 끊김/복구, 출력 장치 변경, DIM, 숏컷
- 회귀: 기존 테스트 전체 통과, 셀렉터 기본 동작(전원/소스/앰프/스피커 전환) 영향 없음, AutoPower 충돌 확인

---

## 11. 리스크

| 리스크 | 영향 | 완화 |
|---|---|---|
| 서명 URL 만료/발급 방식 변경 | KBS 등 재생 불가 | 리졸버 분리, 실패 시 오류 표시 |
| ffmpeg 번들 용량·라이선스 | 설치 파일 증가, 고지 의무 | LGPL 빌드 + 라이선스 동봉, 용량 사전 고지 |
| HLS 지연 | 다이얼 반응이 느리게 느껴짐 | 노이즈 선행 + 페이드인으로 탐색감으로 전환 |
| 출력 장치 경합 (Sound Chain/Exclusive) | 무음/장치 전환 충돌 | §6 정책 결정 후 구현 |
| 스킨 자산 부재 | 패널 깨짐 | 기본 자산 폴백 강제 |

---

## 12. 리뷰어 검증 질문

1. ffmpeg 번들 방식이 이 repo의 배포 방식(설치 프로그램, GitHub 릴리스, `-win` 태그 CI)과 충돌하지 않는가? 더 나은 엔진 대안이 있는가?
2. PCM 믹서 + WasapiOut 구조에서 출력 장치 선택/변경, Exclusive mode와의 경합을 어떻게 처리해야 하는가?
3. `stations.json` 스키마와 리졸버 분리 방식이 과하거나 부족하지 않은가?
4. 튜닝 거리→믹스 매핑(§3.4)이 실제 FM 감각과 맞는가? 경계값 조정 제안은?
5. 스킨 자산 추가 방식이 기존 `SkinService`/`skin.json` 구조와 일관적인가?
6. 숏컷 확장 방식(`RadioPreset1..6` vs 슬롯 필드 재사용) 중 어느 쪽이 기존 코드와 맞는가?
7. 상태 머신에서 빠진 전이(오류 복구, 장치 변경, 앱 종료, 패널 닫힘)가 있는가?
8. 단계 나누기(§9)에서 순서나 완료 기준이 잘못된 곳이 있는가?

---

## 13. 결정 사항 (2026-12-23 Jay 확정)

- [x] 재생 중 표시: 라디오 패널 + 메인 윈도우 VU + Album View(방송국 로고·채널 정보). 패널 개폐와 무관하게 항상 표시
- [x] 프리셋 저장: 우클릭
- [x] 리졸버: 1차 포함
- [x] 출력 장치: Spotify 등과 동일하게 현재 출력을 따름
- [x] 자동 재개: 없음. 매번 직접 켠다
- [ ] 표시창 클릭 = 재생 토글 여부 (미결)
