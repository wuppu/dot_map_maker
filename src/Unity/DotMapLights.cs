using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

// Live window lights for a map built by DotMapLayers. The generator's own light code (DotMapMaker.ComputeLightMap) runs
// here again whenever a building or tree moves, appears or disappears, or a DotMapLightOccluder moves: the light map
// follows the scene. With nothing moved it is the exact map the generator baked. DotMapAtmosphere decides how strongly
// it shows (time of day, weather).
[ExecuteAlways]
public class DotMapLights : MonoBehaviour
{
    // where an object is on the map (the map root's local units), whatever it sits under (a village moves its buildings)
    Vector3 MapPos(Transform t) { return t.parent == transform ? t.localPosition : transform.InverseTransformPoint(t.position); }
    public bool live = true;
    [Tooltip("다시 계산하는 최소 간격(초). 계산 한 번에 수~수십 ms가 걸려요")] public float minInterval = 0.1f;
    public DotMapAtmosphere atmosphere;

    public Texture2D LightTexture { get; private set; }
    [Tooltip("불빛을 GPU에서 계산해요 (CPU와 같은 결과, 지원하지 않는 기기는 CPU로)")] public bool gpu = true;
    DotMapLightsGpu g; bool lastGpu; static int gpuOk = -1;
    bool UseGpu { get { if (!gpu) return false; if (gpuOk < 0) gpuOk = DotMapLightsGpu.Supported ? 1 : 0; return gpuOk == 1; } }
    /// <summary>The live light map now: the GPU's render texture, or the CPU's texture (alpha = the light, row 0 = the bottom).</summary>
    public Texture LightMap => lastGpu && g != null ? (Texture)g.Target : LightTexture;
    /// <summary>The GPU pass, when it is used (checks: sources drawn).</summary>
    public DotMapLightsGpu Gpu => lastGpu ? g : null;

    void OnDestroy()   // the textures are not assets: free them with the map
    {
        if (g != null) { g.Dispose(); g = null; }
        if (LightTexture == null) return;
        if (Application.isPlaying) Destroy(LightTexture); else DestroyImmediate(LightTexture);
    }
    public int Recomputes { get; private set; }
    public float LastMs { get; private set; }
    public int SourceCount { get; private set; }

    int mapW = 440, mapH = 450;
    byte[] terrainOcc;
    class Src
    {
        public DotMapObject obj; public Transform tr; public byte[] occ; public bool[] cover; public int w, h;
        public int order; public Vector2Int footInBox;
        public bool fixedBox; public int fx, fy;   // a merged tree (DotMapTrees): no transform, stays at its generated box
        public int boxX, boxY; public bool boxOn;  // where the last light pass had it
        public readonly List<double[]> emit = new List<double[]>();   // relative to the foot
        public Vector3 lastPos; public bool lastActive;
    }
    readonly List<Src> srcs = new List<Src>(), movable = new List<Src>();
    readonly List<double[]> staticEmit = new List<double[]>();      // sources whose building is not in the scene (fully hidden)
    bool dirty = true; float lastTime = -999f;

    static readonly HashSet<DotMapLightOccluder> extra = new HashSet<DotMapLightOccluder>();
    public static void Register(DotMapLightOccluder o) { extra.Add(o); }
    public static void Unregister(DotMapLightOccluder o) { extra.Remove(o); }

    // occ textures: red = tree, green = building (layer_objects_occ.png in the atlas layout, layer_terrain_occ.png)
    static byte Code(Color32 c) { return c.a < 128 ? (byte)0 : c.r > 128 ? (byte)1 : c.g > 128 ? (byte)2 : (byte)0; }

