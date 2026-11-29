# Dot Map Maker (도트 맵메이커)

위에서 비스듬히 내려다보는 **픽셀(도트) 배경 맵**을 코드로 만드는 도구예요. 지형, 물, 숲, 마을을 규칙에 따라 그리고, 밤 불빛 레이어와 움직이는 구름용 데이터까지 함께 만들어요.

*A procedural generator for top-down oblique pixel-art background maps (terrain, water, forests, villages), plus a night-light layer and data for moving cloud shadows.*

## 예시

| 기본 구성 (`-Seed 7`) | 같은 맵, 밤 불빛 미리보기 |
|---|---|
| ![기본 구성](docs/images/map_default.png) | ![밤](docs/images/map_default_night.png) |
| **어두운 비 미리보기** | **불빛 레이어 `lake_map_lights_1x.png`** |
| ![어두운 비](docs/images/map_default_rain.png) | ![불빛 레이어](docs/images/layer_lights.png) |

### 시간대 × 날씨

빌드하면 시간대 4가지와 날씨 5가지를 조합한 20장(`out/cond_<시간>_<날씨>.png`)과 모음 그림(`out/cond_grid.png`)이 함께 만들어져요. 어두울수록 건물 불빛과 가로등이 켜지고, 맑거나 흐린 날에는 구름 그림자가 땅 위에 져요. 비는 떨어져 튀고, 눈은 흔들리며 내려와 잠깐 머물다 사라져요(물 위에서는 바로 녹아요). 쌓이는 눈은 기본으로 꺼져 있고, 켜면(앱 설정 SETTLE) 눈이 오는 동안 땅과 지붕, 나무 위에 점점 쌓이고 그치면 천천히 녹아요.

가로는 맑음 → 흐림 → 비 → 안개 → 눈, 세로는 아침 → 낮 → 저녁 → 밤이에요.

![시간대 × 날씨](docs/images/conditions_grid.png)

| 아침 · 맑음 | 저녁 · 흐림 |
|---|---|
| ![아침 맑음](docs/images/cond_morning_sunny.png) | ![저녁 흐림](docs/images/cond_dusk_cloudy.png) |
| **밤 · 비** | **낮 · 안개** |
| ![밤 비](docs/images/cond_night_rain.png) | ![낮 안개](docs/images/cond_day_mist.png) |

**불빛:** 창문이 바라보는 방향으로 땅을 밝히고, 옆이나 뒤 벽 창문의 빛도 있어요. 게임에서는 배경을 어둡게 한 뒤 불빛 레이어를 더하기 합성으로 얹어요.

**구름:** 구름 자체는 그리지 않아요. 이어 붙여도 끊기지 않는 구름 그림을 천천히 흘리면서 땅에는 그림자, 물에는 옅은 비침으로 써요. `tools\serve.ps1`로 움직이는 미리보기를 볼 수 있어요.

![구름 그림](docs/images/layer_cloud_tile.png)

무작위 구성(`-RandomLayout`)은 씨앗값마다 호수, 강, 마을, 성채, 길, 다리 배치가 달라져요.

| `-Seed 101` | `-Seed 202` |
|---|---|
| ![seed 101](docs/images/map_seed101.png) | ![seed 202](docs/images/map_seed202.png) |
| **`-Seed 303`** | **`-Seed 404`** |
| ![seed 303](docs/images/map_seed303.png) | ![seed 404](docs/images/map_seed404.png) |

가운데 돌 광장(게임 보드 자리)은 선택이에요. `-NoPlaza`를 주면 광장 없이 성채가 가운데로 오고, 길은 성채 문에서 마을로 이어져요.

