using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

// The parts of the map that belong to objects but lie on the ground follow the objects (user choice: every object a
// whole thing of its own): when a building or tree is moved or hidden, its drop shadow, its reflection on the water and
// the clump outline round it go with it, the forest's depth shade and the tree tops in the water mask change with it.
// On the map root (DotMapLayers.Build, from DotMapCompose's layer_live_* files). It watches the objects that have a
// transform (buildings; trees when not merged) and works the picture out again only around what changed, with the
// generator's own rules as DotMapCompose repeats them (objects in draw order over the ground with its bridges and
// courts, outline, shade, the map's palette), then updates those pixels of the terrain, roads, outline, object atlas
// and water mask textures. Untouched it does nothing: the map as made stays. Recompute(whole map) with nothing moved
// gives the map as made (checked). Works in the Editor outside Play mode too (like DotMapLights): it writes into the
// textures it was given, so a map built from imported assets must hand it copies (DotMapLayers.LiveCopies).
[ExecuteAlways]
public class DotMapLiveGround : MonoBehaviour
{
    public bool live = true;
    public int Recomputes { get; private set; }
    public float LastMs { get; private set; }
    public RectInt LastRect { get; private set; }

    const int Cell = 32;
    int W, H;
    int[] gi; byte[] kind, flags;
    List<int> master; readonly Dictionary<int, int> pmap = new Dictionary<int, int>(); readonly List<int>[] centres = new List<int>[3];
    HashSet<int> castle, bld, lamp, sprite; int water3;
    Texture2D terrain, terrainSunless, roads, roadsSunless, outline, atlas, waterMask;

    class O
    {
        public int id, x, y, w, h, x0, y0, ax, ay;   // current box, box as made, atlas place
        public int[] raw; public bool[] mask; public bool tree, bldLike, isBld, active = true;
        public int refl, shadow, sox, soy, sfy, sw, sh, fx, fy;   // relative to the box (sox, soy, fx, fy)
        public Transform tr; public Vector3 lastPos; public bool lastActive;
        public RectInt infl;
    }
    readonly List<O> objs = new List<O>(); readonly List<O> movable = new List<O>();
    List<O>[] cells; int cellsW, cellsH;
    // shown within the map: every object up to the map root is on (the root itself may be off: a map built a little each
    // frame stays hidden until it is whole, DotMapLayers.BuildStepped, and its objects must not count as hidden)
    bool ActiveInMap(Transform t) { for (; t != null && t != transform; t = t.parent) if (!t.gameObject.activeSelf) return false; return true; }
    Vector3 MapPos(Transform t) { return t.parent == transform ? t.localPosition : transform.InverseTransformPoint(t.position); }