    // atlas (layer_objects_atlas.png, readable) tells which pixels each object covers, so a window hidden behind a
    // tree or another house gives no light; without it the occluder pixels stand in for the cover
    public void Init(DotMapObject[] objects, Texture2D objectsOcc, Texture2D terrainOccTex, string lightsCsv, int w, int h, Texture2D atlas = null, List<DotMapLayers.Entry> fixedTrees = null)
    {
        var it = InitSteps(objects, objectsOcc, terrainOccTex, lightsCsv, w, h, atlas, fixedTrees, true);
        while (it.MoveNext()) { }
    }
    /// <summary>Init a little each frame (DotMapLayers.BuildStepped): the textures' pixels and the objects are read here,
    /// the occluder cuts and the light table are worked out on a worker thread while it yields; wait: block on it (Init).</summary>
    public System.Collections.IEnumerator InitSteps(DotMapObject[] objects, Texture2D objectsOcc, Texture2D terrainOccTex, string lightsCsv, int w, int h, Texture2D atlas = null, List<DotMapLayers.Entry> fixedTrees = null, bool wait = false)
    {
        mapW = w; mapH = h; srcs.Clear(); staticEmit.Clear();
        Color32[] tp = terrainOccTex != null && terrainOccTex.isReadable ? terrainOccTex.GetPixels32() : null;
        Color32[] ap = null; int aw = 0, ah = 0;
        if (objectsOcc != null && objectsOcc.isReadable) { ap = objectsOcc.GetPixels32(); aw = objectsOcc.width; ah = objectsOcc.height; }
        Color32[] cp = null; int cw = 0, ch = 0;
        if (atlas != null && atlas.isReadable) { cp = atlas.GetPixels32(); cw = atlas.width; ch = atlas.height; }
        var byOrder = new Dictionary<int, Src>();
        var made = new List<(Src s, Vector2Int at)>();   // (each object's Src made here: it keeps its transform)
        foreach (var o in objects)
            made.Add((new Src { obj = o, tr = o.transform, w = o.boxSize.x, h = o.boxSize.y, order = o.order, footInBox = o.footInBox }, o.atlasPos));
        void Cut(Src s, Vector2Int atlasPos)
        {
            s.occ = new byte[s.w * s.h]; s.cover = new bool[s.w * s.h];
            for (int y = 0; y < s.h; y++) for (int x = 0; x < s.w; x++)
            {
                int ax = atlasPos.x + x, ay = atlasPos.y + y;
                if (ap != null && ax < aw && ay < ah) s.occ[y * s.w + x] = Code(ap[(ah - 1 - ay) * aw + ax]);
                s.cover[y * s.w + x] = cp != null && ax < cw && ay < ch ? cp[(ch - 1 - ay) * cw + ax].a >= 128 : s.occ[y * s.w + x] != 0;
            }
            srcs.Add(s); byOrder[s.order] = s;
        }
        void Work()
        {
        terrainOcc = new byte[w * h];
        if (tp != null) for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) terrainOcc[y * w + x] = Code(tp[(h - 1 - y) * w + x]);
        foreach (var m in made) Cut(m.s, m.at);
        if (fixedTrees != null)
            foreach (var e in fixedTrees)
                Cut(new Src { w = e.w, h = e.h, order = e.order, footInBox = new Vector2Int(e.footX - e.x, e.footY - e.y), fixedBox = true, fx = e.x, fy = e.y }, new Vector2Int(e.atlasX, e.atlasY));
        srcs.Sort((a, b) => a.order.CompareTo(b.order));   // draw order: later objects cover earlier ones
        SourceCount = 0;
        if (!string.IsNullOrEmpty(lightsCsv))
            foreach (var raw in lightsCsv.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("order,")) continue;
                var f = line.Split(','); double P(int i) => double.Parse(f[i], CultureInfo.InvariantCulture);
                int order = (int)P(0);
                // { kind, x, y, angle, dirx, diry, strength, rx0, ry0, rx1, ry1, owner }
                var e = new[] { P(1), P(2), P(3), P(4), P(5), P(6), P(7), P(8), P(9), P(10), P(11), order };
                if (byOrder.TryGetValue(order, out var s)) s.emit.Add(e);
                else
                {
                    double ox = P(12) - P(2), oy = P(13) - P(3);   // the hidden building's foot, as generated
                    // its building is fully hidden: its visible windows are covered too, only its hidden-wall light stays
                    if (e[0] > 0.5 && e[0] < 1.5) staticEmit.Add(new[] { e[0], e[1] + ox, e[2] + oy, e[3], e[4], e[5], e[6], e[7] + ox, e[8] + oy, e[9] + ox, e[10] + oy, order });
                }
                SourceCount++;
            }
        }
        { var job = System.Threading.Tasks.Task.Run(Work);
          if (wait) job.Wait(); else while (!job.IsCompleted) yield return null;
          if (job.IsFaulted) throw job.Exception.InnerException; }
        if (LightTexture == null || LightTexture.width != w || LightTexture.height != h)
        {
            LightTexture = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "DotMap live lights", hideFlags = HideFlags.DontSave };
        }
        movable.Clear(); emitting.Clear(); houses.Clear(); dark.Clear(); nightCursor = 0;
        foreach (var s in srcs)
        {
            if (s.tr != null) { s.lastPos = MapPos(s.tr); s.lastActive = ActiveInMap(s.tr); movable.Add(s); }
            if (s.emit.Count > 0) emitting.Add(s);
            if (s.emit.Count > 0 && s.obj != null && (s.obj.group == "house" || IsLordly(s.obj))) houses.Add(s);
        }
        night = Random.Range(0, 1000); lastSunHour = -1f; PickNight();
        // the fixed objects by cell (indices in draw order), for the local pass
        cellsW = (w + Cell - 1) / Cell; cellsH = (h + Cell - 1) / Cell; fixedCells = new List<int>[cellsW * cellsH];
        for (int k = 0; k < srcs.Count; k++)
        {
            var s = srcs[k]; if (!s.fixedBox) continue;
            int gx0 = Mathf.Max(0, s.fx / Cell), gy0 = Mathf.Max(0, s.fy / Cell), gx1 = Mathf.Min(cellsW - 1, (s.fx + s.w - 1) / Cell), gy1 = Mathf.Min(cellsH - 1, (s.fy + s.h - 1) / Cell);
            for (int gy = gy0; gy <= gy1; gy++) for (int gx = gx0; gx <= gx1; gx++) { int c = gy * cellsW + gx; if (fixedCells[c] == null) fixedCells[c] = new List<int>(); fixedCells[c].Add(k); }
        }
        // untouched, the live light map equals the baked one: use that until something moves (the first change runs the
        // full pass), so a new map shows up without this 0.1 s (4x) on its first frame
        occAll = null;
        if (atmosphere != null && atmosphere.lightMap != null) dirty = false; else { dirty = true; Recompute(); }
    }

    // ---- late at night the houses go dark one by one (user choice), but never all: `stayLitShare` keep a light on.
    // Each house (group "house") has its own hour between `offFrom` and `offTo` (light hours: DotMapAtmosphere.SunHour,
    // so it follows the real sunset too) and lights up again at its own hour in the last `wakeBeforeSunrise` hours
    // before sunrise (user choice: little by little toward sunrise; ModelSunrise in light hours = the real sunrise).
    // A house whose walker is out (DotMapWalkers.IsAway) stays dark while lights show and lights up when they come in;
    // houses nobody lives in follow the hours alone; the manor is always on time (lit from sunset, all night).
    // In the evening they light up one by one too, each at its own hour from `eveningBefore` hours before sunset to
    // `eveningAfter` after (ModelSunset = the real sunset); by day (from 10:00 light hours) a house waits dark for its
    // evening, unless rain or snow already turned the lights on.
    // One house changes per pass (a local recompute, a few ms), so even a fast game clock never costs a full pass. ----
    [Tooltip("저녁에 집 불이 하나씩 켜지고, 늦은 밤에 하나씩 꺼져요 (전부 꺼지진 않아요)")] public bool lateNightOff = true;
    [Tooltip("해 지기 몇 시간 전부터 집 불이 하나씩 켜져요")] [Range(0, 4)] public float eveningBefore = 2f;
    [Tooltip("해 진 뒤 몇 시간까지 모든 집 불이 켜져요")] [Range(0, 3)] public float eveningAfter = 1f;
    [Tooltip("밤새 불이 켜져 있는 집의 비율")] [Range(0, 1)] public float stayLitShare = 0.15f;
    [Tooltip("불이 꺼지기 시작하는 시각 (빛의 시간)")] [Range(18, 26)] public float offFrom = 22f;
    [Tooltip("마지막 집이 꺼지는 시각 (빛의 시간, 24 넘으면 다음 날)")] [Range(20, 29)] public float offTo = 26f;
    [Tooltip("해 뜨기 몇 시간 전부터 꺼진 집들이 하나씩 다시 켜져요 (해 뜰 때까지 모두)")] [Range(0, 4)] public float wakeBeforeSunrise = 1.5f;
    readonly HashSet<int> dark = new HashSet<int>();   // object orders whose windows are dark now
    readonly List<Src> houses = new List<Src>();
    readonly HashSet<int> stayLit = new HashSet<int>();   // the orders of the houses lit all night
    // Every night is drawn anew (user choice: not the same houses dark every night): `night` moves on each time the light
    // hour passes noon, and with it which houses stay lit all night, each house's bedtime and its waking hour.
    int night; float lastSunHour = -1f;
    /// <summary>Tonight's draw (which houses stay lit, bedtimes, waking hours): kept with the game (DotMapWalkers.SaveState).</summary>
    public int NightNumber { get { return night; } set { night = value; PickNight(); } }
    float Num(Src s, float a, float b, float c) { return Mathf.Repeat(Mathf.Sin(s.order * a + b + night * 7.31f) * c, 1f); }
    float HouseNumber(Src s) { return Num(s, 12.9898f, 4.1f, 43758.5453f); }
    // the houses that keep a light all night: exactly stayLitShare of them (the lowest numbers tonight), so the small hours
    // look the same on every map (a per-house coin left 3 to 26 % lit on 30-house maps)
    void PickNight()
    {
        stayLit.Clear();
        var plain = new List<Src>(); foreach (var s in houses) if (s.obj.group == "house") plain.Add(s);
        plain.Sort((a, b) => { int c = HouseNumber(a).CompareTo(HouseNumber(b)); return c != 0 ? c : a.order.CompareTo(b.order); });
        int keep = Mathf.RoundToInt(plain.Count * stayLitShare);
        for (int k = 0; k < keep; k++) stayLit.Add(plain[k].order);
    }
    int nightCursor; int pendX0 = int.MaxValue, pendY0 = int.MaxValue, pendX1 = int.MinValue, pendY1 = int.MinValue, pendR;
    // groups of houses switched on or off, each redone by a local pass of its own (x0, y0, x1, y1, reach)
    readonly List<int[]> pendList = new List<int[]>();
    void FlushPend()
    {
        if (pendX0 < pendX1) pendList.Add(new[] { pendX0, pendY0, pendX1, pendY1, pendR });
        pendX0 = pendY0 = int.MaxValue; pendX1 = pendY1 = int.MinValue; pendR = 0;
    }
    [Tooltip("밤에 한 번 계산할 때 불을 바꾸는 집 무리 수 (무리마다 서로 48 px 안의 집 8채까지)")] [Range(1, 16)] public int nightGroups = 4;
    static int Reach(double[] e)
    {
        if (e[0] < 0.5) return (int)DotMapMaker.LightLen + 2 + (e[6] > 0.5 ? 48 : 16);
        if (e[0] > 1.5) return (int)DotMapMaker.LampLen + 2;
        return (int)(DotMapMaker.LightLen * 0.8) + 2;
    }
    static int Reach(Src s) { int r = 0; foreach (var e in s.emit) r = Mathf.Max(r, Reach(e)); return r; }
    public int DarkHouses => dark.Count;
    // every house to the light it wants at the next step, at once (DotMapWalkers.LoadState: a world loaded at night came up
    // with every house lit, the houses of the dead and the fallen villages' buildings too, and stepping one by one took an
    // hour of game time to put them right)
    bool settleAll;
    public void SettleAll() { settleAll = true; }

    // the castle (group manor), the mines and the old manor in a huge village (group special, the manor's own buildings)
    static bool IsLordly(DotMapObject o)
    {
        if (o.group == "manor" || o.group == "mine") return true;   // (the mine keeps the same hours, user choice)
        if (o.group != "special" || o.spriteName == null) return false;
        return o.spriteName.EndsWith("central_keep", System.StringComparison.Ordinal) || o.spriteName.EndsWith("island_tower", System.StringComparison.Ordinal) || o.spriteName.EndsWith("/warehouse", System.StringComparison.Ordinal);
    }
    DotMapWalkers walkers;
    // a building on fire shines from inside, whoever lives there or not, ruin or not (user choice; its windows take the
    // fire's colours in DotMap/Atmosphere)
    bool Burning(DotMapObject o) { if (walkers == null && atmosphere != null) walkers = atmosphere.GetComponent<DotMapWalkers>(); return walkers != null && walkers.IsBurning(o); }
    bool WantsDark(Src s, float h)
    {
        if (Burning(s.obj)) return false;
        // a ruin (a village fallen to the monsters) and the house of the dead stay dark for good (user choice)
        if (s.obj != null && s.obj.group == "ruin") return true;
        if (walkers == null) walkers = atmosphere.GetComponent<DotMapWalkers>();
        if (walkers != null && walkers.IsClosed(s.obj)) return true;
        if (!lateNightOff) return false;
        bool wet = atmosphere.RainNow > 0.5f || atmosphere.SnowNow > 0.5f;
        // the manor (user choice): always on time - lit at sunset, all night, never waiting for anyone
        // the castle and the old manors: lit from sunset to sunrise, and whenever rain or snow darkens the day (user choice)
        if (IsLordly(s.obj)) return !wet && h >= DotMapAtmosphere.ModelSunrise && h < DotMapAtmosphere.ModelSunset;
        if (walkers == null) walkers = atmosphere.GetComponent<DotMapWalkers>();
        // the people (user choice): a house someone lives in is lit when they are home and dark while they are out - no
        // evening hours of its own; a house nobody lives in, or with the people off, follows the evening hours below.
        // (By daylight no window shows: the people are ignored then, so no passes.)
        bool lived = atmosphere.LampLight >= 0.01f && walkers != null && walkers.HasResident(s.obj);
        if (lived && walkers.IsAway(s.obj)) return true;
        if (!lived)
        {
            // evening: dark from the day until its own hour around sunset (rain and snow light every house already by day)
            float r3 = Num(s, 39.346f, 2.3f, 15731.743f);
            float eveOn = DotMapAtmosphere.ModelSunset - eveningBefore + (eveningBefore + eveningAfter) * r3;
            if (!wet && Mathf.Repeat(h - 10f, 24f) < Mathf.Repeat(eveOn - 10f, 24f)) return true;
        }
        float r = HouseNumber(s);   // the house's number tonight
        if (stayLit.Contains(s.order)) return false;
        float off = offFrom + r * (offTo - offFrom);   // its bedtime
        float r2 = Num(s, 78.233f, 1.7f, 24634.6345f);   // when its people get up
        float wake = DotMapAtmosphere.ModelSunrise - wakeBeforeSunrise * (1f - r2);
        float since = Mathf.Repeat(h - off, 24f), span = Mathf.Repeat(wake - off, 24f);
        return since < span;   // between its bedtime and its morning
    }
    // switch a house's windows on or off (the light map follows on the next pass)
    public void SetLit(DotMapObject o, bool lit)
    {
        foreach (var s in emitting) if (s.obj == o) { SetLit(s, lit); return; }
    }
    void SetLit(Src s, bool lit)
    {
        if (!(lit ? dark.Remove(s.order) : dark.Add(s.order))) return;
        if (Box(s, out int bx, out int by)) { pendX0 = Mathf.Min(pendX0, bx); pendY0 = Mathf.Min(pendY0, by); pendX1 = Mathf.Max(pendX1, bx + s.w); pendY1 = Mathf.Max(pendY1, by + s.h); pendR = Mathf.Max(pendR, Reach(s)); }
        else extraMoved = true;
        dirty = true;
    }
    readonly List<int> changedIdx = new List<int>(); readonly List<bool> changedWant = new List<bool>(); readonly List<int> changedGroup = new List<int>();
    void StepNight()
    {
        // a ruin (a village fallen to the monsters) gives no light at all, its inn, smithy, chapel and boathouse too (user
        // choice): all at once (one went dark a pass: a fallen village's twenty buildings took twenty passes, seconds lit)
        bool all = settleAll; settleAll = false;
        bool ruinOff = false;
        foreach (var s in emitting)
        {
            if (s.obj == null || s.obj.group != "ruin") continue;
            bool burn = Burning(s.obj);   // (on fire: lit from inside till the fire is out)
            if (burn == dark.Contains(s.order)) { SetLit(s, burn); ruinOff = true; }
        }
        if (ruinOff && !all) return;
        if (houses.Count == 0 || atmosphere == null) return;
        float h = atmosphere.SunHour;
        if (lastSunHour >= 0f && lastSunHour < 12f && h >= 12f && h < 18f) { night++; PickNight(); }   // a new day: tonight is drawn anew
        lastSunHour = h;
        if (atmosphere.LampLight < 0.01f || occAll == null || all)   // no window light shows (daylight), the first pass (a new map), or a world just loaded: every change at once
        {
            foreach (var s in houses) { bool want = WantsDark(s, h); if (want != dark.Contains(s.order)) SetLit(s, !want); }
            return;
        }
        // up to `nightGroups` groups of houses per pass, each up to 8 houses within 48 px of one another, each group its
        // own local pass (one window of work covers a group; a group far from another costs no work in between). One group
        // a pass fell hours of game time behind on 2x maps when many people came and went (8 houses a second at most).
        // Many at once (the sunset's lordly houses, a raid's fighters and refugees leaving, 45 houses on a 2x map): all in
        // one pass (their box takes the full pass, on a worker thread or the GPU); group by group they lagged seconds behind.
        changedIdx.Clear(); changedWant.Clear();
        for (int n = 0, i = nightCursor; n < houses.Count; n++, i = (i + 1) % houses.Count) { bool want = WantsDark(houses[i], h); if (want != dark.Contains(houses[i].order)) { changedIdx.Add(i); changedWant.Add(want); } }
        if (changedIdx.Count == 0) return;
        // they go into groups first; more than `nightGroups` groups needed (or over nightGroups x 3 houses): all at once (a
        // full pass costs about what four local ones do; group by group the rest waited a pass of their own, 0.1 s each)
        int maxG = Mathf.Max(1, nightGroups);
        bool atOnce = changedIdx.Count > maxG * 3;
        int ng = 0; var gb = new int[maxG * 6];   // per group x0, y0, x1, y1, reach, count
        changedGroup.Clear();
        for (int c = 0; c < changedIdx.Count && !atOnce; c++)
        {
            var s = houses[changedIdx[c]];
            if (!Box(s, out int bx, out int by)) { changedGroup.Add(-1); continue; }   // (hidden: a full pass)
            int gi = -1;
            for (int k = 0; k < ng; k++)
            {
                int o = k * 6;
                if (gb[o + 5] >= 8 || bx > gb[o + 2] + 48 || by > gb[o + 3] + 48 || bx + s.w < gb[o] - 48 || by + s.h < gb[o + 1] - 48) continue;
                gi = k; break;
            }
            if (gi < 0)
            {
                if (ng == maxG) { atOnce = true; break; }
                gi = ng++; int o = gi * 6; gb[o] = bx; gb[o + 1] = by; gb[o + 2] = bx + s.w; gb[o + 3] = by + s.h; gb[o + 4] = 0; gb[o + 5] = 0;
            }
            int q = gi * 6;
            gb[q] = Mathf.Min(gb[q], bx); gb[q + 1] = Mathf.Min(gb[q + 1], by); gb[q + 2] = Mathf.Max(gb[q + 2], bx + s.w); gb[q + 3] = Mathf.Max(gb[q + 3], by + s.h);
            gb[q + 4] = Mathf.Max(gb[q + 4], Reach(s)); gb[q + 5]++;
            changedGroup.Add(gi);
        }
        if (atOnce) { for (int k = 0; k < changedIdx.Count; k++) SetLit(houses[changedIdx[k]], !changedWant[k]); return; }
        for (int c = 0; c < changedIdx.Count; c++)
        {
            var s = houses[changedIdx[c]]; bool want = changedWant[c];
            if (changedGroup[c] < 0) { SetLit(s, !want); continue; }
            dark.Remove(s.order); if (want) dark.Add(s.order); dirty = true;
        }
        for (int k = 0; k < ng; k++) { int o = k * 6; pendList.Add(new[] { gb[o], gb[o + 1], gb[o + 2], gb[o + 3], gb[o + 4] }); }
    }

    void LateUpdate()
    {
        if (!live || terrainOcc == null) return;
        if (Application.isPlaying && !dirty) StepNight();
        foreach (var s in movable)   // merged trees never move: only objects with a transform are watched
        {
            if (s.tr == null) continue;
            bool act = ActiveInMap(s.tr); var p = MapPos(s.tr);
            if (act != s.lastActive || p != s.lastPos) { s.lastActive = act; s.lastPos = p; dirty = true; }
        }
        foreach (var o in extra)
        {
            if (o == null) continue;
            var sr = o.GetComponent<SpriteRenderer>(); bool act = o.isActiveAndEnabled && sr.enabled;
            if (o.transform.position != o.lastPos || sr.sprite != o.lastSprite || act != o.lastActive) { o.lastPos = o.transform.position; o.lastSprite = sr.sprite; o.lastActive = act; dirty = true; extraMoved = true; }
        }
        if (occAll != null && (UseGpu != lastGpu || (lastGpu && g != null && g.Lost))) MarkDirty();   // (switched, or the GPU lost its picture)
        float now = Time.realtimeSinceStartup;
        if (fullJob != null) { if (!TakeFull()) return; }   // (a full pass still being worked out: changes wait for it)
        if (dirty && now - lastTime >= minInterval) Recompute();
    }

    public void MarkDirty() { dirty = true; extraMoved = true; }   // something we can't see changed: the full pass

    // ---- the light map, whole or around what moved ----
    // A light reaches at most R = LightLen + 2 px (Chebyshev). When objects move, only pixels within R of their old and
    // new boxes can change, and only emitters within R of those pixels light them: the light map is recomputed in that
    // window and its middle copied back, which equals a full recompute exactly. Extra occluders that move, or a change
    // over a large part of the map, recompute everything.
    byte[] occAll; int[] topAll; double[] lightAll;   // the scene now: occluders, which object shows per pixel, the light
    readonly List<Src> emitting = new List<Src>();    // objects with windows
    List<int>[] fixedCells; int cellsW, cellsH; const int Cell = 32;   // the fixed objects (merged trees) by 32 px cell, in draw order
    public bool LastWasLocal { get; private set; }
    public bool forceFull;                            // checks: always recompute everything

    bool Box(Src s, out int bx, out int by)
    {
        if (s.fixedBox) { bx = s.fx; by = s.fy; return true; }
        bx = by = 0;
        if (s.tr == null || !ActiveInMap(s.tr)) return false;
        var p = MapPos(s.tr);
        bx = Mathf.RoundToInt(p.x + mapW / 2f); by = Mathf.RoundToInt(mapH / 2f - p.y - s.h);
        return true;
    }

    // draw one object's occluder / cover pixels, clipped to [x0, x1) x [y0, y1)
    // shown within the map: every object up to the map root is on (the root itself may be off: a map built a little each
    // frame stays hidden until it is whole, DotMapLayers.BuildStepped, and its objects must not count as hidden)
    bool ActiveInMap(Transform t) { for (; t != null && t != transform; t = t.parent) if (!t.gameObject.activeSelf) return false; return true; }
    void Raster(Src s, int bx, int by, int x0, int y0, int x1, int y1)
    {
        int W = mapW;
        int ya = Mathf.Max(0, y0 - by), yb = Mathf.Min(s.h, y1 - by), xa = Mathf.Max(0, x0 - bx), xb = Mathf.Min(s.w, x1 - bx);
        for (int y = ya; y < yb; y++)
        {
            int row = (by + y) * W + bx;
            for (int x = xa; x < xb; x++) { int k = y * s.w + x; if (s.cover[k]) { topAll[row + x] = s.order; occAll[row + x] = s.occ[k]; } }
        }
    }

    // the emitters as they stand now (window sources need `topAll`: a covered window gives no light)
    // near: only the sources of objects whose box lies within this rectangle (x0, y0, x1, y1) widened by the farthest
    // reach (a local pass: not every window on the map worked out and thrown away each time)
    List<double[]> Emitters(RectInt? near = null)
    {
        int W = mapW, H = mapH, RM = (int)DotMapMaker.LightLen + 2 + 48;
        var em = new List<double[]>();
        foreach (var e in staticEmit) if (!dark.Contains((int)e[11])) em.Add(e);
        var placed = new List<double[]>();
        foreach (var s in emitting)
        {
            if (!Box(s, out int bx, out int by)) continue;
            if (dark.Contains(s.order)) continue;   // its people went to bed
            if (near.HasValue) { var n = near.Value; if (bx >= n.xMax + RM || by >= n.yMax + RM || bx + s.w <= n.xMin - RM || by + s.h <= n.yMin - RM) continue; }
            double fx = bx + s.footInBox.x, fy = by + s.footInBox.y;
            foreach (var r in s.emit)
            {
                var e = new[] { r[0], r[1] + fx, r[2] + fy, r[3], r[4], r[5], r[6], r[7] + fx, r[8] + fy, r[9] + fx, r[10] + fy, r[11] };
                if (e[0] < 0.5 || e[0] > 1.5) placed.Add(e); else em.Add(e);   // windows and lamp glass: only where nothing covers them
            }
        }
        foreach (var e in placed)   // (the light map takes the brightest source per pixel: the order makes no difference)
        {
            int x = (int)e[1], y = (int)e[2];
            if (x >= 0 && y >= 0 && x < W && y < H && topAll[y * W + x] == (int)e[11]) em.Add(e);
        }
        return em;
    }

    // the whole light map. In Play mode its heavy part (ComputeLightMap, pure numbers) runs on a worker thread (user: no
    // frame drop; a full pass took about 45 ms on a 2x map): the old light stays on screen until it is ready, and any
    // change meanwhile is worked in by a local pass right after. Elsewhere (tests, the Editor) it runs at once.
    System.Threading.Tasks.Task<(double[] light, Color32[] px)> fullJob;
    void Full()
    {
        int W = mapW, H = mapH;
        // (the arrays kept from the last full pass: 3 + 13 MB on a 2x map, no new garbage; nothing else holds them now, a
        // worker's pass being taken in before another starts)
        if (occAll == null || occAll.Length != W * H) occAll = (byte[])terrainOcc.Clone(); else System.Array.Copy(terrainOcc, occAll, W * H);
        if (topAll == null || topAll.Length != W * H) topAll = new int[W * H]; else System.Array.Clear(topAll, 0, W * H);
        foreach (var s in srcs) if (Box(s, out int bx, out int by)) { Raster(s, bx, by, 0, 0, W, H); s.boxX = bx; s.boxY = by; s.boxOn = true; } else s.boxOn = false;
        foreach (var o in extra) if (o != null && o.isActiveAndEnabled) Rasterize(o, occAll, W, H);
        var em = Emitters(); var occ = occAll; var top = topAll;
        lastGpu = UseGpu;
        if (lastGpu)   // on the GPU: at once (a few ms), no worker
        {
            if (g == null) g = new DotMapLightsGpu(W, H);
            g.SetOcc(occ, top, em); g.Render(em, occ, top, new RectInt(0, 0, W, H)); lightAll = null;
            return;
        }
        if (g != null) { g.Dispose(); g = null; }
        System.Func<(double[], Color32[])> work = () =>
        {
            var light = DotMapMaker.ComputeLightMap(W, H, em, occ, top);   // top: the castle's windows keep to their own piece
            var px = new Color32[W * H];
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
                px[(H - 1 - y) * W + x] = new Color32(255, 192, 112, (byte)(int)(light[y * W + x] * 255));   // warm light, alpha = intensity (like lake_map_lights_1x)
            return (light, px);
        };
        if (Application.isPlaying && !forceFull) { fullJob = System.Threading.Tasks.Task.Run(work); return; }
        var r = work(); lightAll = r.Item1; LightTexture.SetPixels32(r.Item2); LightTexture.Apply(false);
    }
    // the worker's full pass is ready: on screen with it (true when it was taken in)
    bool TakeFull()
    {
        if (fullJob == null || !fullJob.IsCompleted) return false;
        var job = fullJob; fullJob = null;
        if (job.IsFaulted) { Debug.LogWarning("DotMapLights: " + job.Exception); dirty = true; extraMoved = true; return true; }
        lightAll = job.Result.light; LightTexture.SetPixels32(job.Result.px); LightTexture.Apply(false);
        if (atmosphere != null) { atmosphere.lightMap = LightMap; atmosphere.LightsChanged(); atmosphere.Apply(); }
        return true;
    }

    // recompute around the boxes in `changed` (x0, y0, x1, y1 half-open, already the union of old and new); false: too big
    bool Local(int cx0, int cy0, int cx1, int cy1, int rIn)
    {
        // R: the farthest any light reaches (a window can first cross up to 16 px of its own facade, 48 on the castle);
        // rIn: how far the pixels that can change lie from the change (a house switched: its own lights' reach; a moved
        // object shades every light: R). Same light map as a full pass (checked), with far fewer sources worked out.
        int W = mapW, H = mapH, R = (int)DotMapMaker.LightLen + 2 + 48;
        rIn = Mathf.Min(R, rIn);
        cx0 = Mathf.Max(0, cx0 - 1); cy0 = Mathf.Max(0, cy0 - 1); cx1 = Mathf.Min(W, cx1 + 1); cy1 = Mathf.Min(H, cy1 + 1);
        if (cx1 <= cx0 || cy1 <= cy0) return true;
        // 1. the scene inside the changed boxes again: ground, then every object touching them in draw order, then extras
        for (int y = cy0; y < cy1; y++) for (int x = cx0; x < cx1; x++) { int i = y * W + x; occAll[i] = terrainOcc[i]; topAll[i] = 0; }
        var cand = new List<int>();
        for (int gy = cy0 / Cell; gy <= (cy1 - 1) / Cell; gy++) for (int gx = cx0 / Cell; gx <= (cx1 - 1) / Cell; gx++)
        { var l = fixedCells[gy * cellsW + gx]; if (l != null) cand.AddRange(l); }
        for (int k = 0; k < srcs.Count; k++) if (!srcs[k].fixedBox) cand.Add(k);
        cand.Sort();
        int last = -1;
        foreach (int k in cand)
        {
            if (k == last) continue; last = k;
            var s = srcs[k];
            if (!Box(s, out int bx, out int by)) continue;
            if (bx >= cx1 || by >= cy1 || bx + s.w <= cx0 || by + s.h <= cy0) continue;
            Raster(s, bx, by, cx0, cy0, cx1, cy1);
        }
        foreach (var o in extra) if (o != null && o.isActiveAndEnabled) Rasterize(o, occAll, W, H);   // unchanged ones: same pixels again
        // 2. light: pixels within R of the change, from a window R + 2 wider
        int ix0 = Mathf.Max(0, cx0 - rIn - 1), iy0 = Mathf.Max(0, cy0 - rIn - 1), ix1 = Mathf.Min(W, cx1 + rIn + 1), iy1 = Mathf.Min(H, cy1 + rIn + 1);
        int wx0 = Mathf.Max(0, ix0 - R - 2), wy0 = Mathf.Max(0, iy0 - R - 2), wx1 = Mathf.Min(W, ix1 + R + 2), wy1 = Mathf.Min(H, iy1 + R + 2);
        int ww = wx1 - wx0, wh = wy1 - wy0;
        if ((long)ww * wh > (long)W * H / 3) return false;   // most of the map: the full pass is as quick
        if (lastGpu)   // on the GPU: the occluders there again, then the light in the pixels to redo from the sources reaching them
        {
            var near = new List<double[]>();
            foreach (var e in Emitters(new RectInt(ix0, iy0, ix1 - ix0, iy1 - iy0)))
            {
                int re = Reach(e) + 1;
                if (e[1] < ix0 - re || e[1] >= ix1 + re || e[2] < iy0 - re || e[2] >= iy1 + re) continue;
                near.Add(e);
            }
            g.SetOcc(occAll, topAll, near, cx0, cy0, cx1, cy1);
            g.Render(near, occAll, topAll, new RectInt(ix0, iy0, ix1 - ix0, iy1 - iy0));
            return true;
        }
        var occW = new byte[ww * wh]; var topW = new int[ww * wh];
        for (int y = 0; y < wh; y++) { System.Array.Copy(occAll, (wy0 + y) * W + wx0, occW, y * ww, ww); System.Array.Copy(topAll, (wy0 + y) * W + wx0, topW, y * ww, ww); }
        var emW = new List<double[]>();
        foreach (var e in Emitters(new RectInt(ix0, iy0, ix1 - ix0, iy1 - iy0)))
        {
            int re = Reach(e) + 1;   // (only a source whose light reaches the pixels to redo)
            if (e[1] < ix0 - re || e[1] >= ix1 + re || e[2] < iy0 - re || e[2] >= iy1 + re) continue;
            emW.Add(new[] { e[0], e[1] - wx0, e[2] - wy0, e[3], e[4], e[5], e[6], e[7] - wx0, e[8] - wy0, e[9] - wx0, e[10] - wy0, e[11] });
        }
        var Iw = DotMapMaker.ComputeLightMap(ww, wh, emW, occW, topW);
        int bw = ix1 - ix0, bh = iy1 - iy0; var block = new Color32[bw * bh];
        for (int y = iy0; y < iy1; y++) for (int x = ix0; x < ix1; x++)
        {
            double v = Iw[(y - wy0) * ww + (x - wx0)]; lightAll[y * W + x] = v;
            block[(iy1 - 1 - y) * bw + (x - ix0)] = new Color32(255, 192, 112, (byte)(int)(v * 255));
        }
        LightTexture.SetPixels32(ix0, H - iy1, bw, bh, block); LightTexture.Apply(false);
        return true;
    }

    /// <summary>The light map as numbers (0..1 per map pixel, top row first), for checks (read back from the GPU).</summary>
    public double[] LightValues => lastGpu && g != null ? g.Read() : lightAll;

    public void Recompute()
    {
        if (terrainOcc == null) return;
        if (fullJob != null) { fullJob.Wait(); TakeFull(); }   // (asked for at once, e.g. a check: the worker's pass first)
        var t0 = System.Diagnostics.Stopwatch.StartNew();
        int W = mapW, H = mapH;
        bool done = false; LastWasLocal = false;
        if (!forceFull && occAll != null && !extraMoved && UseGpu == lastGpu && !(lastGpu && (g == null || g.Lost)))
        {
            // the union of every moved object's old and new box
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue; bool any = false;
            foreach (var s in movable)
            {
                bool on = Box(s, out int bx, out int by);
                if (on == s.boxOn && (!on || (bx == s.boxX && by == s.boxY))) continue;
                if (s.boxOn) { x0 = Mathf.Min(x0, s.boxX); y0 = Mathf.Min(y0, s.boxY); x1 = Mathf.Max(x1, s.boxX + s.w); y1 = Mathf.Max(y1, s.boxY + s.h); }
                if (on) { x0 = Mathf.Min(x0, bx); y0 = Mathf.Min(y0, by); x1 = Mathf.Max(x1, bx + s.w); y1 = Mathf.Max(y1, by + s.h); }
                s.boxOn = on; s.boxX = bx; s.boxY = by; any = true;
            }
            // what moved first (it may change the occluders the others read), then each group of houses switched on or
            // off, with their own lights' reach; together most of the map: the full pass
            FlushPend();
            int R = (int)DotMapMaker.LightLen + 2 + 48; long area = 0;
            if (x0 < x1) area += (long)(x1 - x0 + 4 * R + 8) * (y1 - y0 + 4 * R + 8);
            foreach (var p in pendList) { int r = Mathf.Min(R, p[4]) + R + 4; area += (long)(p[2] - p[0] + 2 * r) * (p[3] - p[1] + 2 * r); any = true; }
            done = true;
            if (area > (long)W * H / 3) done = false;
            else
            {
                if (x0 < x1) done = Local(x0, y0, x1, y1, int.MaxValue);
                foreach (var p in pendList) { if (!done) break; done = Local(p[0], p[1], p[2], p[3], p[4]); }
            }
            LastWasLocal = done;
        }
        if (!done) Full();
        extraMoved = false; pendX0 = pendY0 = int.MaxValue; pendX1 = pendY1 = int.MinValue; pendR = 0; pendList.Clear();
        if (atmosphere != null && fullJob == null) { atmosphere.lightMap = LightMap; atmosphere.LightsChanged(); atmosphere.Apply(); }
        dirty = false; lastTime = Time.realtimeSinceStartup; Recomputes++;
        LastMs = (float)t0.Elapsed.TotalMilliseconds;
    }
    bool extraMoved;

    // an extra occluder's sprite pixels, in this map's pixel grid
    void Rasterize(DotMapLightOccluder o, byte[] occ, int W, int H)
    {
        var sr = o.GetComponent<SpriteRenderer>(); var sp = sr.sprite; if (sp == null || !sr.enabled) return;
        byte code = o.likeTree ? (byte)1 : (byte)2;
        var b = sr.bounds;
        Vector3 lo = transform.InverseTransformPoint(b.min), hi = transform.InverseTransformPoint(b.max);
        int x0 = Mathf.FloorToInt(Mathf.Min(lo.x, hi.x) + W / 2f), x1 = Mathf.CeilToInt(Mathf.Max(lo.x, hi.x) + W / 2f);
        int y0 = Mathf.FloorToInt(H / 2f - Mathf.Max(lo.y, hi.y)), y1 = Mathf.CeilToInt(H / 2f - Mathf.Min(lo.y, hi.y));
        var tex = sp.texture; bool readable = tex != null && tex.isReadable; var r = sp.textureRect;
        for (int y = Mathf.Max(0, y0); y < Mathf.Min(H, y1); y++)
            for (int x = Mathf.Max(0, x0); x < Mathf.Min(W, x1); x++)
            {
                if (readable)
                {
                    float u = (x + 0.5f - x0) / Mathf.Max(1, x1 - x0), v = 1f - (y + 0.5f - y0) / Mathf.Max(1, y1 - y0);
                    if (sr.flipX) u = 1 - u; if (sr.flipY) v = 1 - v;
                    var c = tex.GetPixel((int)(r.x + u * r.width), (int)(r.y + v * r.height));
                    if (c.a < 0.5f) continue;
                }
                occ[y * W + x] = code;
            }
    }
}
