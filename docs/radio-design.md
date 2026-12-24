# S.A.S Selector — FM 라디오 기능 설계 문서

> 작성: 2026-12-23 (KST) · 개정: DeepSeek 검증 반영 (2026-12-23) · 상태: **구현 전 리뷰용** · 대상 repo: `C:\Code\sas-selector` (main, v1.2.5-win 릴리스 이후)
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
- 스킨: `assets/skins/{Default, Default-Amber, McIntosh}/`. **skin.json/style.json은 McIntosh에만 있다** (Default/Amber는 JSON 없이 코드 기본값 사용). PNG 자산(bg-panel, button-on/off, logo-on/off, power-on/off, vu-on/off 등), panel-frame-*/more-frame-*는 McIntosh 전용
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
- 테스트: Core 단위 테스트 존재 (정적 [Fact]/[Theory] 108개, 케이스 수는 실행 결과로 표기)

---

## 3. UX 설계

### 3.1 패널 배치

- 메인 윈도우 하단 드로어로 연다 (MORE 드로어와 같은 방식. ALBUM은 드로어가 아니라 중앙 섹션 교체). 상단 셀렉터 행은 그대로 유지.
- 패널 비율은 목업 그대로 간다 (Jay 결정, 2026-12-23). 메인 창은 SizeToContent + 전체 ScaleTransform + 작업영역 캡 구조라, 배율이 높으면 드로어를 열 때 전체 배율이 내려가 랙이 축소돼 보일 수 있다. 문제가 되면 사용자가 UI 배율을 줄이는 것으로 대응한다.
- 여는 방법: MORE 패널의 `RADIO` 버튼 + 글로벌 숏컷 토글.
- 패널을 닫아도 재생은 계속된다. 재생 중 표시는 패널 개폐와 무관하게 항상 다음 세 곳에 나타난다.
  - 라디오 패널 자체 (방송국·주파수·램프)
  - 메인 윈도우 VU (라디오 레벨로 구동)
  - Album View: 방송국 로고 + 현재 채널 정보 (방송국명, 주파수). 라디오 재생 중에는 Album View가 GSMTC 대신 라디오를 표시하고, 전송 버튼은 라디오 정지를 제어한다. 라디오 정지 시 GSMTC 표시로 복귀한다 (Jay 결정, 2026-12-23)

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
| 표시창 | 표시 전용, 클릭 동작 없음 |

### 3.4 튜닝 감각 (핵심)

실제 FM 수신처럼 주파수 거리 `d = |현재 주파수 − 방송국 주파수|` (MHz)에 따라 소리가 변한다.

| 구간 | 소리 |
|---|---|
| d ≤ 0.05 | 락온. 방송 100%, 노이즈 없음, STEREO 램프 점등 |
| 0.05 < d ≤ 0.15 | 방송 + 노이즈 혼합, 고역 감소(lowpass), 스테레오 폭 축소(모노에 가까워짐) |
| 0.15 < d ≤ 0.35 | 노이즈 우세, 방송 희미하게 |
| d > 0.35 | 노이즈만 (치지직) |

- 락온 히스테리시스: 진입 d ≤ 0.05, 해제 d > 0.08. 프리셋/숏컷 이동은 무조건 스냅.
- lowpass: 락온 구간 무필터, d=0.15에서 cutoff 4 kHz·side gain 0, d=0.35에서 cutoff 1.5 kHz. 계수는 10ms 블록 단위 갱신.
- 노이즈: 밴드패스/핑크 300–6000Hz, 상한 약 −20 dBFS, 크래클은 2–10ms 저확률 버스트. 화이트 풀스케일 금지.
- 스트림 교체 스래싱 방지: 락온 후보가 바뀌어도 250ms 체류(dwell) 후에만 ffmpeg 재시작.

- 노이즈는 PCM으로 생성하는 백색/핑크 노이즈 + 간헐적 크래클. 볼륨은 방송 레벨과 균형 맞춤.
- 다이얼을 빠르게 돌리는 동안 스트림을 매번 재시작하지 않는다. 가장 가까운 방송국 스트림 하나만 유지하고, 믹스 비율만 실시간 조절한다. 락온 후보가 바뀌면 그때 스트림 교체.
- HLS 버퍼링(2–6초) 동안은 노이즈가 먼저 나고 방송이 페이드인 — 실제 라디오의 탐색감과 일치하므로 숨기지 않는다.