| `-RandomLayout -NoPlaza -Seed 505` | `-RandomLayout -NoPlaza -Seed 606` |
|---|---|
| ![seed 505 no plaza](docs/images/map_seed505_noplaza.png) | ![seed 606 no plaza](docs/images/map_seed606_noplaza.png) |

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build.ps1 -RandomLayout -Seed 202 -Out out\seed202
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build.ps1 -RandomLayout -NoPlaza -Seed 505 -Out out\seed505
```

## 특징

- **픽셀 규칙:** 한 가지 픽셀 크기, 흐림이나 반투명 섞기 없음, 외톨이 픽셀 정리, 고정 팔레트(기본 50색)를 지켜요.
- **물:** 수면은 한 가지 색이에요. 물가 오브젝트는 오브젝트마다 조금씩 다른 단색으로 비쳐요. 물가에는 모래띠와 땅이 꺼지는 어두운 면이 있어요.
- **숲:** 빽빽한 나무 덩어리의 바깥에만 외곽선을 그리고, 숲 안쪽은 깊을수록 어두워요. 나무 색은 무리 지어 변해요(초록 계열 4가지, 주황과 갈색 단풍).
- **오브젝트:** 건물과 나무만 있고, 땅 위에만 놓여요. 길과 길이 아닌 곳은 경계선으로 구분돼요. 무작위 구성에서는 물가 집(30px 이내)은 수면 쪽을, 그 밖의 집은 가장 가까운 길 쪽(길에서 멀면 마을 중심 쪽)을 8방향으로 바라봐요.
- **밤 불빛:** 창문이 바라보는 방향으로 빛이 부채꼴로 퍼져요. 옆이나 뒤 벽의 창문 불빛도 있고, 밝기는 단계로 나뉘어요. 빛 앞을 나무나 건물이 가리면 빛이 멈추고 그 뒤에 그림자가 생겨요.
- **가상 구름:** 구름 자체는 그리지 않아요. 땅에는 그림자, 물에는 옅은 비침만 지나가도록 데이터를 따로 내보내요.
- **두 곳에서 실행:** Windows PowerShell 빌드와 Unity(에디터, 게임 실행 중) 모두에서 같은 코드로 같은 그림을 만들어요.
- **화면 비율:** 기본 맵 크기 880×900이 폰 가로(16:9, 20:9)와 세로(9:16)를 모두 채워요. 가운데 돌 광장은 8×8 아이소 보드가 들어가는 크기예요.

## 준비물

- Windows PowerShell 5.1 이상과 .NET Framework(`System.Drawing`). 따로 설치할 것은 없어요.
- **스프라이트 팩:** `packs/` 아래에 두세요. 형식은 [`packs/README.md`](packs/README.md)에 있어요. 저장소에는 들어 있지 않아요.
- **(선택) 색감 기준 그림:** `reference/game_background.png`. 자세한 내용은 [`reference/README.md`](reference/README.md)에 있어요.

## 실행

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build.ps1
```

