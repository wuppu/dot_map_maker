using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Shows the dot_map_maker outputs in Assets/Resources/Maps pixel-perfect.
// Play mode: Left/Right (or A/D, Space) switch maps, mouse wheel or +/- zoom, drag to pan, F to fit, P to pause clouds, H to hide help.
// Input goes through OnGUI events so it works with either input backend.
[ExecuteAlways]
[RequireComponent(typeof(SpriteRenderer))]
public class MapViewer : MonoBehaviour
{
    static readonly string[] First = { "lake_map_1x", "lake_map_night_preview_1x", "lake_map_rain_preview_1x" };
    static readonly string[] Times = { "morning", "day", "dusk", "night" };
    static readonly string[] Weathers = { "sunny", "cloudy", "rain", "mist" };
    static readonly int[] Zooms = { 1, 2, 3, 4, 6, 8 };   // screen pixels per native map pixel

    public int index;
    int zoomIndex = -1;          // -1 = fit to screen
    Vector2 pan;
    bool showHelp = true;
    SpriteRenderer sr;
    readonly List<Sprite> maps = new List<Sprite>();

    // ---- moving clouds (same rules as dot_map_maker's preview.html) ----
    // The game moves the clouds, so the maker only exports data: a cloud tile and a water mask. Land gets stepped cloud
    // shadows, water gets a faint stepped sky reflection. Only the three base maps animate; the cond_* shots already have
    // a cloud snapshot baked in.
    int NW = 440, NH = 450;   // map size in native px (= world units), taken from the loaded maps
    const int T = 256;
    static readonly Color32 Sky = new Color32(138, 150, 168, 255);
    struct Mode { public float[] sh, rf; }
    static readonly Dictionary<string, Mode> Modes = new Dictionary<string, Mode>
    {
        { "lake_map_1x",               new Mode { sh = new[] { 1f, 0.88f, 0.76f }, rf = new[] { 0f, 0.16f, 0.30f } } },
        { "lake_map_rain_preview_1x",  new Mode { sh = new[] { 1f, 0.92f, 0.84f }, rf = new[] { 0f, 0.10f, 0.18f } } },
        { "lake_map_night_preview_1x", new Mode { sh = new[] { 1f, 0.96f, 0.92f }, rf = new[] { 0f, 0.06f, 0.10f } } },
    };
    public bool cloudsMoving = true;
    float cloudTime;
    [System.NonSerialized] public bool forceAnimate;   // batch checks: animate outside Play mode

    // batch check: the cloud frame of map `i` at time `t`
    public Texture2D CloudFrame(int i, float t) { forceAnimate = true; index = i; cloudTime = t; Show(); return animating ? outTex : null; }
    bool[] water; byte[] cloud;              // top-down, native resolution
    Color32[] basePx, outPx; Texture2D outTex; Sprite outSprite; Mode mode; bool animating;

    // ---- generate in Play mode (G): runs the generator package in memory, no files ----
    [Tooltip("G 키로 Play 중에 새 맵을 만들 때 쓰는 설정 (seed는 매번 무작위)")]
    public DotMapUnity.Options runtimeOptions = new DotMapUnity.Options
    {
        randomLayout = true, villageSize = "mixed", packDir = "",   // empty: DotMapPaths.PackDir
    };
    bool generated;                          // showing in-memory results instead of Assets/Resources
    readonly List<Object> generatedObjects = new List<Object>();
    string genStatus = "";

    void OnEnable() { Load(); }

    public void Load()
    {
        FreeGenerated();
        var all = new Dictionary<string, Sprite>();
        foreach (var s in Resources.LoadAll<Sprite>("Maps")) all[s.name] = s;
        Arrange(all);
        LoadCloudData(Resources.Load<Texture2D>("MapData/lake_map_water_mask_1x"), Resources.Load<Texture2D>("MapData/cloud_tile_512"));
        Show();
    }

    void Arrange(Dictionary<string, Sprite> all)
    {
        maps.Clear();
        foreach (var n in First) if (all.TryGetValue(n, out var s)) maps.Add(s);
        foreach (var t in Times) foreach (var w in Weathers) if (all.TryGetValue("cond_" + t + "_" + w, out var s)) maps.Add(s);
        foreach (var s in all.Values.OrderBy(s => s.name)) if (!maps.Contains(s)) maps.Add(s);
        sr = GetComponent<SpriteRenderer>();
        // the map's size in units (any canvas size the generator was given)
        if (maps.Count > 0) { var m = maps[0]; NW = Mathf.RoundToInt(m.rect.width / m.pixelsPerUnit); NH = Mathf.RoundToInt(m.rect.height / m.pixelsPerUnit); }
    }

