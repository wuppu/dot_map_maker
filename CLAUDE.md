# CLAUDE.md: Dot Map Maker

Procedural generator for top-down oblique pixel-art background maps. One generator file runs in two hosts: the Windows PowerShell build (PNG files) and Unity (as the local package `com.dotmapmaker.core` = the `src/` folder; Editor or a player). First user: the Unity tile puzzle "초월" in a separate repo. Talk to the user in Korean.

## Two hosts, one core

- `src/DotMapMaker.cs` is the whole generator and touches no image library. Pictures go through `DotMapMaker.Images` (`IImages`: `Load` / `Save` ARGB ints, top row first; `Save` creates the folder).
  - PowerShell: `tools/DotMapImagesDrawing.cs` (System.Drawing). `build.ps1` compiles both files and sets `Images`.
  - Unity: `src/Unity/DotMapImagesUnity.cs` (Texture2D, main thread) and `src/Unity/DotMapUnity.cs` (`Options`, `Generate(options, outDir or null, keep)`; null `outDir` keeps results in memory). Unity-only files may use modern C#; `DotMapMaker.cs` stays C# 5.
  - `src/package.json` + `src/DotMapMaker.asmdef` make `src/` a Unity package. Unity writes `.meta` files next to them; keep those in git.
- **`DotMapViewer/`** is the Unity project in this repo (Unity 6000.6.11f1, Built-in pipeline, Gamma). It uses the package as `file:../../src` and finds the repo through `DotMapPaths` (no absolute paths). Generated maps under `Assets/Resources/{Maps,MapData,Layers}` and Unity's own folders (Library, Temp, Logs, UserSettings, *.csproj) are gitignored. On first open with no maps, `DotMapSetup` runs `DotMapGeneratorWindow.GenerateDefault()`.
  - Windows graphics API is fixed to Direct3D 11 (ProjectSettings): on D3D12 the 22k object sprites of a 2x map took about 4.4 GB of GPU memory (D3D11: about 80 MB) and a regenerate crashed the Editor (device removed). `DotMapImagesUnity.Save` encodes PNGs on the CPU (`EncodeArrayToPNG`), making a Texture2D only for kept outputs.
  - The open Editor only reloads changed scripts when its window has focus. Batch checks: run a copy of the project with `-batchmode -executeMethod`, not the project an open Editor holds.