| 옵션 | 기본값 | 뜻 |
|---|---|---|
| `-Seed` | 7 | 같은 값이면 같은 그림이 나와요 |
| `-Out` | `out\` | 결과 폴더 |
| `-Pack` | `packs\lakeside_village_8dir` | 스프라이트 팩 폴더 |
| `-Tone` | 끔 | `reference\game_background.png`의 색감으로 물·숲·땅 색을 옮겨요 |
| `-PaletteRule` | 켬 | 고정 팔레트(지형 14색, 나무 28색, 건물 8색) |
| `-Focus` | 끔 | 틸트 시프트 흐림 |
| `-StaticClouds` | 끔 | 물에 구름 반사를 그려 넣어요(끄면 게임에서 움직이는 구름으로 대신) |
| `-RandomLayout` | 끔 | 씨앗값으로 호수, 강, 마을, 성채, 길, 다리를 새로 배치해요. 끄면 기본 구성을 써요 |
| `-NoPlaza` | 끔 | 가운데 돌 광장(게임 보드 자리)을 그리지 않아요 |
| `-MapSize` | `1` | 맵 크기. `1.5`, `2`처럼 기본 880×900의 배수나 `1600x900`처럼 가로×세로(짝수, 640×360 이상). 원래 구성은 가운데에 있고, 무작위 구성은 넓이에 맞춰 호수·마을이 늘어나요. 2배면 만드는 데 약 10초(Unity는 약 20초), 오브젝트가 약 2만 개예요 |
| `-VillageSize` | `medium` | `-RandomLayout`에서 건물 뭉치(마을)마다의 규모. `small`은 집 3~5채, `medium`은 6~11채, `large`는 12~19채, `xlarge`는 20~29채, `xxlarge`는 30~44채, `huge`(거대)는 65~100채예요(거대 마을은 가장자리 세 곳에서도 길이 이어져 길이 여러 갈래로 들어와요). 값 하나면 모든 마을에, `mixed`면 마을마다 무작위로(small~xlarge 각 22%, xxlarge 8%, huge 4%), `large,small,small`처럼 목록을 주면 마을 하나씩 차례로 정해요(목록 길이 = 물가 마을 수). 이와 별도로 맵마다 숲속 빈터 마을이 1~2개(small 또는 medium, 60px 안에 물 없음) 생겨요. 큰 마을부터 자리를 잡고, 자리가 없으면 한 단계 작아져요. medium이 아닌 마을은 캔버스와 성채를 벗어나지 않고, 마을로 들어오는 길이 큰길이 되도록 길에 닿는 집은 옆 빈자리로 옮겨요(빈자리가 없으면 빼요). 마을마다 크기에 따라 여관·대장간·예배당(각 4종 디자인 중 하나)이 들어서고(small은 가끔 하나, medium 1채, large 2채, xlarge 이상 3채, huge 4채), 물가 마을에는 보트 창고가 물을 향해 서요. 마을 안 길가에는 가로등이 서고 밤에는 유리가 켜져 주변을 비춰요(마을마다 한 가지 디자인) |

빌드는 5초 안팎이 걸려요.

## 결과 파일 (`out/`)

| 파일 | 크기 | 용도 |
|---|---|---|
| `lake_map_native.png` | 440×450 | 원본 도트(1픽셀 = 도트 1개) |
| `lake_map_1x.png` | 880×900 | 게임용(도트 1개 = 2×2 픽셀) |
| `lake_map_3x.png`, `lake_map_sharp_3x.png` | 6배 | 확인용 |
| `lake_map_lights_1x.png` | 880×900 | 불빛 레이어(밝기 = 알파). 더하기 합성으로 얹어요 |
| `lake_map_rain_preview_1x.png`, `lake_map_night_preview_1x.png` | 880×900 | 어두운 비·밤 미리보기 |
| `lake_map_water_mask_1x.png` | 880×900 | 물 영역(흰색) |
| `cloud_tile_512.png` | 512×512 | 이어 붙여도 끊기지 않는 3단계 구름 그림. 땅엔 그림자, 물엔 비침으로 써요 |
| `cond_<시간>_<날씨>.png`, `cond_grid.png` | 440×450 / 1760×1800 | 시간대(아침·낮·저녁·밤) × 날씨(맑음·흐림·비·안개) 미리보기 |
| `preview.html` | | 움직이는 구름 미리보기 |
| `layer_terrain_native.png` | 440×450 | 건물·나무를 뺀 지형 |
| `layer_objects_atlas.png`, `layer_objects.csv` | 2048×약 150 / 표 | 건물·나무 하나하나의 그림 모음과 표(그리는 순서, 스프라이트, 방향, 위치, 발 위치). 지형 위에 순서대로 그리면 `lake_map_native.png`와 같아요 |

## 움직이는 구름 미리보기

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\serve.ps1
```

브라우저에서 `http://localhost:8765/` 를 여세요. 낮, 어두운 비, 밤을 바꿔 볼 수 있어요. 이 서버는 localhost에서만 동작해요.

## 게임에서 쓰는 방법