---

## 4. 방송국 데이터

### 4.1 파일 형식: `stations.json`

위치: `%APPDATA%\SAS-Selector\stations.json` (`ConfigService.GetDefaultConfigPath()`와 같은 폴더). 기본 목록은 앱 리소스 `stations.default.json`으로 두고, 사용자 파일이 없을 때만 복사한다. 손상 파일은 `.corrupt.<ts>` 백업 후 기본값 폴백 (`ConfigService` 패턴). 사용자가 직접 편집 가능하며, 앱은 이 파일을 다시 쓰지 않는다.

```json
{
  "version": 1,
  "stations": [
    {
      "frequency": 93.1,
      "name": "KBS Classic FM",
      "url": "https://.../stream.m3u8",
      "resolver": "kbs"
    },
    {
      "frequency": 93.9,
      "name": "CBS 음악FM",
      "url": "https://.../stream.m3u8"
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
| `id` | X | 안정 ID. 기본값은 주파수 문자열. 프리셋이 참조한다 |
| `region` | X | 기본 `"대한민국"` |
| `logo` | X | 방송국 로고 이미지 경로/URL. Album View 표시용 |

검증 규칙: 주파수 87.5–108.0 범위, 중복 주파수 허용 안 함(경고 후 첫 항목 사용), url은 http/https만, 미지원 resolver id는 오류 처리, 잘못된 항목은 건너뛰고 로그(`DiagnosticsLog`)에 남긴다. 파일 전체가 깨졌으면 기본 목록으로 폴백하고 사용자에게 알린다.

프리셋 6칸은 stations.json에 두지 않는다. `AppConfig.RadioPresets` (방송국 id 배열, 길이 6)에 저장한다. 사용자가 손 편집한 stations.json을 앱이 다시 쓰는 일을 피하고, 한 방송국을 여러 슬롯에 넣는 것도 가능하게 하기 위해서다.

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

스파이크 실측 완료 (2026-12-23): KBS `cfpwwwapi.kbs.co.kr/api/v1/landing/live/channel_code/{24=93.1,25=89.1}`, MBC `sminiplay.imbc.com/aacplay.ashx?channel={mfm=91.9,sfm=95.9}`, SBS `apis.sbs.co.kr/play-api/1.0/livestream/{powerfm,lovefm}/pc`가 서명 URL을 발급한다. CBS(93.9/98.1 `m-aac.cbs.co.kr`), TBS(95.1 `cdnfm.tbs.seoul.kr`), EBS(104.5)는 직접 HLS로 ffmpeg 디코딩 확인. 기본값은 `RadioStationDefaults`에 반영됨. 목업 프리셋(89.7, 94.5)은 예시이며 기본 목록과 다를 수 있다. 참고 목록: https://radioko.com/kr/ (74곳 정리, 단 기본 탑재는 위 10개 이하).

### 4.3 서명 URL 문제와 리졸버

KBS 등 일부 방송국은 만료 시간이 박힌 서명 URL(예: `...m3u8?Policy=...&Signature=...`)을 쓴다. 고정 URL을 파일에 넣으면 만료 후 죽는다.

- `resolver` 필드가 있는 방송국은 재생 직전에 방송국별 발급 엔드포인트를 호출해 새 URL을 받는다.
- 리졸버는 방송국당 작은 클래스 하나 (`IRadioStreamResolver.ResolveAsync(station) → Uri`).
- 발급 실패 시: 노이즈 상태 유지 + 표시창에 오류 표시, 재시도 버튼 역할은 프리셋 재클릭.
- **재생 중 만료 대응**: 서명 URL은 재생 중에도 만료된다 (ffmpeg가 m3u8을 주기적으로 재요청하다 403). URL의 만료 시각을 파싱해 만료 전 선제 재발급 + 스트림 재시작하고, ffmpeg 비정상 종료/403 감지 시 재발급 후 1회 재시작한다. 리졸버 결과는 만료 마진을 두고 캐시한다.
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

- ffmpeg 공급: **git에 커밋하지 않는다.** CI에서 LGPL 빌드를 SHA256 고정으로 다운로드해 publish 폴더에 배치하고, 로컬은 `tools\ffmpeg\ffmpeg.exe`(gitignore) + 다운로드 스크립트, 없으면 명확한 오류. csproj의 기존 `assets\skins\**\*.*` Content 복사 패턴과 같은 방식으로 publish에 포함하면 Inno Setup이 재귀 포함한다.
- 라이선스: LGPL 빌드 + 별도 프로세스 실행 + LICENSE/소스 링크 고지 파일 동봉으로 확정. 설치본은 약 56.7MB → 85MB, 미서명 ffmpeg.exe의 SmartScreen/AV 오탐 가능성 인지.
- ffmpeg stderr는 비동기로 drain한다 (파이프 버퍼가 차면 ffmpeg가 멈춤). 기본 인자 후보: `-vn -sn -dn -nostdin -loglevel error -reconnect 1 -reconnect_streamed 1 -reconnect_delay_max 5`.
- 자식 프로세스 정리: Job Object(kill-on-close)로 크래시 시에도 잔류를 막는다. `App.OnExit`의 Dispose만으로는 크래시 정리가 안 된다.
- 네트워크 재연결: ffmpeg 종료/무음 감지 시 지수 백오프 재시작 (최대 간격 캡).
- 버퍼: HLS 세그먼트 지연을 감안해 1–2초 링버퍼. 언더런 시 노이즈로 메움(실제 라디오답게).
- 출력: 공유 모드 `WasapiOut(device, AudioClientShareMode.Shared, ...)`. 링버퍼를 `ISampleProvider`(믹서)로 감싸 `WasapiOut.Init(mixer)`에 넘긴다. Equalizer APO는 엔드포인트 DSP 체인에 적용되므로 라디오도 Sound Chain EQ를 탄다 (의도된 동작).
- 장치 변경: `DefaultPlaybackDeviceChanged`/`EndpointsChanged` 구독 → WasapiOut 재생성. Sound Chain 프로필 적용과 MORE 드로어 장치 변경도 이 경로를 탄다. 기본 장치 MMDevice 취득 API가 `IWindowsAudioController`에 없으므로 추가한다.
- Exclusive 경합: 다른 앱이 독점 점유 중이면 공유 스트림 초기화가 실패할 수 있다. [장치 대기] 상태 + 지수 백오프 + 표시창/알림으로 처리한다.

### 5.3 DSP 체인 (믹서 내부, 샘플 단위)

```
방송 PCM ──► gain(거리 기반) ──► lowpass(거리 기반 cutoff) ──┐
                                                              ├─► 합산 ─► 마스터 볼륨 ─► WasapiOut
