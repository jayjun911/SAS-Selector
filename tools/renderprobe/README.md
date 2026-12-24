# renderprobe — 오프스크린 레이아웃 검증 도구

앨범뷰(ALBUM) 레이아웃을 **실제 `MainWindow`로** 렌더해서 좌표를 실측하는 콘솔 프로브입니다.
앱 UI를 눈으로 보지 않고도 "블러 배경이 divider 선까지 닿는지 / 아트 크기·패딩"을 숫자로 확인할 수 있습니다.

## 실행

```powershell
cd tools\renderprobe
dotnet run -c Release
```

## 출력 예시 (검증 기준)

```
root size          : 1396 x 268.7
divider lines (x)  : 76  247.3  418.7  926  1097.3  1268.7
album backdrop rect: x 418.7 .. 927.3  (w 508.7 x h 178.7)
edges              : left line 418.7 (gap 0) | right line 927.3 (gap 0)
album art tile     : x 430 y 11.3 w 156 h 156
png                : ...\bin\Release\net10.0-windows10.0.19041\album-render.png
window min height  : 0 (0 = SizeToContent can hug the rack) | closed rack 180
always on top      : button ok | bound command ok | toggle works True | drawer width 1396
ui scale 0.60      : closed window content 108 tall (expected 108)
ui scale 0.80      : closed window content 144 tall (expected 144)
ui scale 1.00      : closed window content 180 tall (expected 180)
ui scale 1.50      : closed window content 270 tall (expected 270)
MinHeight clamp    : none
radio status align : McIntosh label dy 0 | lamp dy 0 (TUNING y 305.3 h 12.7 | STEREO y 305.3 h 12.7)
radio display box  : McIntosh x 384.7..950.7 | preset art 385..951 | delta L -0.3 R -0.3
radio needles      : McIntosh vu pivot (116.7,75.3) tip y 10.8 (up: True) | tuning pivot y 14 tip y 81.5 (down: True, dial h 104)
radio vu pin       : McIntosh root (116.7,75.27) | pin (116.7,75.27) | rot (116.7,75.27) | offset 0 | hub base y 75.27 cx 116.7
radio lamps        : McIntosh locked TUNING #FF2E9BFF STEREO #FFE83A1E glow True | unlocked #FF33373D
radio left align   : McIntosh dial canvas x 30 w 1290 | vu host x 46.7 | dial face 50 | vu face 50 | delta 0
radio status align : Default label dy 0 | lamp dy 0 (TUNING y 304.7 h 13.3 | STEREO y 304.7 h 13.3)
radio display box  : Default x 384.7..950.7 | preset art 385..951 | delta L -0.3 R -0.3
radio needles      : Default vu pivot (116.7,75.3) tip y 10.8 (up: True) | tuning pivot y 14 tip y 81.5 (down: True, dial h 104)
radio vu pin       : Default root (116.7,75.27) | pin (116.7,75.27) | rot (116.7,75.27) | offset 0 | hub base y 75.27 cx 116.7
radio lamps        : Default locked TUNING #FF2E9BFF STEREO #FFE83A1E glow True | unlocked #FF33373D
radio left align   : Default dial canvas x 10 w 1330 | vu host x 14.7 | dial face 17 | vu face 17 | delta 0
radio bar align    : root 1872x408 | dial x 0 w 1872 | vu x 6.3 w 348 | dial face 33 | vu face 34 | delta 1
```

- `window min height : 0` / `MinHeight clamp : none` → 닫힌 MORE 드로어 아래에 배경 밴드가 남지 않음
  (예전 `MinHeight=180`은 약 80% 이하 배율에서 창을 180으로 클램프 → 드로어가 덜 닫힌 것처럼 보였음)
- `always on top` → MORE 드로어의 [항상 위] 버튼이 바인딩되어 `AlwaysOnTop`을 실제로 토글하는지 확인
  (드로어 폭은 1396 그대로 = 버튼 추가로 창이 넓어지지 않음)
- `closed window content` = 180 × 배율. `MinHeight`가 이 값(60% 기준) 이상이면 FAIL로 종료
- `edges ... gap 0/0` → 블러 배경이 좌·우 vertical divider **선에 정확히** 맞닿음
- `album art tile 156 x 156 @ y 11.3` → 섹션 높이 180에서 상하 패딩 균등
- `album-render.png` → 테스트 아트(오렌지→블루 램프)로 렌더한 실제 레이아웃 이미지
- `radio left align` / `radio bar align` → FM 다이얼과 라디오 VU **유리 면의 왼쪽 x**가 같은지(스킨별 `radio.json`의
  `dialFaceLeftX`/`vuFaceLeftX` 인셋으로 VU를 보정). `delta`가 ±1.5px를 넘으면 FAIL. `radio-render-<Skin>.png`도 저장
- `radio status align` → TUNING / STEREO 램프·라벨 쌍의 세로 중심이 같은지(램프 라벨 스타일의 `Margin=0,5,0,0`이 새어 들어오지 않도록 두 라벨 모두 `Margin=0` + `VerticalAlignment=Center`). `dy`가 ±0.6px를 넘으면 FAIL- `radio display box` → 디스플레이 박스 좌우 끝이 첫/마지막 프리셋 버튼 아트 좌우 끝(ItemsControl 안쪽 7dip)과 같은지
- `radio needles` → VU 바늘은 아래 피벗에서 위로, TUNING 미터 바늘은 위 피벗에서 아래로 매달리는지
- `radio lamps` → 락온 시 TUNING 파랑/STEREO 빨강 + glow, 해제 시 회색인지
## 동작 방식

1. `SasSelector.App.App`을 생성해 `App.xaml` 리소스 로드 (`Application.ResourceAssembly` 경고는 무해)
2. `ConfigureServices()`(private static, reflection)로 DI 컨테이너를 만들어 실제 `MainWindow`/`MainViewModel` 확보
   — `%APPDATA%\SAS-Selector\config.json`을 건드리지 않도록 **임시 config 경로**를 넘깁니다
3. `AlbumView = true` + 합성 아트 주입(미디어 폴은 in-flight로 막음) → measure/arrange → 시각 트리를 돌며 좌표 수집
4. `RenderTargetBitmap`으로 PNG 저장

`csproj`가 `..\..\assets\**`를 `Assets\...` 논리 이름으로 Resource에 링크하는 이유: `MainWindow.xaml`이
`/Assets/...` **상대 팩 URI**(= 진입 어셈블리 기준)를 쓰기 때문에, 프로브 exe에도 같은 리소스 이름이 필요합니다.

> 이 프로젝트는 `SAS-Selector.sln`에 포함하지 않았습니다 (CI 빌드 대상 아님).