1. `lake_map_1x.png`를 배경 스프라이트로 써요. 필터는 Point, 압축은 끄세요.
2. 원래 640×360 구성("코어")이 맵의 (120, 270)에 있어서, 보드 중심은 맵 좌표 (440, 410)이에요. 칸 간격은 23×9예요.
3. **밤이나 어두운 날씨:** 배경을 어둡게 하고 `lake_map_lights_1x.png`를 더하기 합성으로 얹어요.
4. **구름:** `cloud_tile_512.png`를 천천히 흘려요. `water_mask` 밖(땅)은 어둡게, 안(물)은 하늘색 쪽으로 옅게 밝혀요.

## Unity에서 만들기

`src/` 폴더가 그대로 Unity 패키지(`com.dotmapmaker.core`)예요. 같은 `DotMapMaker.cs`를 PowerShell 빌드와 Unity가 함께 쓰고, 두 곳의 결과는 픽셀까지 같아요.

**바로 보기:** 저장소의 `DotMapViewer/`가 Unity 6(6000.6) 프로젝트예요. Unity Hub에서 이 폴더를 열면 패키지(`file:../../src`)가 자동으로 연결돼요. 처음 열 때 스프라이트 팩이 있으면 기본 맵을 하나 만들어요.
- **DotMap → Generator:** 옵션을 골라 맵을 만들어요.
- **Play:** 맵을 오브젝트로 보여 줘요. 단축키는 이렇습니다:
  - **G** 새 맵, **L** 오브젝트/한 장 보기
  - **T** 시간 흐름, **[ ]** 1시간 앞뒤, **W** 날씨, **Y** 효과 켜기/끄기
  - **M** 건물 하나 옮기기 (불빛이 따라와요)
  - **J** 길을 걷는 사람 켜기/끄기 (기본은 꺼짐), **K** 사람 10명 더
- 만든 맵(`Assets/Resources/Maps`, `MapData`, `Layers`)은 생성 결과물이라 git에 넣지 않아요.

다른 Unity 프로젝트에서 쓰려면:

1. Unity 프로젝트의 `Packages/manifest.json`에 추가해요:
   ```json
   "com.dotmapmaker.core": "file:D:/dot_map_maker/src"
   ```
2. 코드에서 만들어요(메인 스레드):
   ```csharp
   var r = DotMapUnity.Generate(new DotMapUnity.Options {
       seed = 42, randomLayout = true, villageSize = "mixed",
       packDir = @"D:\dot_map_maker\packs\lakeside_village_8dir" },
       outDir: null,                      // null이면 파일 없이 메모리로만
       keep: DotMapUnity.ViewerOutputs);  // 메모리에 남길 결과
   Texture2D map = r.textures["lake_map_1x.png"];
   ```
   `outDir`에 폴더를 주면 `tools\build.ps1`과 똑같은 PNG를 써요. 한 장에 2~4초 걸려요.
3. **건물·나무를 오브젝트로:** `keep`에 `DotMapUnity.LayerOutputs`를 넣으면 지형 그림과 오브젝트 층이 함께 나와요. `DotMapLayers.Build`가 지형 스프라이트 하나와 건물·나무마다 GameObject를 하나씩 만들어요. 각 GameObject에는 `DotMapObject`(종류, 스프라이트, 방향, 발 위치)가 붙고, `sortingOrder`는 생성기의 그리는 순서예요. 이렇게 겹쳐 그린 결과는 한 장 그림과 픽셀까지 같아요.
   ```csharp
   var r = DotMapUnity.Generate(options, null, DotMapUnity.LayerOutputs);
   DotMapLayers.Build(transform, r.textures["layer_terrain_native.png"],
       r.textures["layer_objects_atlas.png"], r.texts["layer_objects.csv"]);
   ```