- **Both hosts must give identical pixels.** Rules that keep it so:
  - `Build` starts with `ResetState()`: Build may run many times in one process. Every new per-build static field goes into that list (it also restores `Trees` / `Roof`, which `Build` desaturates in place).
  - Never use `List.Sort` (unstable; .NET Framework and Mono order ties differently). Use `SortNetFx`, a step-by-step copy of the legacy .NET quicksort the PowerShell host runs.
  - Never let a result depend on `HashSet` / `Dictionary` enumeration order with ties; keep an ordered list (`spriteColOrder`).
  - Never call Math.Round, Sin, Cos, Atan2, Exp or Pow in the core: use `NetRound` (a step-by-step copy of .NET Framework's Math.Round, which rounds 0.5000000000000001 to 0 where Mono gives 1) and `DSin` / `DCos` / `DAtan2` / `DExp` / `DPow` (only + - * / Floor Sqrt). A last-bit difference on an (int) cast or a threshold changed one house at 1760×1800.
  - After a change, check: PowerShell output unchanged where intended, and the Unity output equals the PowerShell output (`DotMapUnity.Generate` into a folder, then compare PNG pixels).
- **Object layers** (`SaveLayers`, right after the sharp map, before `FocusBlur`): `layer_terrain_native.png` (objects filled from nearby ground), `layer_objects_atlas.png` and `layer_objects.csv` (one row per building/tree: draw order, sprite, angle, box, foot, atlas box).
  - `Stamp` registers each object (`objInfos`) and tags its pixels in `objId`; a clump's outline ring takes the id of the object it outlines. Roads, bridges and the manor court stay terrain (walkable ground).
  - Roads: `layer_roads_native.png` (path pixels, their worn edge `roadEdge`, bridge decks drawn while `roadPut`; not where an object covers them) and `layer_roads.csv` (every road/bridge segment, centre line and width in native px). Terrain fills road pixels from nearby land too.
  - `layer_terrain_sunless_native.png` / `layer_roads_sunless_native.png`: the same without daylight drop shadows (for live night/rain/lamps).
  - Terrain + roads + objects drawn by order must recompose `lake_map_native.png` exactly (holds without `-Focus`). Unity side: `DotMapLayers.Build(parent, Layers, material)` makes Terrain, Roads, one GameObject per object (`DotMapObject`; `sortingOrder` = 2 × foot row + 2, draw order inside a row by z = -order × 1e-5, because sortingOrder stops at 32767 and a 2x map has 22k+ objects), a Road Network of `DotMapRoad` data objects, and a `DotMapAtmosphere`.
- **Walkers (Unity):** off by default (`count = 0`). `DotMapWalkers` builds a graph from the `DotMapRoad` segments (split at T-junctions, ends within 3 px merged) and joins leftover pieces straight over land (`maxLink`, never over water) — usually across the plaza. 1×3 px figures (or 3×6, `size`) walk it in Play mode on whole pixels, each with a live drop shadow (`DotMap/Shadow`: multiplies what is under it by 0.7, a 1 px row centred under the feet, hidden when `_DM_Light.y` says no sun). At dusk/night each carries a lantern: one `DotMap/Lantern` pixel at hand height (lit when `_DM_Light.x` > 0.3, like windows) and a 9×5 stepped `DotMap/Glow` pool (`Blend DstColor One`, strength `_DM_Light.x`). Objects use `sortingOrder = 2 * row + 2`, so a walker takes `2 * row + 3` of the last object whose foot is above it.
- **Live time and weather (Unity):** `DotMapAtmosphere` (time of day, flow, weather with blending) drives the `DotMap/Atmosphere` shader (Built-in pipeline). The shader repeats `SaveConditions` per map pixel. Its numbers are copies of `SaveConditions`: change both together.

## Build and check

- Build: `powershell -NoProfile -ExecutionPolicy Bypass -File tools\build.ps1` (about 5 s). Output goes to `out/`, which is gitignored.
- Each build must run in a **new PowerShell process**. `Add-Type` can't reload a changed `DotMapMaker` type in the same session, so always call `build.ps1` through `powershell -File`.
- Look at results by opening `out/lake_map_3x.png`, or crop and zoom with System.Drawing (nearest neighbour). The animated preview runs via `tools\serve.ps1`, then open `http://localhost:8765/`.
- The local art isn't in git:
  - `packs/lakeside_village_8dir/` is the sprite pack (format in `packs/README.md`).
  - `reference/game_background.png` is needed only for `-Tone`.
  - If either is missing, ask the user for it. Don't invent assets.

## Code facts (src/DotMapMaker.cs)

- C# 5 only: compiled by Windows PowerShell 5.1 `Add-Type` (together with `tools/DotMapImagesDrawing.cs`). No string interpolation `$""`, no `out var`, no tuples, no expression-bodied members with statements.
- **Coordinates:** layout is written in "core" coordinates (the original 640×360 design). The world canvas is `MapW`×`MapH` (default 880×900, `-MapSize`, `DotMapUnity.Options.mapWidth/mapHeight`) with the core centred at `OX=(MapW-640)/2, OY=(MapH-360)/2` (120, 270 by default). `GenLayout` places lakes and villages over the whole canvas (`cx0..cx1`, `cy0..cy1`) and scales their counts and tries by the area; every formula reduces to the original numbers at the default size. Use `downsampled`, not the width, to tell the native stage.
  - Terrain loops convert with `X = x - OX`.
  - `Stamp`, `Put` and `WaterAt` add the offset themselves.
  - Board centre: core (320,140), world (440,410). Tile step: 23×9.
- **Pipeline (`Build`):**
  1. kinds (water / plaza / path / clearing), then `RemoveSpecks` (no dot-like islands, puddles or thin land slivers; see `MinIslandArea` / `MinPondArea` / `MinLandWidth`)
  2. distance to water
  3. terrain paint
  4. bank faces
  5. `Quantize` (fixed terrain palette)
  6. `Downsample` (2×2 → native 440×450; W/H halve here)
  7. `BlendEdges` / `PathEdges`
  8. objects: y-sorted `Stamp` of buildings and trees, with shadows and per-object flat reflections
  9. `OutlineClusters` (outer outline only)
  10. `InnerShade` (forest depth darkening)
  11. `ToneMatch` (optional)
  12. `ReducePalette` (terrain 14 / trees 28 / buildings 8)
  13. Save
  14. `FocusBlur` (optional)
  15. `SaveLights`
  16. `SaveCloudData`
  17. `SaveConditions` (time × weather shots: grade, cloud-shadow snapshot, lights from `lightI`, rain streaks, stepped mist)
- After `Downsample`, every array is native resolution. Pixel indices are `y * W + x` with the current `W`.
- **Masks:** `stamped` (any object pixel), `treeMask`, `bldCols` (building colours), `spriteCols` (object colours), `sunShadow` (ground darkened by a daylight drop shadow).
  - `SunlessGround()` (cached in `sunless` by `SaveLights`) lifts those shadows. Night/rain previews, night and rain condition shots, and every window-lit pixel start from it, so a lamp never shows the sun's shadow.
  - The palette reduction uses these to keep buildings, trees and terrain in separate colour sets.
  - Any new colour you create for objects must be added to `spriteCols`, or it gets reduced as terrain.
- **Window lights:** window/door pixels are the pack colour `#302E29`.
  - Front lights are cones in the building's facing direction.
  - Side and back lights come from building rectangles (`bRects`).
  - `OccludedIn()` marches from the source to each lit pixel; a tree or another building in between blocks the light (shadow behind objects, the blocker itself stays lit).
  - A window pixel covered by an object drawn later (`objId` != the window's owner) gives no light: `LightEmitters(false)` drops it for the bake; the export keeps it (`true`) and `DotMapLights` drops it while something covers it (top-object grid from the atlas alpha).
  - The bake is split into pure parts shared with live lights: `LightEmitters()` (front windows + hidden-wall windows, each with its owner object), `LightOccluders()` (1 tree / 2 building pixel) and `ComputeLightMap(w, h, emitters, occ)`. `SaveLights` = `ComputeLightMap(W, H, LightEmitters(), LightOccluders())`.
  - Live lights export (`SaveLayers`): `layer_lights.csv` (sources relative to the owner's foot, plus absolute), `layer_objects_occ.png` (atlas layout, red = tree, green = building) and `layer_terrain_occ.png`. Unity `DotMapLights` rebuilds the occluder grid from the objects' current positions (+ any `DotMapLightOccluder` sprite) and reruns `ComputeLightMap` when something moves; untouched, it equals the baked light map exactly.
- **Layout:** `-RandomLayout` → `GenLayout(Random)` replaces the hand-made lakes, river, paths, bridges and buildings (`genB`) and moves the manor (`manorX/manorY`, core coords). The plaza is optional (`Plaza`, `-NoPlaza`): `PlazaD` returns 99 when off, the manor may take the middle and roads start at the manor gate. `NoiseSalt` (= seed×1013 in random mode) changes every noise field. `VillageSize` (`-VillageSize`) sets each village's (building clump's) own size (small / medium / large / xlarge / xxlarge): one value for all, `mixed` (random per village), or a list like `large,small,small` (one per village, list length = village count). Size picks houses, spread and a half-gap (two villages keep apart by the sum). Villages are placed big-first; a big one with no room steps down a size if a smaller one waits. Non-medium villages also stay on the canvas, keep off the manor grounds, and drop houses that stand on a road (`genBsz`). `medium` keeps the original numbers and RNG calls (every new check is skipped for size 1). After the roads exist, every generated house turns to the nearest water within `WaterFaceDist` (30 px, growing-ring search), else the nearest road point within 45 px, else its village centre, snapped by `FacingAngle` to the 8 pack angles (0 = toward the camera, 90 = right); window lights follow that angle. The random gallery images were regenerated after this facing rule.
  - **Roads and bridges (random layout):** each place joins the network from one of the three nearest network points with one bend; 3×10 candidate roads are priced by `RoadCost` (length + water: a clean crossing with water on both sides is cheap, crossing over the bend, longer than 80 px, grazing a shore or a hopeless lake costs a lot) and the cheapest wins. A bend in the water or within 10 px of a crossing (`BendWet`) costs more than any straight road and makes the road hopeless: bridges never bend. A place whose best road still meets water wider than `MaxBridge` (140 px) or bends in the water first gets a wider search (every start, 40 bends each, its own `Random` so other maps keep their roads), then no road. A village centre in water moves its road end to the nearest dry ground. If none of the 200 manor tries is dry, the manor searches outward from the middle (it used to stay at its old spot, even in a lake). Every crossing run becomes one bridge (`WaterRuns`, 8 px past each shore). `FitBridgesToLand` (before drawing) walks any bridge end left over water by `RemoveSpecks`/shore noise out to land, except joints where two bridge pieces meet. `DrawBridge` widens the deck along (0.55,-0.85) unless the bridge runs nearly that way, then across it. The hand-made layout's bridges already end on land, so the default map is unchanged. The default (no switch, seed 7) must keep producing the hand-made map; the README gallery images in `docs/images/` come from seed 7 and random seeds 101/202/303/404.
- Tunables are public statics: `MaxClump`, `InnerShadeMax`, `LightLen`, `LightSpread`, `ToneStrength`, `ToneChroma`, `TiltBand`, `PaletteRule`, `Focus`, `StaticClouds`.

## Art rules (read docs/terrain_rules.md before changing visuals)

- One pixel size.
- No blur, alpha blending or dithering noise on the map. The optional `-Focus` is the only blur.
- Remove orphan pixels and use stepped light intensities.
- Water is one flat colour; only reflections change it.
- Objects (buildings and trees only) stand on land only.
- Outline the outside of object clumps, never inside them.
- Light comes from the upper left.
- Don't copy reference artwork: match the style and rules, compose originally.

## Editing gotchas

- Files use CRLF. Multi-line `String.Replace` in PowerShell silently fails on line-ending mismatch, so prefer the Edit tool or single-line replacements, and grep afterwards to confirm.
- If you call `Build` directly, set `DotMapMaker.Images` and `PackDir` first (see `build.ps1` or `DotMapUnity.Generate`).
- Commit messages: Korean, short summary line.



