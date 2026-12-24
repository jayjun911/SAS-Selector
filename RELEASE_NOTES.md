# S.A.S Selector v1.5.0 (Windows)

**S.A.S Selector (by HiFiDigi Club)** Windows 데스크톱 릴리스입니다.
이번 릴리스에는 **Windows 설치본**만 포함됩니다.

> 📖 Windows 상세 설명서: **[한글 사용설명서](docs/USER_GUIDE.ko.md)**

---

## ✨ v1.5.0 변경 사항

### 📻 FM 라디오
- McIntosh 스타일 라디오 패널: 다이얼, TUNING / STEREO 램프, 아날로그 VU 미터 2개, 프리셋 10개
- 롤러(다이얼) 드래그·휠·화살표 튜닝, 오프주파수 노이즈·디튠 사운드
- DIM 스위치(다이얼/VU 밝기 + 클릭 사운드)
- 방송국 락온 시 TUNING/STEREO 램프 점등, 니들·VU 피벗 기하 정렬 (Default / Default-Amber / McIntosh 스킨)

### 🌍 국가별 방송국 라이브러리
- 국가 선택 드롭다운: 대한민국 / 미국 / 일본 / 영국 / 독일 / 프랑스
- 대한민국: FM 16개 방송국(주파수순), 기본 FAVORITES 10개
- 해외: 인터넷 전용 방송국 12개씩(총 60개), 국가별 기본 FAVORITES 10개
- 방송국 목록이 번들 JSON(`radio/countries.json`, `radio/stations/<국가>.json`)으로 분리되어 앱 업데이트로 갱신 가능
- 사용자 편집은 `%APPDATA%\SAS-Selector\radio`에 오버레이로 저장(기존 `stations.json`은 자동 분할·백업)
- 라디오 설정 창 새 디자인: 전체 방송국 / FAVORITES 10슬롯, 드래그 앤 드롭, ▲▼, 추가·수정·삭제, 국가 추가
- **초기화** 버튼: 선택한 국가를 번들 기본값(방송국·프리셋)으로 복원
- 방송국 로고: 설정 창에서 변경/제거, `radio-logos` 번들 로고(주파수/`i` id/국가 하위폴더) 폴백
- 인터넷 전용 방송국(`i101` 등) 지원: 다이얼 위치 없이 프리셋/DLNA로 재생

### 📀 앨범 뷰
- 라디오 재생 중 방송국 로고 표시, 잠금 상태에서 로고·배경 선명하게 표시
- ±0.1 MHz 근접(비잠금) 상태에서는 로고·배경·컨트롤을 dim 처리, 범위 밖에서는 로고 제거
- 앨범 뷰에서 일시정지해도 방송국 정보를 유지하고 재생 버튼으로 즉시 재개

### 📡 DLNA 캐스팅
- 네트워크의 UPnP/DLNA 렌더러 검색 후 방송국 스트리밍 전송
- KBS/MBC/SBS 서명 URL은 로컬 HLS 릴레이로 재발급해 재생 유지
- 캐스팅 중에는 VU 파킹, Auto Power 재생 중 처리, 전용 배지 표시

### 🖥️ UI / 스킨
- 타이틀바 없는 창, 창 배경 아무 곳이나 드래그해 이동
- 창 우클릭 메뉴: 최소화(트레이로 숨기기) / 종료
- Default 스킨 파란 선택색, Default-Amber 앰버 텍스트
- 방송국/국가 문자열 모지바케 자동 복구

### 🐞 수정
- SBS Love/Power FM resolver 경로, 해외/국내 스트림 안정성 개선
- 롤러 오프셋·드래그·화살표 튜닝 동작 수정
- 라디오 VU 니들 피벗/핀/라벨 정렬, 스킨별 레이아웃 보정
- 앨범 뷰 로고 중첩/잔상 제거, 일시정지 후 재생 불가 문제 수정
- RADIO 버튼으로 패널을 끄면 라디오 재생/프리버퍼/DLNA 캐스팅까지 완전 종료
- Spotify 등 외부 미디어 재생 시 앨범 뷰가 해당 미디어 화면으로 정상 복귀

---

## 다운로드

| 플랫폼 | 배포 파일 | 비고 |
| --- | --- | --- |
| **Windows 10 / 11 (x64)** | **`SAS-Selector-Setup-1.5.0.exe`** | Inno Setup 6, `.NET 10` 런타임 내장(self-contained), ffmpeg 포함, 시작 시 자동 실행 옵션 |

---

## 설치 안내

### 💻 Windows
- 기존 앱을 종료한 뒤 새 설치본을 실행하세요. 설정(`%APPDATA%\SAS-Selector\config.json`)과 스킨, 라디오 사용자 편집(`%APPDATA%\SAS-Selector\radio`)은 그대로 유지됩니다.
- 설치는 기존 폴더(`%LOCALAPPDATA%\Programs\SAS-Selector`)에 덮어쓰기로 반영됩니다.

---

## 제한 사항

- **iOS 미디어 컨트롤 미지원**: iOS 공개 API 정책상 다른 앱의 재생 정보를 읽을 수 없습니다. Android는 기존 미디어 바를 사용합니다.
- **모바일 기능 범위**: Windows 전용 기능(Windows 재생 장치 전환, 전역 단축키, 이벤트 트리거, WASAPI 자동 전원, 라디오 패널, DLNA 캐스팅)은 모바일에 포함되지 않습니다.
- 기기 본체의 로컬 `SETTING` 메뉴가 열려 있는 동안에는 펌웨어 사양상 원격 제어가 잠깁니다.