    // show maps made in memory (DotMapUnity.Generate with keep = DotMapUnity.ViewerOutputs)
    public void UseGenerated(Dictionary<string, Texture2D> tex)
    {
        FreeGenerated();
        var all = new Dictionary<string, Sprite>();
        foreach (var kv in tex)
        {
            string name = System.IO.Path.GetFileNameWithoutExtension(kv.Key);
            if (!(name.StartsWith("lake_map_") && name.EndsWith("_1x") || name.StartsWith("cond_"))) continue;
            if (name == "lake_map_lights_1x" || name == "lake_map_water_mask_1x") continue;
            var t = kv.Value; float ppu = name.EndsWith("_1x") ? 2f : 1f;   // 1x maps are drawn in 2x2 blocks, condition shots are native: same size in units
            var s = Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(0.5f, 0.5f), ppu, 0, SpriteMeshType.FullRect);
            s.name = name; all[name] = s; generatedObjects.Add(s);
        }
        foreach (var t in tex.Values) generatedObjects.Add(t);
        Arrange(all);
        tex.TryGetValue("lake_map_water_mask_1x.png", out var m); tex.TryGetValue("cloud_tile_512.png", out var c);
        LoadCloudData(m, c);
        generated = true;
        Show();
    }

    void FreeGenerated()
    {
        foreach (var o in generatedObjects) if (o != null) { if (Application.isPlaying) Destroy(o); else DestroyImmediate(o); }
        generatedObjects.Clear(); generated = false;
    }

    void GenerateNow()
    {
        runtimeOptions.seed = Random.Range(1, 100000);
        if (string.IsNullOrEmpty(runtimeOptions.packDir)) runtimeOptions.packDir = DotMapPaths.PackDir;
        try
        {
            var r = DotMapUnity.Generate(runtimeOptions, null, DotMapUnity.ViewerOutputs);
            var layers = DotMapUnity.LayersFrom(r);
            // layer-only textures go to the objects view; the rest (flat maps, cloud data) to the flat viewer
            var layerTex = new List<Texture2D>();
            foreach (var n in new List<string>(r.textures.Keys)) if (n.StartsWith("layer_")) { layerTex.Add(r.textures[n]); r.textures.Remove(n); }
            int keep = index; UseGenerated(r.textures); index = keep;   // frees the previous generated textures first
            generatedObjects.AddRange(layerTex);
            var ov = ObjectsView();
            if (ov != null && layers.terrain != null && layers.atlas != null) ov.Use(layers);
            Show();
            genStatus = "Play 중 생성: seed " + runtimeOptions.seed + " (" + r.seconds.ToString("0.0") + "초)";
        }
        catch (System.Exception ex) { genStatus = "생성 실패: " + ex.Message; Debug.LogException(ex); }
    }

    void LoadCloudData(Texture2D m, Texture2D c)
    {
        water = null; cloud = null;
        if (m == null || c == null || !m.isReadable || !c.isReadable) return;
        water = new bool[NW * NH]; var mp = m.GetPixels32(); int mw = m.width, mh = m.height;
        for (int y = 0; y < NH; y++) for (int x = 0; x < NW; x++)
            water[y * NW + x] = mp[(mh - 1 - y * mh / NH) * mw + x * mw / NW].r > 128;
        cloud = new byte[T * T]; var cp = c.GetPixels32(); int cw = c.width, ch = c.height;
        for (int y = 0; y < T; y++) for (int x = 0; x < T; x++)
            cloud[y * T + x] = cp[(ch - 1 - y * ch / T) * cw + x * cw / T].r;
    }

    // ---- objects mode: the day map as terrain + one GameObject per building and tree (MapObjectsView) ----
    [Tooltip("낮 지도를 건물·나무 오브젝트로 보여 줘요 (Play 중 L 키로 전환)")]
    public bool objectsMode = true;
    MapObjectsView objectsView;
    SpriteRenderer overlaySr;   // clouds drawn over the objects (alpha), when the map is shown as objects
    bool overlay;

    public void Refresh() { if (maps.Count > 0) Show(); }

    // demo for live lights: shift one building a little; DotMapLights notices and recomputes the light map
    string moveStatus = "";
    void MoveRandomBuilding()
    {
        var ov = ObjectsView(); if (ov == null) return;
        var bs = new List<DotMapObject>();
        foreach (var o in ov.GetComponentsInChildren<DotMapObject>()) if (o.kind == "building") bs.Add(o);
        if (bs.Count == 0) return;
        var pick = bs[Random.Range(0, bs.Count)];
        var d = new Vector3(Random.value < 0.5f ? -12 : 12, Random.value < 0.5f ? -6 : 6, 0);
        pick.transform.localPosition += d;
        moveStatus = pick.name + " 를 (" + d.x + ", " + d.y + ") 옮겼어요";
    }
    DotMapAtmosphere Atm() { var ov = ObjectsView(); return ov != null ? ov.Atmosphere : null; }
    DotMapWalkers Walkers() { var a = Atm(); return a != null ? a.GetComponent<DotMapWalkers>() : null; }

    MapObjectsView ObjectsView()
    {
        if (objectsView == null) objectsView = FindAnyObjectByType<MapObjectsView>(FindObjectsInactive.Include);
        return objectsView;
    }

    SpriteRenderer OverlayRenderer()
    {
        if (overlaySr != null) return overlaySr;
        var go = new GameObject("Cloud Overlay") { hideFlags = HideFlags.DontSave };
        go.transform.SetParent(transform, false);
        overlaySr = go.AddComponent<SpriteRenderer>(); overlaySr.sortingOrder = 32767;
        return overlaySr;
    }

    void Show()
    {
        if (maps.Count == 0) { sr.sprite = null; return; }
        index = (index % maps.Count + maps.Count) % maps.Count;
        var s = maps[index];
        sr.sprite = s;
        var ov = ObjectsView();
        overlay = objectsMode && ov != null && ov.ObjectCount > 0 && s.name == "lake_map_1x";   // objects exist for the day map only
        if (ov != null) ov.SetVisible(overlay);
        sr.enabled = !overlay;
        if (overlaySr != null) overlaySr.enabled = false;
        if (water == null && !generated) LoadCloudData(Resources.Load<Texture2D>("MapData/lake_map_water_mask_1x"), Resources.Load<Texture2D>("MapData/cloud_tile_512"));
        // objects mode: DotMapAtmosphere draws clouds, time and weather in the shader, no CPU frame needed
        animating = !overlay && (Application.isPlaying || forceAnimate) && water != null && Modes.TryGetValue(s.name, out mode) && s.texture.isReadable;
        if (!animating) return;
        // native copy of the base map, top-down
        var tex = s.texture; var src = tex.GetPixels32(); int tw = tex.width, th = tex.height;
        basePx = new Color32[NW * NH];
        for (int y = 0; y < NH; y++) for (int x = 0; x < NW; x++)
            basePx[y * NW + x] = src[(th - 1 - y * th / NH) * tw + x * tw / NW];
        if (outTex == null || outTex.width != NW || outTex.height != NH)
        {
            outTex = new Texture2D(NW, NH, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            outSprite = Sprite.Create(outTex, new Rect(0, 0, NW, NH), new Vector2(0.5f, 0.5f), 1f, 0, SpriteMeshType.FullRect);
            outPx = new Color32[NW * NH];
        }
        DrawClouds();
        if (overlay) { var o = OverlayRenderer(); o.sprite = outSprite; o.enabled = true; }
        else sr.sprite = outSprite;
    }

    bool wasPlaying;
    void Update()
    {
        // Enter Play Mode Options can skip the domain and scene reload, so OnEnable does not run again on Play:
        // pick up the switch between edit and play mode here.
        if (Application.isPlaying != wasPlaying)
        {
            wasPlaying = Application.isPlaying;
            if (maps.Count == 0 || (!Application.isPlaying && generated))
            {
                Load();   // leaving Play: back to the imported maps
                var ov = ObjectsView(); if (ov != null) ov.Rebuild();
            }
            else Show();
        }
        if (!animating) return;
        if (cloudsMoving) cloudTime += Time.deltaTime;
        DrawClouds();
    }

    void DrawClouds()
    {
        int sx = Mathf.FloorToInt(cloudTime * 7f), sy = Mathf.FloorToInt(cloudTime * 2.5f);   // wind: drift right and slightly down
        for (int y = 0; y < NH; y++)
        {
            int row = (NH - 1 - y) * NW;   // texture rows are bottom-up
            for (int x = 0; x < NW; x++)
            {
                int i = y * NW + x; var b = basePx[i]; float r = b.r, g = b.g, bl = b.b;
                if (overlay)
                {
                    // same steps as below, as a see-through layer over terrain and objects:
                    // land: black at (1 - k) = multiply by k; water: sky colour at k = blend toward the sky by k
                    if (water[i])
                    {
                        int cx = Mod(x - sx + 97, T), cy = Mod(-y + sy + 41, T); byte lv = cloud[cy * T + cx];
                        float k = lv > 200 ? mode.rf[2] : lv > 64 ? mode.rf[1] : 0f;
                        outPx[row + x] = new Color32(Sky.r, Sky.g, Sky.b, (byte)Mathf.RoundToInt(k * 255));
                    }
                    else
                    {
                        int cx = Mod(x - sx, T), cy = Mod(y - sy, T); byte lv = cloud[cy * T + cx];
                        float k = lv > 200 ? mode.sh[2] : lv > 64 ? mode.sh[1] : 1f;
                        outPx[row + x] = new Color32(0, 0, 0, (byte)Mathf.RoundToInt((1 - k) * 255));
                    }
                    continue;
                }
                if (water[i])
                {
                    // reflection: sampled away from the shadow so the two don't line up
                    int cx = Mod(x - sx + 97, T), cy = Mod(-y + sy + 41, T); byte lv = cloud[cy * T + cx];
                    float k = lv > 200 ? mode.rf[2] : lv > 64 ? mode.rf[1] : 0f;
                    r += (Sky.r - r) * k; g += (Sky.g - g) * k; bl += (Sky.b - bl) * k;
                }
                else
                {
                    int cx = Mod(x - sx, T), cy = Mod(y - sy, T); byte lv = cloud[cy * T + cx];
                    float k = lv > 200 ? mode.sh[2] : lv > 64 ? mode.sh[1] : 1f;
                    r *= k; g *= k; bl *= k;
                }
                outPx[row + x] = new Color32((byte)r, (byte)g, (byte)bl, 255);
            }
        }
        outTex.SetPixels32(outPx); outTex.Apply(false);
    }

    static int Mod(int a, int m) { int r = a % m; return r < 0 ? r + m : r; }

    int FitZoom()
    {
        int best = Zooms[0];
        foreach (var z in Zooms) if (NW * z <= Screen.width && NH * z <= Screen.height) best = z;
        return best;
    }

    int Zoom => zoomIndex < 0 ? FitZoom() : Zooms[zoomIndex];

    void LateUpdate()
    {
        var cam = Camera.main; if (cam == null) return;
        int z = Zoom;
        cam.orthographic = true;
        cam.orthographicSize = Screen.height / (2f * z);
        // snap so every map pixel lands on whole screen pixels
        float px = 1f / z;
        cam.transform.position = new Vector3(Mathf.Round(pan.x / px) * px, Mathf.Round(pan.y / px) * px, -10f);
    }

    void StepZoom(int dir)
    {
        int cur = System.Array.IndexOf(Zooms, Zoom);
        zoomIndex = Mathf.Clamp(cur + dir, 0, Zooms.Length - 1);
    }

    void OnGUI()
    {
        if (!Application.isPlaying) return;
        var e = Event.current;
        if (e.type == EventType.KeyDown)
        {
            switch (e.keyCode)
            {
                case KeyCode.RightArrow: case KeyCode.D: case KeyCode.Space: index++; Show(); e.Use(); break;
                case KeyCode.LeftArrow: case KeyCode.A: index--; Show(); e.Use(); break;
                case KeyCode.Equals: case KeyCode.KeypadPlus: StepZoom(1); e.Use(); break;
                case KeyCode.Minus: case KeyCode.KeypadMinus: StepZoom(-1); e.Use(); break;
                case KeyCode.F: zoomIndex = -1; pan = Vector2.zero; e.Use(); break;
                case KeyCode.H: showHelp = !showHelp; e.Use(); break;
                case KeyCode.P: cloudsMoving = !cloudsMoving; e.Use(); break;
                case KeyCode.G: GenerateNow(); e.Use(); break;
                case KeyCode.L: objectsMode = !objectsMode; Show(); e.Use(); break;
                // live time and weather (objects mode)
                case KeyCode.T: if (Atm() != null) Atm().timeFlows = !Atm().timeFlows; e.Use(); break;
                case KeyCode.LeftBracket: if (Atm() != null) Atm().timeOfDay = Mathf.Repeat(Atm().timeOfDay - 1f, 24f); e.Use(); break;
                case KeyCode.RightBracket: if (Atm() != null) Atm().timeOfDay = Mathf.Repeat(Atm().timeOfDay + 1f, 24f); e.Use(); break;
                case KeyCode.W: if (Atm() != null) Atm().weather = (DotMapAtmosphere.Weather)(((int)Atm().weather + 1) % 4); e.Use(); break;
                case KeyCode.Y: if (Atm() != null) Atm().effectsOn = !Atm().effectsOn; e.Use(); break;
                case KeyCode.M: MoveRandomBuilding(); e.Use(); break;
                case KeyCode.J: { var wk = Walkers(); if (wk != null) wk.count = wk.count > 0 ? 0 : 14; e.Use(); break; }
                case KeyCode.K: { var wk = Walkers(); if (wk != null) wk.count = Mathf.Min(200, wk.count + 10); e.Use(); break; }
            }
        }
        else if (e.type == EventType.ScrollWheel) { StepZoom(e.delta.y < 0 ? 1 : -1); e.Use(); }
        else if (e.type == EventType.MouseDrag && e.button == 0) { int z = Zoom; pan.x -= e.delta.x / z; pan.y += e.delta.y / z; e.Use(); }

        string name = maps.Count > 0 ? maps[index].name : "(Assets/Resources/Maps 가 비어 있어요)";
        string text = (index + 1) + " / " + maps.Count + "   " + name + "   x" + Zoom;
        if (overlay)
        {
            var ov = ObjectsView(); var a = Atm();
            text += "\n오브젝트로 보는 중: 지형 + 길 + 건물·나무 " + (ov != null ? ov.ObjectCount : 0) + "개, 길 선분 " + (ov != null ? ov.RoadCount : 0) + "개";
            if (a != null)
            {
                int hh = (int)a.timeOfDay, mm = (int)((a.timeOfDay - hh) * 60);
                text += "\n" + hh.ToString("00") + ":" + mm.ToString("00") + " " + DotMapAtmosphere.TimeName(a.timeOfDay) + " · " + DotMapAtmosphere.WeatherName(a.weather)
                     + (a.timeFlows ? "   (시간 흐름)" : "   (시간 멈춤)") + (a.effectsOn ? "" : "   [효과 끔]");
                var lt = a.GetComponent<DotMapLights>();
                if (lt != null) text += "\n불빛: 실시간 계산, 광원 " + lt.SourceCount + "개, " + lt.Recomputes + "번 계산 (마지막 " + lt.LastMs.ToString("0") + "ms)";
                var wkr = a.GetComponent<DotMapWalkers>();
                if (wkr != null) text += "\n사람 " + wkr.WalkerCount + "명이 길(교차점 " + wkr.NodeCount + "개, 구간 " + wkr.EdgeCount + "개)을 걷는 중";
                if (!string.IsNullOrEmpty(moveStatus)) text += "\n" + moveStatus;
            }
        }
        else
        {
            text += animating ? (cloudsMoving ? "   구름 움직임" : "   구름 멈춤") : (water == null ? "   (구름 데이터 없음)" : "   (구름 고정 장면)");
            if (maps.Count > 0 && maps[index].name == "lake_map_1x") text += "\n한 장 그림으로 보는 중";
        }
        if (!string.IsNullOrEmpty(genStatus)) text += "\n" + genStatus;
        if (showHelp)
        {
            text += "\n←/→ 맵 바꾸기   휠 · +/- 확대   드래그 이동   F 맞춤   G 새 맵 만들기   L 오브젝트/한 장   H 도움말 숨기기";
            text += overlay ? "\nT 시간 흐름/멈춤   [ ] 1시간 앞뒤   W 날씨 바꾸기   Y 시간·날씨 효과 켜기/끄기   M 건물 하나 옮기기 (불빛이 따라와요)\nJ 사람 켜기/끄기   K 사람 10명 더" : "\nP 구름 멈춤/재생";
        }
        var style = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 14, padding = new RectOffset(10, 10, 6, 6) };
        style.normal.textColor = Color.white;
        var size = style.CalcSize(new GUIContent(text));
        GUI.Box(new Rect(8, 8, size.x, size.y), text, style);
    }
}