노이즈 생성 ─► gain(거리 기반) ────────────────────────────────┘
스테레오 폭: L/R을 mid/side로 변환해 side gain을 거리 기반으로 조절
VU: 별도 경로를 만들지 않는다. `WasapiAudioService`가 엔드포인트/세션 미터 피크를 20ms마다 캐시하므로, 기본 장치로 공유 재생하면 기존 VU가 노이즈 믹싱 결과까지 자동 반영한다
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
- 전원 정책 (Jay 결정, 2026-12-23): SAS가 꺼져 있으면 스피커로 소리가 안 나므로, **라디오 재생 시작 시 SAS 전원을 켠다.** AutoPower 판단에도 라디오 재생을 포함한다 (재생 중 Auto OFF가 전원을 끄지 않도록). 헤드폰 경우는 SAS 켜진 것으로 가정한다.
- VU 게이트는 현행 유지: `!IsPoweredOn`이면 VU 주차, AlbumView ON이면 VU 갱신 없음. 라디오 재생 시 전원이 켜지므로 실사용에서는 문제되지 않는다.
- 추가 전이: [재생]→[정지] 토글, [오류]→[정지]/[탐색], [재생]→[재연결중(백오프)]→[재생]/[오류], [장치 대기](Exclusive/초기화 실패), 장치 변경/제거 시 WasapiOut 재생성, 락온 밖 이탈 시 스트림 유지+믹스 0 상태와 노이즈만 상태의 구분, 앱 종료/크래시 시 ffmpeg 정리(Job Object), 바 창 분리 상태에서 메인 창 트레이 최소화/복원/종료 규칙.
- 숏컷 게이트: `HotKeyManager.ExecuteBindingAsync`는 기기 오프라인/메뉴 잠금/전원 게이트를 통과시킨다. 라디오 액션은 이 게이트 앞에서 분기해, 기기 오프라인에서도 동작하게 한다 (단, 재생 시작 시 전원 켜기는 시도한다). 숏컷 콜백은 Task.Run이므로 엔진 API는 thread-safe 또는 Dispatcher 마샬링.
- 출력 장치는 Spotify 등 다른 재생과 동일하게 현재 출력(기본 장치/Sound Chain 적용 결과)을 그대로 따른다 (Jay 결정, 2026-12-23). 라디오 전용 장치 고정 없음.