    // The tables are worked out on a worker thread (user: no stop when a new map comes in; about 0.5 s on a 4x map): Init
    // takes the pictures' pixels and where the movable objects stand now on the main thread, the rest waits for nothing;
    // LateUpdate starts watching once it is done (a move meanwhile is seen then: the positions were taken here), and
    // Recompute waits for it.
    System.Threading.Tasks.Task initJob;
    void JoinInit()
    {
        if (initJob == null) return;
        var j = initJob; initJob = null;
        try { j.Wait(); } catch (Exception ex) { Debug.LogWarning("DotMapLiveGround: " + ex); objs.Clear(); movable.Clear(); }
    }
    public void Init(DotMapLayers.Layers L, List<DotMapLayers.Entry> entries, DotMapObject[] movers)
    {
        JoinInit();
        W = L.liveGround.width; H = L.liveGround.height;
        terrain = L.terrain; terrainSunless = L.terrainSunless; roads = L.roads; roadsSunless = L.roadsSunless; outline = L.outline; atlas = L.atlas; waterMask = L.waterMask;
        var pg = L.liveGround.GetPixels32(); var pi = L.liveInfo.GetPixels32(); var pr = L.liveRaw.GetPixels32(); int rawW = L.liveRaw.width, rawH = L.liveRaw.height;
        var byOrder = new Dictionary<int, (Transform tr, Vector3 pos, bool active)>();
        if (movers != null) foreach (var m in movers) if (m != null) byOrder[m.order] = (m.transform, MapPos(m.transform), ActiveInMap(m.transform));
        string csv = L.liveCsv;
        initJob = System.Threading.Tasks.Task.Run(() => Parse(pg, pi, pr, rawW, rawH, csv, entries, byOrder));
    }
    void Parse(Color32[] pg, Color32[] pi, Color32[] pr, int rawW, int rawH, string csv, List<DotMapLayers.Entry> entries, Dictionary<int, (Transform tr, Vector3 pos, bool active)> byOrder)
    {
        gi = ReadArgb(pg, W, H); var info = ReadArgb(pi, W, H); kind = new byte[W * H]; flags = new byte[W * H];
        for (int i = 0; i < W * H; i++) { kind[i] = (byte)((info[i] >> 16) & 255); flags[i] = (byte)((info[i] >> 8) & 255); }
        var raw = ReadArgb(pr, rawW, rawH);
        // the table: palette, sets, objects
        var meta = new Dictionary<int, string[]>(); var masks = new Dictionary<int, string>();
        foreach (var line0 in csv.Split('\n'))
        {
            string line = line0.Trim(); if (line.Length == 0 || line[0] == '#') continue;
            var f = line.Split(',');
            switch (f[0])
            {
                case "master": master = Cols(f); break;
                case "map": for (int k = 1; k < f.Length; k++) { var kv = f[k].Split(':'); pmap[Hex(kv[0])] = Hex(kv[1]); } break;
                case "centres0": case "centres1": case "centres2": { var c = Cols(f); centres[f[0][7] - '0'] = c.Count > 0 ? c : null; break; }
                case "castle": castle = new HashSet<int>(Cols(f)); break;
                case "bld": bld = new HashSet<int>(Cols(f)); break;
                case "lamp": lamp = new HashSet<int>(Cols(f)); break;
                case "sprite": sprite = new HashSet<int>(Cols(f)); break;
                case "water3": water3 = Hex(f[1]); break;
                case "obj": meta[int.Parse(f[1])] = f; break;
                case "mask": masks[int.Parse(f[1])] = f[2]; break;
            }
        }
        foreach (var e in entries)
        {
            if (!meta.TryGetValue(e.order, out var f)) continue;
            var o = new O
            {
                id = e.order, x = e.x, y = e.y, w = e.w, h = e.h, x0 = e.x, y0 = e.y, ax = e.atlasX, ay = e.atlasY, tree = e.kind == "tree",
                isBld = e.kind == "building", bldLike = e.kind == "building" || e.kind == "lamp",
                refl = Hex(f[2]), shadow = int.Parse(f[3]), sox = int.Parse(f[4]), soy = int.Parse(f[5]), sfy = int.Parse(f[6]), sw = int.Parse(f[7]), sh = int.Parse(f[8]), fx = int.Parse(f[9]), fy = int.Parse(f[10]),
            };
            o.raw = new int[o.w * o.h];
            for (int yy = 0; yy < o.h; yy++) for (int xx = 0; xx < o.w; xx++) o.raw[yy * o.w + xx] = raw[(o.ay + yy) * rawW + o.ax + xx];
            if (masks.TryGetValue(e.order, out var mk)) o.mask = Mask(mk, o.sw * o.sh);   // part of its sprite lies off the map: its whole shape, for the shadow and reflection
            if (byOrder.TryGetValue(e.order, out var mo)) { o.tr = mo.tr; o.lastPos = mo.pos; o.lastActive = mo.active; o.active = o.lastActive; movable.Add(o); }
            objs.Add(o);
        }
        // objects wholly off the map (no box, not in the table) whose shadow or reflection falls on it: fixed
        var have = new HashSet<int>(); foreach (var o in objs) have.Add(o.id);
        foreach (var kv in meta)
        {
            if (have.Contains(kv.Key) || !masks.TryGetValue(kv.Key, out var mk)) continue; var f = kv.Value;
            var o = new O { id = kv.Key, raw = new int[0], refl = Hex(f[2]), shadow = int.Parse(f[3]), sox = int.Parse(f[4]), soy = int.Parse(f[5]), sfy = int.Parse(f[6]),
                            sw = int.Parse(f[7]), sh = int.Parse(f[8]), fx = int.Parse(f[9]), fy = int.Parse(f[10]) };
            o.mask = Mask(mk, o.sw * o.sh);
            objs.Add(o);
        }
        objs.Sort((a, b) => a.id.CompareTo(b.id));   // (ids are unique)
        cellsW = (W + Cell - 1) / Cell; cellsH = (H + Cell - 1) / Cell; cells = new List<O>[cellsW * cellsH];
        foreach (var o in objs) { o.infl = Influence(o); AddCells(o); }
    }
    // a mask line's hex digits, 4 pixels each (the high bit first)
    static bool[] Mask(string mk, int n)
    {
        var m = new bool[n];
        for (int k = 0; k < n; k++) { char c = mk[k >> 2]; int v = c <= '9' ? c - '0' : (c | 32) - 'a' + 10; m[k] = (v & (8 >> (k & 3))) != 0; }
        return m;
    }
    static List<int> Cols(string[] f) { var l = new List<int>(); for (int k = 1; k < f.Length; k++) if (f[k].Length > 0) l.Add(Hex(f[k])); return l; }
    static int Hex(string s) { return unchecked((int)uint.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture)); }
    static int[] ReadArgb(Color32[] p, int w, int h)
    {
        var o = new int[w * h];
        for (int y = 0; y < h; y++) { int row = (h - 1 - y) * w; for (int x = 0; x < w; x++) { var c = p[row + x]; o[y * w + x] = c.a == 0 ? 0 : (c.a << 24) | (c.r << 16) | (c.g << 8) | c.b; } }   // (clear is 0: an import with alphaIsTransparency fills clear pixels with colour)
        return o;
    }

    static int ShadowOf(O o) { return o.shadow == 1 ? DotMapMaker.CastleShadow : o.shadow == 2 ? DotMapMaker.MineShadow : DotMapMaker.ObjShadow; }
    // where an object can change the picture: its box, its shadow (right and down) and its reflection (down to its foot row's mirror)
    RectInt Influence(O o)
    {
        int m = ShadowOf(o) + 5;
        int x0 = o.x, y0 = o.y, x1 = o.x + o.w + m, y1 = Math.Max(o.y + o.h + m, o.y + o.fy + o.sfy + 2) + 5;
        if (o.w == 0) { x0 = o.sox; y0 = o.soy; x1 = o.sox + o.sw + m; y1 = Math.Max(o.soy + o.sh + m, o.fy + o.sfy + 2) + 5; }   // (wholly off the map)
        return new RectInt(x0, y0, x1 - x0, y1 - y0);
    }
    void AddCells(O o) { Cells(o.infl, (c) => { if (cells[c] == null) cells[c] = new List<O>(); cells[c].Add(o); }); }
    void RemoveCells(O o) { Cells(o.infl, (c) => cells[c]?.Remove(o)); }
    void Cells(RectInt r, Action<int> a)
    {
        int gx0 = Math.Max(0, r.xMin / Cell), gy0 = Math.Max(0, r.yMin / Cell), gx1 = Math.Min(cellsW - 1, (r.xMax - 1) / Cell), gy1 = Math.Min(cellsH - 1, (r.yMax - 1) / Cell);
        for (int gy = gy0; gy <= gy1; gy++) for (int gx = gx0; gx <= gx1; gx++) a(gy * cellsW + gx);
    }

    void LateUpdate()
    {
        if (initJob != null) { if (!initJob.IsCompleted) return; JoinInit(); }
        if (!live || objs.Count == 0) return;
        bool any = false; int dx0 = int.MaxValue, dy0 = int.MaxValue, dx1 = int.MinValue, dy1 = int.MinValue;
        void Grow(RectInt r) { dx0 = Math.Min(dx0, r.xMin); dy0 = Math.Min(dy0, r.yMin); dx1 = Math.Max(dx1, r.xMax); dy1 = Math.Max(dy1, r.yMax); any = true; }
        foreach (var o in movable)
        {
            if (o.tr == null) continue;
            bool act = ActiveInMap(o.tr); var p = MapPos(o.tr);
            if (act == o.lastActive && p == o.lastPos) continue;
            o.lastActive = act; o.lastPos = p;
            int nx = Mathf.RoundToInt(p.x + W / 2f), ny = Mathf.RoundToInt(H / 2f - p.y - o.h);
            if (act == o.active && nx == o.x && ny == o.y) continue;   // (less than a pixel)
            Grow(o.infl); RemoveCells(o);
            o.x = nx; o.y = ny; o.active = act; o.infl = Influence(o);
            AddCells(o); Grow(o.infl);
        }
        if (any) Recompute(new RectInt(dx0 - 1, dy0 - 1, dx1 - dx0 + 2, dy1 - dy0 + 2));
    }

    // ---- the picture worked out again in a window ----
    // D: the pixels whose ground, outline or object cover may change; the forest shade and the sunless ground reach
    // 8 px further (A, written back); everything is worked out over A + 10 (B), so A comes out exact.
    public void Recompute(RectInt d)
    {
        JoinInit();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var full = new RectInt(0, 0, W, H);
        var A = Clip(Expand(d, 8), full); if (A.width <= 0 || A.height <= 0) return;
        var B = Clip(Expand(A, 10), full);
        int bw = B.width, bh = B.height, bx = B.xMin, by = B.yMin, n = bw * bh;
        var px = new int[n]; var g = new int[n]; var st = new bool[n]; var tm = new bool[n]; var ss = new bool[n]; var oid = new O[n];
        for (int y = 0; y < bh; y++) for (int x = 0; x < bw; x++)
        {
            int i = (by + y) * W + bx + x, j = y * bw + x;
            px[j] = gi[i]; g[j] = gi[i]; st[j] = (flags[i] & DotMapCompose.FlagGround) != 0;
        }
        // the objects that reach B, in draw order
        var list = new List<O>(); var seen = new HashSet<O>();
        Cells(B, c => { if (cells[c] != null) foreach (var o in cells[c]) if (o.active && seen.Add(o) && o.infl.Overlaps(B)) list.Add(o); });
        list.Sort((a, b) => a.id.CompareTo(b.id));
        foreach (var o in list) Stamp(o, B, px, g, st, tm, ss, oid);
        // outline round the clumps (rings on open ground next to an object or a court, never from a bridge)
        var ring = new int[n]; var src = (int[])px.Clone();
        for (int y = 0; y < bh; y++) for (int x = 0; x < bw; x++)
        {
            int j = y * bw + x; if (st[j]) continue;
            for (int k = 0; k < 4; k++)
            {
                if ((k == 0 && x == 0) || (k == 1 && x == bw - 1) || (k == 2 && y == 0) || (k == 3 && y == bh - 1)) continue;   // (B's edge is 10 px out of A, or the map's edge)
                int q = k == 0 ? j - 1 : k == 1 ? j + 1 : k == 2 ? j - bw : j + bw;
                int fq = flags[(by + q / bw) * W + bx + q % bw];   // (a bridge carries no outline; a deck pixel laid under an object outlines that object)
                if (!st[q] || (fq & DotMapCompose.FlagBridge) != 0 && (oid[q] == null || (fq & DotMapCompose.FlagBridgeDrawn) != 0)) continue;
                int rc = DotMapMaker.Mul(src[q], 0.42), under = DotMapMaker.Mul(src[j], 0.55);
                if (DotMapMaker.R(rc) * 30 + DotMapMaker.G(rc) * 59 + DotMapMaker.B(rc) * 11 > DotMapMaker.R(under) * 30 + DotMapMaker.G(under) * 59 + DotMapMaker.B(under) * 11) rc = under;
                px[j] = Nearest(rc); ring[j] = px[j]; ss[j] = false;
                break;
            }
        }
        // the forest's depth shade (chessboard distance to the nearest pixel that is not a tree top; the map's top and left edges count as one)
        const int INF = 9999; var dist = new int[n]; var shadeK = new double[n];
        for (int j = 0; j < n; j++) dist[j] = tm[j] ? INF : 0;
        for (int y = 0; y < bh; y++) for (int x = 0; x < bw; x++) { int j = y * bw + x; if (dist[j] == 0) continue; int dd = INF; if (x > 0) dd = Math.Min(dd, dist[j - 1] + 1); if (y > 0) dd = Math.Min(dd, dist[j - bw] + 1); if (x > 0 && y > 0) dd = Math.Min(dd, dist[j - bw - 1] + 1); if (x < bw - 1 && y > 0) dd = Math.Min(dd, dist[j - bw + 1] + 1); if (bx + x == 0 || by + y == 0) dd = Math.Min(dd, 1); dist[j] = dd; }
        for (int y = bh - 1; y >= 0; y--) for (int x = bw - 1; x >= 0; x--) { int j = y * bw + x; if (dist[j] == 0) continue; int dd = dist[j]; if (x < bw - 1) dd = Math.Min(dd, dist[j + 1] + 1); if (y < bh - 1) dd = Math.Min(dd, dist[j + bw] + 1); if (x < bw - 1 && y < bh - 1) dd = Math.Min(dd, dist[j + bw + 1] + 1); if (x > 0 && y < bh - 1) dd = Math.Min(dd, dist[j + bw - 1] + 1); dist[j] = dd; }
        for (int j = 0; j < n; j++) { if (!tm[j] || dist[j] <= 2) continue; double k = 1 - Math.Min(DotMapMaker.InnerShadeMax, (dist[j] - 2) * 0.06); shadeK[j] = k; px[j] = DotMapMaker.Lift(px[j], k); }
        // the palette as the map was made
        var vis = new int[n];
        for (int j = 0; j < n; j++)
        {
            int c = px[j], fb = oid[j] != null ? (oid[j].tree ? 1 : 2) : 0;
            vis[j] = MapAs(c, fb);
            int i = (by + j / bw) * W + bx + j % bw;
            if ((flags[i] & DotMapCompose.FlagBridgeRefl) != 0 && !st[j] && kind[i] == 1) vis[j] = water3;
        }
        // ---- write A back ----
        int aw = A.width, ah = A.height; int an = aw * ah;
        var oGround = new Color32[an]; var oSun = new Color32[an]; var oRoad = new Color32[an]; var oRoadSun = new Color32[an]; var oRing = new Color32[an];
        var oWater = new Color32[an * 4];
        Color32 C32(int c) => new Color32((byte)(c >> 16), (byte)(c >> 8), (byte)c, (byte)((uint)c >> 24));
        for (int y = 0; y < ah; y++) for (int x = 0; x < aw; x++)
        {
            int mx = A.xMin + x, my = A.yMin + y, i = my * W + mx, j = (my - by) * bw + mx - bx;
            int gc = MapAs(g[j], 0);
            if ((flags[i] & DotMapCompose.FlagBridgeRefl) != 0 && kind[i] == 1 && (flags[i] & DotMapCompose.FlagGround) == 0) gc = water3;
            if (!st[j] && ring[j] == 0) gc = vis[j];
            int sun = gc;
            if (ss[j] && !st[j])
            {
                bool found = false;
                for (int rr = 1; rr <= 8 && !found; rr++)
                    for (int dy = -rr; dy <= rr && !found; dy++) for (int dx = -rr; dx <= rr; dx++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != rr) continue;
                        int nx = mx + dx, ny = my + dy; if (nx < 0 || ny < 0 || nx >= W || ny >= H) continue;
                        int q = (ny - by) * bw + nx - bx; if (ss[q] || st[q] || ring[q] != 0 || kind[ny * W + nx] != kind[i]) continue;   // (never an outline ring: SunlessGround)
                        sun = vis[q]; found = true; break;
                    }
            }
            int o = (ah - 1 - y) * aw + x;   // textures: bottom row first
            oGround[o] = C32(gc); oSun[o] = C32(sun);
            bool road = (flags[i] & DotMapCompose.FlagRoadEdge) != 0 || (kind[i] == 3 && (flags[i] & DotMapCompose.FlagGround) == 0);
            oRoad[o] = road ? C32(gc) : new Color32(0, 0, 0, 0); oRoadSun[o] = road ? C32(sun) : new Color32(0, 0, 0, 0);
            oRing[o] = ring[j] != 0 ? C32(vis[j]) : new Color32(0, 0, 0, 0);
            bool water = kind[i] == 1 && !st[j], top = st[j] && tm[j];
            var wc = water ? new Color32(255, 255, 255, 255) : top ? new Color32(0, 255, 0, 255) : new Color32(0, 0, 0, 255);
            int wo = (ah * 2 - 1 - y * 2) * aw * 2 + x * 2; oWater[wo] = oWater[wo + 1] = wc; wo -= aw * 2; oWater[wo] = oWater[wo + 1] = wc;
        }
        Upload(terrain, A.xMin, A.yMin, aw, ah, oGround); Upload(terrainSunless, A.xMin, A.yMin, aw, ah, oSun);
        Upload(roads, A.xMin, A.yMin, aw, ah, oRoad); Upload(roadsSunless, A.xMin, A.yMin, aw, ah, oRoadSun);
        Upload(outline, A.xMin, A.yMin, aw, ah, oRing);
        Upload(waterMask, A.xMin * 2, A.yMin * 2, aw * 2, ah * 2, oWater);
        // every object's own pixels inside A: its raw colours, the shade of the canopy where it is a tree, the palette
        foreach (var o in list)
        {
            int x0 = Math.Max(A.xMin, o.x), y0 = Math.Max(A.yMin, o.y), x1 = Math.Min(A.xMax, o.x + o.w), y1 = Math.Min(A.yMax, o.y + o.h);
            if (x1 <= x0 || y1 <= y0) continue;
            int ow = x1 - x0, oh = y1 - y0; var pix = new Color32[ow * oh]; bool change = false;
            for (int yy = 0; yy < oh; yy++) for (int xx = 0; xx < ow; xx++)
            {
                int c = o.raw[(y0 + yy - o.y) * o.w + x0 + xx - o.x]; if (c == 0) continue;
                int j = (y0 + yy - by) * bw + x0 + xx - bx;
                if (o.tree && shadeK[j] > 0) c = DotMapMaker.Lift(c, shadeK[j]);
                pix[(oh - 1 - yy) * ow + xx] = C32(MapAs(c, o.tree ? 1 : 2)); change = true;
            }
            if (!change) continue;   // (a clear pixel of the box is clear in the atlas too: whole sprites never change shape)
            Upload(atlas, o.ax + x0 - o.x, o.ay + y0 - o.y, ow, oh, pix);
        }
        Recomputes++; LastMs = (float)sw.Elapsed.TotalMilliseconds; LastRect = A;
        Last = new Snapshot { A = A, B = B, vis = vis };
    }
    // (checks: the last window's finished picture)
    public class Snapshot { public RectInt A, B; public int[] vis; }
    public Snapshot Last;

    void Stamp(O o, RectInt B, int[] px, int[] g, bool[] st, bool[] tm, bool[] ss, O[] oid)
    {
        int bw = B.width, bx = B.xMin, by = B.yMin;
        int sox = o.x + o.sox, soy = o.y + o.soy, fx = o.x + o.fx, fy = o.y + o.fy;
        bool In(int x, int y) => x >= B.xMin && y >= B.yMin && x < B.xMax && y < B.yMax;
        // raw sprite pixel at sprite (sx, sy): 0 where clear or outside the kept box
        int Raw(int sx, int sy)
        {
            if (o.mask != null) return o.mask[sy * o.sw + sx] ? 1 : 0;   // (off-map parts still cast)
            int mx = sox + sx - o.x, my = soy + sy - o.y; return mx < 0 || my < 0 || mx >= o.w || my >= o.h ? 0 : o.raw[my * o.w + mx];
        }
        // reflection on the water below its foot
        int waterBelow = -1;
        for (int k = 1; k <= 6 && fy + k < H; k++) if (fx >= 0 && fx < W && fy + k >= 0 && kind[(fy + k) * W + fx] == 1) { waterBelow = k; break; }
        if (waterBelow > 0)
            for (int sy = 0; sy <= o.sfy; sy++) for (int sx = 0; sx < o.sw; sx++)
            {
                if (Raw(sx, sy) == 0) continue;
                int ty = fy + (o.sfy - sy) + 1, tx = sox + sx;
                if (tx < 0 || ty < 0 || tx >= W || ty >= H || !In(tx, ty)) continue;
                int j = (ty - by) * bw + tx - bx; if (kind[ty * W + tx] != 1 || st[j]) continue;
                px[j] = o.refl; g[j] = o.refl;
            }
        // drop shadow, light from the upper left: its outline moved right and down (castle, mine: further; a mine from row 15)
        {
            var shaded = new HashSet<int>(); int sy0 = o.shadow == 2 ? 15 : 0, d = ShadowOf(o);
            for (int sy = sy0; sy < o.sh; sy++) for (int sx = 0; sx < o.sw; sx++)
            {
                if (Raw(sx, sy) == 0) continue;
                int tx = sox + sx + d, ty = soy + sy + d;
                if (tx < 0 || ty < 0 || tx >= W || ty >= H || !In(tx, ty)) continue; int j = (ty - by) * bw + tx - bx;
                if (!st[j] && shaded.Add(j)) { int c = Darker(px[j]); px[j] = c; g[j] = c; ss[j] = true; }
            }
        }
        // its pixels
        for (int yy = 0; yy < o.h; yy++) for (int xx = 0; xx < o.w; xx++)
        {
            int c = o.raw[yy * o.w + xx]; if (c == 0) continue;
            int tx = o.x + xx, ty = o.y + yy; if (tx < 0 || ty < 0 || tx >= W || ty >= H || !In(tx, ty)) continue;
            int j = (ty - by) * bw + tx - bx;
            px[j] = c; st[j] = true; oid[j] = o;
            if (o.isBld) tm[j] = false; else if (o.tree) tm[j] = true;
        }
    }

    readonly Dictionary<int, int> darkCache = new Dictionary<int, int>();
    int Darker(int c) { if (!darkCache.TryGetValue(c, out int d)) { d = Nearest(DotMapMaker.Mul(c, 0.7)); darkCache[c] = d; } return d; }
    int Nearest(int c)
    {
        int best = master[0]; double bd = 1e18;
        foreach (var m in master)
        {
            double dr = DotMapMaker.R(c) - DotMapMaker.R(m), dg = DotMapMaker.G(c) - DotMapMaker.G(m), db = DotMapMaker.B(c) - DotMapMaker.B(m);
            double dd = dr * dr * 0.3 + dg * dg * 0.59 + db * db * 0.11;
            if (dd < bd) { bd = dd; best = m; }
        }
        return best;
    }
    int SetOf(int c) { return castle.Contains(c) ? 3 : bld.Contains(c) || lamp.Contains(c) ? 2 : (sprite.Contains(c) ? 1 : 0); }
    int MapAs(int c, int fallback)
    {
        if (c == 0) return 0;
        if (pmap.TryGetValue(c, out int m)) return m;
        int s = SetOf(c); if (s == 0) s = fallback;
        if (s > 2 || centres[s] == null) return c;
        int best = c; double bd = 1e18; foreach (var k in centres[s]) { double d = DotMapMaker.Dist2(c, k); if (d < bd) { bd = d; best = k; } }
        pmap[c] = best; return best;
    }

    static RectInt Expand(RectInt r, int m) { return new RectInt(r.xMin - m, r.yMin - m, r.width + 2 * m, r.height + 2 * m); }
    static RectInt Clip(RectInt r, RectInt c) { int x0 = Math.Max(r.xMin, c.xMin), y0 = Math.Max(r.yMin, c.yMin), x1 = Math.Min(r.xMax, c.xMax), y1 = Math.Min(r.yMax, c.yMax); return new RectInt(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0)); }

    // a region of a texture (y from the top) gets new pixels (given bottom row first): on the GPU by a copy from a small
    // texture (works for textures with no CPU copy), and in the CPU copy too when the texture keeps one
    static void Upload(Texture2D dst, int x, int yTop, int w, int h, Color32[] px)
    {
        if (dst == null || w <= 0 || h <= 0) return;
        int y = dst.height - yTop - h;
        if (dst.isReadable) dst.SetPixels32(x, y, w, h, px);
        var fmt = dst.format;
        if (SystemInfo.copyTextureSupport != UnityEngine.Rendering.CopyTextureSupport.None && (fmt == TextureFormat.RGBA32 || fmt == TextureFormat.RGB24 || fmt == TextureFormat.ARGB32 || fmt == TextureFormat.BGRA32))
        {
            var tmp = new Texture2D(w, h, fmt, false);   // (same format: a copy needs it)
            tmp.SetPixels32(px); tmp.Apply(false, false);
            Graphics.CopyTexture(tmp, 0, 0, 0, 0, w, h, dst, 0, 0, x, y);
            if (Application.isPlaying) Destroy(tmp); else DestroyImmediate(tmp);
        }
        else if (dst.isReadable) dst.Apply(false, false);
    }
}
