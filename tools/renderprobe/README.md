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
```

- `edges ... gap 0/0` → 블러 배경이 좌·우 vertical divider **선에 정확히** 맞닿음
- `album art tile 156 x 156 @ y 11.3` → 섹션 높이 180에서 상하 패딩 균등
- `album-render.png` → 테스트 아트(오렌지→블루 램프)로 렌더한 실제 레이아웃 이미지

## 동작 방식

1. `SasSelector.App.App`을 생성해 `App.xaml` 리소스 로드 (`Application.ResourceAssembly` 경고는 무해)
2. `ConfigureServices()`(private static, reflection)로 DI 컨테이너를 만들어 실제 `MainWindow`/`MainViewModel` 확보
3. `AlbumView = true` + 합성 아트 주입 → measure/arrange → 시각 트리를 돌며 좌표 수집
4. `RenderTargetBitmap`으로 PNG 저장

`csproj`가 `..\..\assets\**`를 `Assets\...` 논리 이름으로 Resource에 링크하는 이유: `MainWindow.xaml`이
`/Assets/...` **상대 팩 URI**(= 진입 어셈블리 기준)를 쓰기 때문에, 프로브 exe에도 같은 리소스 이름이 필요합니다.

> 이 프로젝트는 `SAS-Selector.sln`에 포함하지 않았습니다 (CI 빌드 대상 아님).