---

## 7. 스킨 자산 설계

기존 스킨 폴더에 라디오 자산 추가. PNG 폴백은 기존 규칙(현재 스킨 → Default)을 따르므로 **Default 폴더에 라디오 PNG를 반드시 넣는다.** 라디오 스펙은 skin.json이 아니라 별도 `radio.json`으로 분리한다 (Default/Amber에는 skin.json이 없고, 기존 파서는 알 수 없는 키를 무시하므로 호환 문제 없음):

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
  radio.json            # needle 색/굵기, dial 좌표계(88.0/108.0의 정규화 x 0..1), lamp 색
```

- 바늘은 자산이 아니라 코드로 그린다. 기존 `NeedleSpec`은 VU 크기(185×92)에 하드코딩돼 있어 재사용 불가 — FM 다이얼은 회전이 아니라 x 선형 이동이므로 별도 `RadioNeedleSpec`을 둔다. 노출은 기존 DynamicResource + Canvas.Left 패턴.
- 다이얼 좌표계: 자산 이미지 안에서 88.0과 108.0의 x 위치를 이미지 폭 기준 정규화 좌표(0..1)로 `radio.json`에 명시해, 스킨마다 눈금 위치가 달라도 바늘이 맞게 한다.
- McIntosh 스킨 자산은 목업(`sas-radio-mock-mcintosh_2231.png`) 기준으로 제작: 다이얼/VU는 McIntosh 블루, 백패널 검정 유리, 버튼 실버.
- 자산 제작 원칙 (기존 합의): 실제 사진 자산은 잘라서 쓰고 다시 그리지 않는다. 다이얼 페이스는 Rose 패널 사진에서 잘라 색만 바꾼 목업이 출발점. 생성 스크립트는 tools에 커밋한다.
- 자산/코드 분류: TUNING/STEREO 램프, 표시창 배경, 지역 표시판, TUNE 슬라이더 트랙/썸, 프리셋 버튼, DIM 버튼은 자산. 라디오 VU는 비율이 같으면 기존 vu-on/off 재사용을 우선 검토하고, 다르면 radio-vu를 둔다. off 자산은 미점등면이다.
- 표시창 포맷: 목업의 `aac 32bits 44.1kHz 2ch`는 부정확하다. ffprobe(같은 번들)로 원본 codec/sample_rate/channels를 읽어 `CBS FM · AAC 44.1kHz 2ch` 형식으로 표시한다.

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

`ConfigVersion` 증가 여부와 마이그레이션은 기존 `ConfigService` 규칙을 따른다. **주의**: `AppConfig.Clone()`은 수동 복사라 새 필드를 Clone()/Normalize()에 반드시 넣어야 한다 (빠지면 저장 때 조용히 사라짐). `RadioPanelOpen`은 AlbumView의 저장 가드 패턴을 따른다.

### 8.2 ShortcutAction 추가 (제안)

```csharp
RadioToggle,        // 재생/정지
RadioPanelToggle,   // 패널 열기/닫기
RadioPreset1..6,    // 또는 RadioPreset + ProfileId 방식 재사용 검토
RadioTuneUp, RadioTuneDown  // 0.1 MHz
```

`RadioPreset1..6`를 enum 끝에 연속으로 추가한다 (기존 Source1..3 산술 패턴과 동일). `ProfileId`(Guid?) 재사용은 타입 불일치로 하지 않는다. 직렬화는 이름 기반이라 기존 설정 호환 문제 없음. 설정 UI 반영 지점: `SettingsViewModel.BuildShortcutTargets`, `DescribeShortcutTarget`, `SettingsWindow.xaml`.

---

## 9. 구현 단계 (제안)

| 단계 | 내용 | 완료 기준 |
|---|---|---|
| 0 | 스파이크: ffmpeg 공급 방식 확정, KBS/MBC/SBS 실제 스트림·리졸버 필요 여부 실측 | 방송국별 재생 가능 여부 표 |
| 1 | Core: 방송국 모델, stations.json 로딩/검증, 튜닝 거리→믹스 파라미터 순수 함수 + 테스트 | dotnet test 전체 통과, 기존 회귀 0 |
| 2 | 재생 엔진: ffmpeg PCM 파이프, 링버퍼, 믹서(노이즈/DSP), WasapiOut 출력, 리졸버(만료 재발급 포함) | 고정 URL + 서명 URL 방송국 재생, 장치 변경 후 재생성, ffmpeg 강제 종료 후 백오프 복구, 앱 종료·크래시 시 ffmpeg 잔류 0, Exclusive 동시 실행 시 오류 표시 |
| 3 | Default 라디오 자산 + SkinService radio.json 확장 | 스킨 전환 시 폴백 동작 |
| 4 | UI: 라디오 드로어, 다이얼/바늘, 프리셋, TUNE, DIM, VU 연동 (McIntosh 자산), Album View 라디오 표시 | renderprobe 오프스크린 검증 + 목업 비교 Jay 확인 |
| 5 | 숏컷, 설정 저장, 패널 열림 상태 복원 | 재시작 후 상태 유지, 기기 오프라인에서 라디오 숏컷 동작 |
| 6 | 세컨드 모니터 분리 창 (바 디스플레이) | 1920×440 모니터 자동 배치, 떼어내기/붙이기 |
| 7 | 스킨 폴백 정리, 릴리스 노트, 설치본 크기/라이선스 고지, CI ffmpeg 동봉 설치본 빌드 | CI 설치본 1회 빌드 성공 |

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
| 서명 URL 재생 중 만료 (403) | 재생 중단 | 만료 전 선제 재발급 + 재시작 (§4.3) |
| ffmpeg stderr 데드락 / 자식 잔류 | 재생 멈춤, 프로세스 누수 | stderr 비동기 drain, Job Object |
| 다이얼 드래그 중 스트림 교체 스래싱 | CPU/네트워크 폭주 | dwell 250ms + 히스테리시스 |
| AutoPower/Album View 충돌 | 재생 중 전원 꺼짐, 표시 혼선 | §6 정책 (전원 켜기, Album 라디오 우선) |
| 방송사 엔드포인트 변경 | 리졸버 파손 | 진단 로그 + 사용자 편집 가능 stations.json |
| 설치본 용량/AV 오탐 | 설치 거부감 | LGPL 빌드, 고지 파일, x64 전용 |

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
- [x] 표시창: 표시 전용, 클릭 동작 없음
- [x] 패널 비율: 목업 그대로. 배율 캡으로 랙이 축소되면 UI 배율을 줄여 대응
- [x] 전원: 라디오 재생 시작 시 SAS 전원 켜기, AutoPower 판단에 라디오 포함, VU 게이트 현행 유지
- [x] Album View: 라디오 재생 중 로고/채널 표시 + 전송 버튼은 라디오 제어, 정지 시 GSMTC 복귀
- [x] DeepSeek 검증 수용: 락온 0.05/0.08, 프리셋 분리 저장, radio.json 분리, VU 엔드포인트 미터 단일화, 숏컷 게이트 분기, 리졸버 만료 대응, ffmpeg CI 공급


## 스트림 주소 출처

- https://radio.bsod.kr/ — 국내 라디오 방송국 스트림 주소를 얻기 좋은 곳 (Jay, 2026-12-24)