4. **길:** 같은 호출로 길 그림 층(Roads 스프라이트)과 길 데이터(Road Network 아래 선분마다 `DotMapRoad`: 시작점, 끝점, 폭, 다리 여부)도 만들어져요.
5. **실시간 시간·날씨:** 재질을 넘기면 `DotMapAtmosphere`가 붙어요. `timeOfDay`, `timeFlows`, `weather`(맑음·흐림·비·안개)를 바꾸면 화면이 바로 따라 바뀌어요. 생성기의 시간대×날씨 그림과 같은 공식을 셰이더(Built-in 파이프라인)로 계산해요.
   ```csharp
   var r = DotMapUnity.Generate(options, null, DotMapUnity.LayerOutputs);
   var map = DotMapLayers.Build(transform, DotMapUnity.LayersFrom(r), DotMapLayers.AtmosphereMaterial());
   var atm = map.GetComponent<DotMapAtmosphere>(); atm.timeFlows = true; atm.weather = DotMapAtmosphere.Weather.Rain;
   ```
6. **실시간 불빛:** 같은 호출로 `DotMapLights`가 붙어요. 건물이나 나무를 옮기거나 숨기면 창문 불빛과 그 그림자를 Unity가 다시 계산해요(한 번에 약 10ms). 캐릭터 같은 스프라이트에 `DotMapLightOccluder`를 붙이면 그것도 빛을 가려요. 아무것도 옮기지 않으면 생성기가 만든 불빛 지도와 픽셀까지 같아요.
7. **길을 걷는 사람:** 길이 있으면 `DotMapWalkers`가 붙어요. 기본은 꺼져 있고(`count = 0`), 수를 정하면 Play 중에 1×3픽셀 사람들(`size`로 3×6도 가능)이 길과 다리를 따라 걷고, 교차점에서 갈 길을 무작위로 골라요. 끊긴 길 조각은 광장 같은 땅 위로 이어서 건너요(물 위는 안 지나가요). 건물·나무와 발 위치로 앞뒤가 정해지고, 시간·날씨 효과도 함께 받아요. `count`, `speed`로 조절하고, `blockLight`를 켜면 창문 불빛도 가려요. 낮에는 발 아래에 그림자가 따라다니고(`shadows`, `DotMap/Shadow` 셰이더: 아래 땅 ×0.7), 밤·비에는 사라져요. 밤에는 등불을 들고 다녀요(`lanterns`): 손에 밝은 픽셀 하나와 발밑을 세 단계로 밝히는 빛(`DotMap/Lantern`, `DotMap/Glow` 셰이더)이 창문 불빛과 함께 켜져요.
8. 플레이어 빌드에서는 스프라이트 팩이 실제 폴더여야 해요. `DotMap/Atmosphere` 셰이더가 빌드에 포함되도록 Always Included Shaders에 넣어 주세요. 데스크톱이라면 `StreamingAssets`에 두고 `Application.streamingAssetsPath`로 가리키면 돼요. Android와 WebGL의 StreamingAssets는 일반 폴더가 아니라서 아직 지원하지 않아요.

## 폴더

| 경로 | 내용 |
|---|---|
| `src/DotMapMaker.cs` | 생성기 전체(C# 5). 그림 읽기·쓰기는 어댑터에 맡겨요 |
| `src/Unity/` | Unity 어댑터(`DotMapImagesUnity`)와 실행 API(`DotMapUnity`) |
| `src/package.json`, `src/DotMapMaker.asmdef` | `src/`를 Unity 패키지로 만들어요 |
| `tools/DotMapImagesDrawing.cs` | PowerShell 빌드용 어댑터(System.Drawing) |
| `DotMapViewer/` | Unity 프로젝트: 맵 뷰어, Generator 창, 실시간 시간·날씨 |
| `tools/build.ps1` | 빌드 스크립트 |
| `tools/serve.ps1` | 미리보기 서버 |
| `preview/preview.html` | 움직이는 구름 미리보기 원본(빌드 때 `out/`으로 복사) |
| `docs/terrain_rules.md` | 지형 그리기 규칙 |
| `packs/`, `reference/` | 로컬 그림 자료(저장소 제외) |
| `CLAUDE.md` | Claude Code 세션용 안내 |

## 라이선스

코드와 문서는 [MIT](LICENSE)예요. `packs/`와 `reference/`에 넣는 그림은 각자의 라이선스를 따르고, 이 저장소에는 들어 있지 않아요.



