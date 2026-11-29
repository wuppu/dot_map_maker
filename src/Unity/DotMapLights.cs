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
    public bool live = true;
    [Tooltip("다시 계산하는 최소 간격(초). 계산 한 번에 수~수십 ms가 걸려요")] public float minInterval = 0.1f;
    public DotMapAtmosphere atmosphere;

    public Texture2D LightTexture { get; private set; }

    void OnDestroy()   // the texture is not an asset: free it with the map
    {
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
        mapW = w; mapH = h; srcs.Clear(); staticEmit.Clear();
        terrainOcc = new byte[w * h];
        if (terrainOccTex != null && terrainOccTex.isReadable)
        {
            var tp = terrainOccTex.GetPixels32();
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) terrainOcc[y * w + x] = Code(tp[(h - 1 - y) * w + x]);
        }
        Color32[] ap = null; int aw = 0, ah = 0;
        if (objectsOcc != null && objectsOcc.isReadable) { ap = objectsOcc.GetPixels32(); aw = objectsOcc.width; ah = objectsOcc.height; }
        Color32[] cp = null; int cw = 0, ch = 0;
        if (atlas != null && atlas.isReadable) { cp = atlas.GetPixels32(); cw = atlas.width; ch = atlas.height; }
        var byOrder = new Dictionary<int, Src>();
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
        foreach (var o in objects)
            Cut(new Src { obj = o, tr = o.transform, w = o.boxSize.x, h = o.boxSize.y, order = o.order, footInBox = o.footInBox }, o.atlasPos);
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
        if (LightTexture == null || LightTexture.width != w || LightTexture.height != h)
        {
            LightTexture = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "DotMap live lights", hideFlags = HideFlags.DontSave };
        }
        movable.Clear(); emitting.Clear();
        foreach (var s in srcs)
        {
            if (s.tr != null) { s.lastPos = s.tr.localPosition; s.lastActive = s.tr.gameObject.activeInHierarchy; movable.Add(s); }
            if (s.emit.Count > 0) emitting.Add(s);
        }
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

    void LateUpdate()
    {
        if (!live || terrainOcc == null) return;
        foreach (var s in movable)   // merged trees never move: only objects with a transform are watched
        {
            if (s.tr == null) continue;
            bool act = s.tr.gameObject.activeInHierarchy; var p = s.tr.localPosition;
            if (act != s.lastActive || p != s.lastPos) { s.lastActive = act; s.lastPos = p; dirty = true; }
        }
        foreach (var o in extra)
        {
            if (o == null) continue;
            var sr = o.GetComponent<SpriteRenderer>(); bool act = o.isActiveAndEnabled && sr.enabled;
            if (o.transform.position != o.lastPos || sr.sprite != o.lastSprite || act != o.lastActive) { o.lastPos = o.transform.position; o.lastSprite = sr.sprite; o.lastActive = act; dirty = true; extraMoved = true; }
        }
        float now = Time.realtimeSinceStartup;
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
        if (s.tr == null || !s.tr.gameObject.activeInHierarchy) return false;
        var p = s.tr.localPosition;
        bx = Mathf.RoundToInt(p.x + mapW / 2f); by = Mathf.RoundToInt(mapH / 2f - p.y - s.h);
        return true;
    }

    // draw one object's occluder / cover pixels, clipped to [x0, x1) x [y0, y1)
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
    List<double[]> Emitters()
    {
        int W = mapW, H = mapH;
        var em = new List<double[]>(staticEmit);
        var placed = new List<double[]>();
        foreach (var s in emitting)
        {
            if (!Box(s, out int bx, out int by)) continue;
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

    void Full()
    {
        int W = mapW, H = mapH;
        occAll = (byte[])terrainOcc.Clone(); topAll = new int[W * H];
        foreach (var s in srcs) if (Box(s, out int bx, out int by)) { Raster(s, bx, by, 0, 0, W, H); s.boxX = bx; s.boxY = by; s.boxOn = true; } else s.boxOn = false;
        foreach (var o in extra) if (o != null && o.isActiveAndEnabled) Rasterize(o, occAll, W, H);
        lightAll = DotMapMaker.ComputeLightMap(W, H, Emitters(), occAll);
        var px = new Color32[W * H];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            px[(H - 1 - y) * W + x] = new Color32(255, 192, 112, (byte)(int)(lightAll[y * W + x] * 255));   // warm light, alpha = intensity (like lake_map_lights_1x)
        LightTexture.SetPixels32(px); LightTexture.Apply(false);
    }

    // recompute around the boxes in `changed` (x0, y0, x1, y1 half-open, already the union of old and new); false: too big
    bool Local(int cx0, int cy0, int cx1, int cy1)
    {
        int W = mapW, H = mapH, R = (int)DotMapMaker.LightLen + 2 + 16;   // a window's light can first cross up to 16 px of its own facade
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
        int ix0 = Mathf.Max(0, cx0 - R - 1), iy0 = Mathf.Max(0, cy0 - R - 1), ix1 = Mathf.Min(W, cx1 + R + 1), iy1 = Mathf.Min(H, cy1 + R + 1);
        int wx0 = Mathf.Max(0, ix0 - R - 2), wy0 = Mathf.Max(0, iy0 - R - 2), wx1 = Mathf.Min(W, ix1 + R + 2), wy1 = Mathf.Min(H, iy1 + R + 2);
        int ww = wx1 - wx0, wh = wy1 - wy0;
        if ((long)ww * wh > (long)W * H / 3) return false;   // most of the map: the full pass is as quick
        var occW = new byte[ww * wh];
        for (int y = 0; y < wh; y++) System.Array.Copy(occAll, (wy0 + y) * W + wx0, occW, y * ww, ww);
        var emW = new List<double[]>();
        foreach (var e in Emitters())
        {
            if (e[1] < wx0 - 1 || e[1] >= wx1 + 1 || e[2] < wy0 - 1 || e[2] >= wy1 + 1) continue;   // too far to reach the middle
            emW.Add(new[] { e[0], e[1] - wx0, e[2] - wy0, e[3], e[4], e[5], e[6], e[7] - wx0, e[8] - wy0, e[9] - wx0, e[10] - wy0, e[11] });
        }
        var Iw = DotMapMaker.ComputeLightMap(ww, wh, emW, occW);
        int bw = ix1 - ix0, bh = iy1 - iy0; var block = new Color32[bw * bh];
        for (int y = iy0; y < iy1; y++) for (int x = ix0; x < ix1; x++)
        {
            double v = Iw[(y - wy0) * ww + (x - wx0)]; lightAll[y * W + x] = v;
            block[(iy1 - 1 - y) * bw + (x - ix0)] = new Color32(255, 192, 112, (byte)(int)(v * 255));
        }
        LightTexture.SetPixels32(ix0, H - iy1, bw, bh, block); LightTexture.Apply(false);
        return true;
    }

    /// <summary>The light map as numbers (0..1 per map pixel, top row first), for checks.</summary>
    public double[] LightValues => lightAll;

    public void Recompute()
    {
        if (terrainOcc == null) return;
        var t0 = System.Diagnostics.Stopwatch.StartNew();
        int W = mapW, H = mapH;
        bool done = false; LastWasLocal = false;
        if (!forceFull && occAll != null && !extraMoved)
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
            done = !any || Local(x0, y0, x1, y1);
            LastWasLocal = done;
        }
        if (!done) Full();
        extraMoved = false;
        if (atmosphere != null) { atmosphere.lightMap = LightTexture; atmosphere.Apply(); }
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
