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
    static readonly string[] Weathers = { "sunny", "cloudy", "rain", "mist", "snow" };
    static readonly int[] Zooms = { 1, 2, 3, 4, 5, 6, 8, 10, 12 };   // screen pixels per native map pixel (12: a small map still fills a 4K screen or a tall phone)

    public int index;
    int zoomIndex = -1;          // -1 = fit to screen
    Vector2 pan;
    Vector2 moveFrom, moveTo; float moveStart, moveDur;
    /// <summary>Glide the camera to this world point (the status window's places); a drag stops it. It stays inside the
    /// map's edges like any pan.</summary>
    public void MoveTo(Vector2 world, float seconds = 0.8f) { moveFrom = pan; moveTo = world; moveStart = Time.realtimeSinceStartup; moveDur = Mathf.Max(0.01f, seconds); }
    bool showHelp = false;   // developer text (status and keys): hidden by default, H shows it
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
    // the moving-cloud frame is made here (not an asset): freed when the map size changes and when the viewer goes
    void FreeCloudFrame()
    {
        if (outSprite != null) { if (Application.isPlaying) Destroy(outSprite); else DestroyImmediate(outSprite); }
        if (outTex != null) { if (Application.isPlaying) Destroy(outTex); else DestroyImmediate(outTex); }
        outSprite = null; outTex = null;
    }
    void OnDestroy() { FreeCloudFrame(); FreeGenerated(); }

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
        resourceMaps.Clear(); foreach (var s in maps) if (s != null && s.texture != null) resourceMaps.Add(s.texture);
        LoadResourceCloudData();
        Show();
    }
    // Memory (Play mode): the cloud data's pictures are read into water / cloud and let go (Resources.UnloadAsset), and
    // the imported maps go once a map made in Play (or the saved one) takes their place (UseGenerated)
    readonly List<Texture2D> resourceMaps = new List<Texture2D>();
    void LoadResourceCloudData()
    {
        Texture2D m = Resources.Load<Texture2D>("MapData/lake_map_water_mask_1x"), c = Resources.Load<Texture2D>("MapData/cloud_tile_512");
        LoadCloudData(m, c);
        if (Application.isPlaying) { if (m != null) Resources.UnloadAsset(m); if (c != null) Resources.UnloadAsset(c); }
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
        if (Application.isPlaying) foreach (var t in resourceMaps) if (t != null) Resources.UnloadAsset(t);
        resourceMaps.Clear();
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

    void GenerateNow() { runtimeOptions.seed = Random.Range(1, 100000); GenerateWith(runtimeOptions); }

    /// <summary>The last generation's result line ("" before any), for the settings window.</summary>
    public string GenerationStatus => genStatus;

    /// <summary>Make a new map in memory with these options (the settings window) and show it; the camera goes back to
    /// the start view.</summary>
    /// <summary>A map is being made in the background (Play mode): the current one stays until the new one is ready.</summary>
    public bool IsGenerating => job != null || building != null;
    /// <summary>The background build's last finished step (for a progress line; "scene" while the new map's objects are
    /// put together), "" when none runs.</summary>
    public string GenerationStage => job != null ? job.Stage : building != null ? "scene" : "";
    DotMapUnity.Job job; float jobStart; bool jobGpuOnly; string jobKeepDir;
    // the finished map put into the scene a little each frame (ApplySteps), the old one on screen until then
    System.Collections.IEnumerator building;

    // ---- the map the app made, kept on the device (user choice: the app opens again as it was left) ----
    public static string SavedMapDir => System.IO.Path.Combine(Application.persistentDataPath, "saved_map");
    /// <summary>The map on screen came from the saved files (or was just made and saved).</summary>
    public bool HasSavedMap { get; private set; }
    // the files of a finished build become the saved map (the old one goes)
    void KeepSaved()
    {
        if (jobKeepDir == null) return;
        try
        {
            if (!System.IO.File.Exists(System.IO.Path.Combine(jobKeepDir, "layer_objects.csv"))) return;
            System.IO.File.WriteAllText(System.IO.Path.Combine(jobKeepDir, SavedMark), SavedManifest(jobKeepDir));   // last: the files are all there
            if (System.IO.Directory.Exists(SavedMapDir)) System.IO.Directory.Delete(SavedMapDir, true);
            System.IO.Directory.Move(jobKeepDir, SavedMapDir); HasSavedMap = true;
        }
        catch (System.Exception ex) { Debug.LogWarning("DotMap: the map was not kept: " + ex.Message); }
        jobKeepDir = null;
    }
    // the saved map's mark, written when it is complete: every file's name, size and time. A folder whose files don't
    // match it (none written, one added, changed or gone: a map of two builds showed no roads) is never shown; the map is
    // made again from the saved options instead
    const string SavedMark = "saved_map.ok";
    static string SavedManifest(string dir)
    {
        var names = new List<string>();
        foreach (var f in System.IO.Directory.GetFiles(dir)) { string n = System.IO.Path.GetFileName(f); if (n != SavedMark) names.Add(n); }
        names.Sort(System.StringComparer.Ordinal);
        var sb = new System.Text.StringBuilder();
        foreach (var n in names)
        {
            var fi = new System.IO.FileInfo(System.IO.Path.Combine(dir, n));
            sb.Append(n).Append('|').Append(fi.Length).Append('|').Append(fi.LastWriteTimeUtc.Ticks).Append('\n');
        }
        return sb.ToString();
    }
    static bool SavedComplete(string dir)
    {
        string mark = System.IO.Path.Combine(dir, SavedMark);
        return System.IO.File.Exists(mark) && System.IO.File.ReadAllText(mark) == SavedManifest(dir);
    }
    /// <summary>Show the saved map (Play mode): its pictures and tables as they were written when it was made. False
    /// when there is none (or it can't be read).</summary>
    public bool LoadSavedMap()
    {
        string dir = SavedMapDir;
        if (job != null || !System.IO.File.Exists(System.IO.Path.Combine(dir, "layer_objects.csv"))) return false;
        try { if (!SavedComplete(dir)) { Debug.LogWarning("DotMap: the saved map is incomplete or was changed: it is made again"); return false; } }
        catch (System.Exception ex) { Debug.LogWarning("DotMap: the saved map could not be checked: " + ex.Message); return false; }
        var r = new DotMapUnity.Result { textures = new Dictionary<string, Texture2D>(), texts = new Dictionary<string, string>(), summary = "saved" };
        try
        {
            foreach (var f in System.IO.Directory.GetFiles(dir))
            {
                string name = System.IO.Path.GetFileName(f);
                if (name.EndsWith(".csv", System.StringComparison.Ordinal)) { r.texts[name] = System.IO.File.ReadAllText(f); continue; }
                if (!name.EndsWith(".png", System.StringComparison.Ordinal)) continue;
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = System.IO.Path.GetFileNameWithoutExtension(name) };
                if (!t.LoadImage(System.IO.File.ReadAllBytes(f))) { Destroy(t); throw new System.IO.IOException("cannot read " + name); }
                t.filterMode = FilterMode.Point; t.wrapMode = TextureWrapMode.Clamp;
                r.textures[name] = t;
            }
            ApplyGenerated(r);
            DotMapUnity.DropCpuCopies(generatedObjects.OfType<Texture2D>());   // as after a build: the scene has read what it needs
            HasSavedMap = true; genStatus = "saved map";
            return true;
        }
        catch (System.Exception ex)
        {
            foreach (var t in r.textures.Values) if (t != null) Destroy(t);
            Debug.LogWarning("DotMap: the saved map could not be shown: " + ex.Message); return false;
        }
    }

    public void GenerateWith(DotMapUnity.Options o)
    {
        if (job != null || building != null) return;   // one at a time
        runtimeOptions = o;
        // the scene may keep the Editor machine's pack folder (D:\...): on a phone or another PC use this device's own
        if (string.IsNullOrEmpty(runtimeOptions.packDir) || !System.IO.Directory.Exists(runtimeOptions.packDir)) runtimeOptions.packDir = DotMapPaths.PackDir;
        DotMapPaths.PreparePack();   // Android: unpack the sprite pack from the APK the first time
        // in the app (objects view) only the day map and the layers; the flat viewer alone browses the previews
        var keep = objectsMode && ObjectsView() != null ? (System.Func<string, bool>)DotMapUnity.AppOutputs : DotMapUnity.ViewerOutputs;
        try
        {
            if (Application.isPlaying)
            {
                // in the background: clock, camera, people and weather keep going; Update picks the result up
                // the app's map lives on the GPU: only the pictures the scene build reads stay readable, until it is built
                jobGpuOnly = keep == DotMapUnity.AppOutputs;
                // the app keeps the map it makes as files too (written as it is made, swapped in when it is done), so the
                // next start shows it again at once, as it was (user choice), without making it anew
                jobKeepDir = jobGpuOnly ? SavedMapDir + "_new" : null;
                if (jobKeepDir != null) { try { if (System.IO.Directory.Exists(jobKeepDir)) System.IO.Directory.Delete(jobKeepDir, true); } catch (System.Exception) { jobKeepDir = null; } }
                job = DotMapUnity.GenerateAsync(runtimeOptions, keep, jobGpuOnly ? DotMapUnity.CpuNeeded : null, jobKeepDir); jobStart = Time.realtimeSinceStartup;
                genStatus = "만드는 중…";
                return;
            }
            var r = DotMapUnity.Generate(runtimeOptions, null, keep); lastSeconds = (float)r.seconds; ApplyGenerated(r);
        }
        catch (System.Exception ex) { job = null; genStatus = "생성 실패: " + ex.Message; Debug.LogException(ex); }
    }

    void PollJob()
    {
        if (job == null || !job.Update()) return;
        var j = job; job = null;
        if (j.error != null) { genStatus = "생성 실패: " + j.error.Message; if (!(j.error is System.OperationCanceledException)) Debug.LogException(j.error); return; }
        lastSeconds = (float)j.result.seconds;
        KeepSaved();
        // the scene from it a little each frame (user: no stop when the new map comes in; a 4x map took about 2 s in one
        // frame), pumped by Update
        building = ApplySteps(j.result);
    }
    void PumpBuilding()
    {
        if (building == null) return;
        try { if (building.MoveNext()) return; }
        catch (System.Exception ex) { genStatus = "생성 실패: " + ex.Message; Debug.LogException(ex); }
        building = null;
    }
    System.Collections.IEnumerator ApplySteps(DotMapUnity.Result r)
    {
        var layers = DotMapUnity.LayersFrom(r);
        var layerTex = new List<Texture2D>();
        foreach (var n in new List<string>(r.textures.Keys)) if (n.StartsWith("layer_")) { layerTex.Add(r.textures[n]); r.textures.Remove(n); }
        var ov = ObjectsView();
        if (ov != null && layers.terrain != null && layers.atlas != null) { var it = ov.UseStepped(layers); while (it.MoveNext()) yield return null; }
        // the old map is gone: its pictures go too, the new ones take their place (as ApplyGenerated)
        zoomIndex = -1; pan = Vector2.zero;
        int keep = index; UseGenerated(r.textures); index = keep;
        generatedObjects.AddRange(layerTex);
        Show();
        lastSeconds = Time.realtimeSinceStartup - jobStart;
        genStatus = "Play 중 생성: seed " + runtimeOptions.seed + " (" + lastSeconds.ToString("0.0") + "초)";
        // lights, walkers and the cloud data have read what they need: the last CPU copies go (half the memory), one
        // texture a frame (each drawn one is uploaded again: about 10-15 ms for a 4x map's; the ones only read are emptied)
        if (jobGpuOnly)
            foreach (var t in generatedObjects.OfType<Texture2D>().ToList())
                if (t != null && t.isReadable) { yield return null; DotMapUnity.DropCpuCopy(t); }
    }
    void OnDisable() { if (job != null) { job.Cancel(); job = null; } building = null; }

    void ApplyGenerated(DotMapUnity.Result r)
    {
        zoomIndex = -1; pan = Vector2.zero;
        {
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
    }
    /// <summary>Seconds the last (or running) generation took.</summary>
    public float GenerationSeconds => IsGenerating ? Time.realtimeSinceStartup - jobStart : lastSeconds;
    float lastSeconds;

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
    /// <summary>Dragging, the wheel and pinching move the camera only while this is on (DotMapAppUI turns it off
    /// while the clock face is up).</summary>
    [System.NonSerialized] public bool userCanMove = true;
    float lastPress = -1; Vector2 lastPressAt;   // for the double click / double tap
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
        if (water == null && !generated) LoadResourceCloudData();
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
            FreeCloudFrame();   // a map of another size: let the old frame go before making the new one
            outTex = new Texture2D(NW, NH, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
            outSprite = Sprite.Create(outTex, new Rect(0, 0, NW, NH), new Vector2(0.5f, 0.5f), 1f, 0, SpriteMeshType.FullRect);
            outPx = new Color32[NW * NH];
        }
        DrawClouds();
        if (overlay) { var o = OverlayRenderer(); o.sprite = outSprite; o.enabled = true; }
        else sr.sprite = outSprite;
    }

    bool wasPlaying;
    // the app opens on the map it showed last (user choice): a map made with MAKE MAP is read back from its saved files
    // before the first frame, so the built-in map never shows in between
    void Start()
    {
        if (Application.isPlaying && PlayerPrefs.GetInt("dm_prefs", 0) == 1 && PlayerPrefs.GetInt("dm_made", 0) == 1) LoadSavedMap();
    }
    void Update()
    {
        PollJob();
        PumpBuilding();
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

    // the smallest zoom at which the map covers the whole screen (the app's look: no empty bars on PC, phone portrait
    // or landscape alike); the biggest zoom if none does
    int CoverZoom()
    {
        foreach (var z in Zooms) if (NW * z >= Screen.width && NH * z >= Screen.height) return z;
        return Zooms[Zooms.Length - 1];
    }
    [Tooltip("처음 화면: 맵이 화면을 꽉 채워요 (끄면 맵 전체가 보이게). 줄이면 맵 전체가 보이는 배율까지 내려가고, 가장자리 너머로는 끌리지 않아요")] public bool fillScreen = true;
    // the zoom in use: the start view covers the screen; zooming out goes down to the one that shows the whole map
    // (the map then sits centred), never below; rotating a phone or resizing a window re-checks both
    int Zoom
    {
        get
        {
            if (zoomIndex < 0) return fillScreen ? CoverZoom() : FitZoom();
            return Mathf.Max(FitZoom(), Zooms[zoomIndex]);
        }
    }

    // keep the view on the map: no panning past its edges, with a one-pixel margin for the texel snapping of
    // DotMapPixelCamera (when the map is smaller than the screen it stays centred)
    void ClampPan(int z)
    {
        float hx = Mathf.Max(0, NW / 2f - Screen.width / (2f * z) - 1f), hy = Mathf.Max(0, NH / 2f - Screen.height / (2f * z) - 1f);
        pan.x = Mathf.Clamp(pan.x, -hx, hx); pan.y = Mathf.Clamp(pan.y, -hy, hy);
    }

    // two fingers: spread to zoom in, pinch to zoom out (one step per 25 %)
    float pinchBase;
    void Pinch()
    {
        if (Input.touchCount != 2) { pinchBase = 0; return; }
        float d = Vector2.Distance(Input.GetTouch(0).position, Input.GetTouch(1).position);
        if (pinchBase <= 0) { pinchBase = d; return; }
        if (d > pinchBase * 1.25f) { StepZoom(1); pinchBase = d; }
        else if (d < pinchBase * 0.8f) { StepZoom(-1); pinchBase = d; }
    }

    void LateUpdate()
    {
        var cam = Camera.main; if (cam == null) return;
        // draw at map resolution and scale up (DotMapPixelCamera): lighter on PC and mobile; scenes and builds made
        // before it existed get it here
        if (cam.GetComponent<DotMapPixelCamera>() == null) cam.gameObject.AddComponent<DotMapPixelCamera>();
        if (GetComponent<DotMapClock>() == null) gameObject.AddComponent<DotMapClock>();   // the pixel clock (C: time, V: weather)
        if (GetComponent<DotMapAppUI>() == null) gameObject.AddComponent<DotMapAppUI>();   // clock face / explore / settings
        if (Application.isPlaying && GetComponent<DotMapMusic>() == null) gameObject.AddComponent<DotMapMusic>();   // background music by weather and hour
        if (Application.isPlaying && userCanMove) Pinch();
        int z = Zoom;
        if (moveDur > 0)   // a glide to a place (MoveTo), slow-fast-slow
        {
            float p = Mathf.Clamp01((Time.realtimeSinceStartup - moveStart) / moveDur), e = p * p * (3f - 2f * p);
            pan = Vector2.Lerp(moveFrom, moveTo, e); if (p >= 1f) moveDur = 0;
        }
        ClampPan(z);
        cam.orthographic = true;
        cam.orthographicSize = Screen.height / (2f * z);
        // snap so every map pixel lands on whole screen pixels (toward the centre, so the snap never steps past an edge)
        float px = 1f / z;
        cam.transform.position = new Vector3(SnapIn(pan.x, px), SnapIn(pan.y, px), -10f);
    }
    static float SnapIn(float v, float step) { return (v < 0 ? Mathf.Ceil(v / step) : Mathf.Floor(v / step)) * step; }

    void StepZoom(int dir)
    {
        int cur = System.Array.IndexOf(Zooms, Zoom);
        int min = System.Array.IndexOf(Zooms, FitZoom());   // zoom out until the whole map shows, no further
        zoomIndex = Mathf.Clamp(cur + dir, Mathf.Max(0, min), Zooms.Length - 1);
    }

    /// <summary>The frame a press went to the app's windows or buttons (DotMapAppUI, Unity UI): that press is not the map's.</summary>
    [System.NonSerialized] public int uiPressFrame = -1;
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
                case KeyCode.F: zoomIndex = -1; pan = Vector2.zero; e.Use(); break;   // back to the start view: the map filling the screen, centred
                case KeyCode.H: showHelp = !showHelp; e.Use(); break;
                case KeyCode.P: cloudsMoving = !cloudsMoving; e.Use(); break;
                case KeyCode.G: GenerateNow(); e.Use(); break;
                case KeyCode.L: objectsMode = !objectsMode; Show(); e.Use(); break;
                // live time and weather (objects mode)
                case KeyCode.T: if (Atm() != null) Atm().timeFlows = !Atm().timeFlows; e.Use(); break;
                case KeyCode.LeftBracket: if (Atm() != null) Atm().timeOfDay = Mathf.Repeat(Atm().timeOfDay - 1f, 24f); e.Use(); break;
                case KeyCode.RightBracket: if (Atm() != null) Atm().timeOfDay = Mathf.Repeat(Atm().timeOfDay + 1f, 24f); e.Use(); break;
                case KeyCode.W: if (Atm() != null) Atm().weather = (DotMapAtmosphere.Weather)(((int)Atm().weather + 1) % 5); e.Use(); break;
                case KeyCode.Y: if (Atm() != null) Atm().effectsOn = !Atm().effectsOn; e.Use(); break;
                case KeyCode.M: MoveRandomBuilding(); e.Use(); break;
                case KeyCode.J:   // people on (one per house) / off
                {
                    var wk = Walkers();
                    if (wk != null) { bool on = wk.everyHouse || wk.count > 0; wk.everyHouse = !on; wk.count = 0; }
                    e.Use(); break;
                }
                case KeyCode.K:   // set the number by hand: 10 more each press, at most one per house
                {
                    var wk = Walkers();
                    if (wk != null) { int n = wk.WalkerCount; wk.everyHouse = false; wk.count = n >= wk.MaxWalkers ? 10 : Mathf.Min(wk.MaxWalkers, n + 10); }
                    e.Use(); break;
                }
            }
        }
        else if (e.type == EventType.MouseDown && e.button == 0 && userCanMove && Time.frameCount != uiPressFrame)
        {
            // a double click (or double tap: two presses within 0.35 s and 30 px) brings back the start view
            float now = Time.realtimeSinceStartup;
            if (now - lastPress < 0.35f && (e.mousePosition - lastPressAt).sqrMagnitude < 30f * 30f) { zoomIndex = -1; pan = Vector2.zero; lastPress = -1; e.Use(); }
            else { lastPress = now; lastPressAt = e.mousePosition; }
        }
        else if (e.type == EventType.ScrollWheel && userCanMove) { StepZoom(e.delta.y < 0 ? 1 : -1); e.Use(); }
        else if (e.type == EventType.MouseDrag && e.button == 0 && userCanMove) { moveDur = 0; int z = Zoom; pan.x -= e.delta.x / z; pan.y += e.delta.y / z; e.Use(); }

        if (!showHelp) return;   // the app's face is the clock; the developer text shows on H
        string name = maps.Count > 0 ? maps[index].name : "(Assets/Resources/Maps 가 비어 있어요)";
        string text = (index + 1) + " / " + maps.Count + "   " + name + "   x" + Zoom;
        if (overlay)
        {
            var ov = ObjectsView(); var a = Atm();
            text += "\n오브젝트로 보는 중: 지형 + 길 + 건물·나무 " + (ov != null ? ov.ObjectCount : 0) + "개, 길 선분 " + (ov != null ? ov.RoadCount : 0) + "개";
            if (a != null)
            {
                int hh = (int)a.timeOfDay, mm = (int)((a.timeOfDay - hh) * 60);
                text += "\n" + hh.ToString("00") + ":" + mm.ToString("00") + " " + DotMapAtmosphere.TimeName(a.SunHour) + " · " + DotMapAtmosphere.WeatherName(a.weather)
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
            text += "\n←/→ 맵 바꾸기   휠 · +/- 확대   드래그 이동   F · 더블 클릭 처음 화면   G 새 맵 만들기   L 오브젝트/한 장   H 개발용 글자 숨기기/보기";
            text += overlay ? "\nT 시간 흐름/멈춤   [ ] 1시간 앞뒤   W 날씨 바꾸기   Y 시간·날씨 효과 켜기/끄기   M 건물 하나 옮기기 (불빛이 따라와요)\nJ 사람 켜기/끄기 (집마다 한 명)   K 사람 수 직접 (10명씩, 최대 집 수)   C 시간: 실제/게임   V 날씨: 실제/게임 (W는 게임 날씨일 때)" : "\nP 구름 멈춤/재생";
        }
        var style = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 14, padding = new RectOffset(10, 10, 6, 6) };
        style.normal.textColor = Color.white;
        var size = style.CalcSize(new GUIContent(text));
        GUI.Box(new Rect(8, 8, size.x, size.y), text, style);
    }
}
