using System;
using System.Collections.Generic;
using System.Text;

// Unity puts the map together itself (user choice): the generator decides where everything goes (land, water, roads,
// bridges, every building's and tree's sprite, facing, foot, colour variant, ruin, draw order) and paints the ground;
// this class does the rest of what the generator's objects pass does, from whole pack sprites:
//   each object's own colours (ruin, tint, a tree's lit and shaded rim), its drop shadow and its reflection on the
//   ground, the bridges and the old manors' courts, the outline round every clump of objects (never inside one), the
//   forest's depth shading and the palette reduction.
// Unlike the generator's single picture every object keeps its whole sprite, also where another object covers it, so a
// moved or hidden object never shows a cut. Drawn in order (ground, roads, outlines, objects) it gives the generator's
// lake_map_native.png pixel for pixel (`visible` is that picture, for checks).
// Input: DotMapMaker.LastCompose (DotMapMaker.KeepCompose), read right after Build, before ReleaseState: the colour
// rules and the pack's sprites are the generator's own (GetSpr, Tint, RuinColor, Darker, Nearest ...).
public static class DotMapCompose
{
    public class Obj
    {
        public int id;                 // draw order (1-based), the generator's object number
        public string name, kind;      // kind: building / tree / lamp / object
        public int angle, variant; public bool ruin;
        public int footX, footY;       // native map px
        public int x, y, w, h;         // its box on the map (clipped to the map)
        public int[] px;               // w x h ARGB, top row first, 0 = clear: the whole sprite as drawn
        // for the live ground (DotMapLiveGround): its colours before the forest shade and the palette, its reflection's
        // colour, its kind of shadow (0 squashed, 1 castle, 2 mine) and its sprite's origin, foot row and size
        public int[] raw; public int refl, shadow, sox, soy, sfy, sw, sh;
        public string mask;            // its sprite's shape (hex, 4 px a digit) when part of it lies off the map: that part still casts its shadow and reflection
    }
    public class Result
    {
        public int W, H;
        public int[] visible;                       // the finished picture (= lake_map_native.png)
        public int[] ground, groundSunless;         // the ground under everything (shadows, reflections, bridges, courts)
        public int[] roads, roadsSunless;           // the road pixels of the ground (0 elsewhere)
        public int[] outline;                       // the clumps' outline rings (0 elsewhere): drawn over the ground, under every object
        public List<Obj> objects = new List<Obj>();
        public int atlasW, atlasH; public int[] atlas, occAtlas, terrainOcc;
        public string objectsCsv;
        // what DotMapLiveGround needs to work it out again where objects move: the ground before any object (with the
        // bridges and courts), per pixel its kind and flags, the objects' raw colours in the atlas layout, the palette
        public int[] liveGround, liveInfo, liveRaw; public string liveCsv;
        public double seconds;
    }

    // the generator's Build has just run (KeepCompose): its state (palette, noise salt, sprite cache) is still there.
    // coreCsv: the generator's layer_objects.csv (each object's group and village, by its order)
    public static Result Run(DotMapMaker.ComposeData d, string coreCsv)
    {
        var t0 = DateTime.Now;
        var c = new Composer(d);
        c.Objects();
        c.Outline();
        c.Shade();
        c.Palette();
        var r = c.Finish(coreCsv);
        r.seconds = (DateTime.Now - t0).TotalSeconds;
        return r;
    }

    // the output files that replace the generator's own (cut) layer pictures in Unity
    public static readonly string[] Files = { "layer_terrain_native.png", "layer_terrain_sunless_native.png", "layer_roads_native.png", "layer_roads_sunless_native.png",
                                              "layer_outline_native.png", "layer_objects_atlas.png", "layer_objects_occ.png", "layer_terrain_occ.png", "layer_objects.csv",
                                              "layer_live_ground.png", "layer_live_info.png", "layer_live_raw.png", "layer_live.csv" };
    public static void Save(Result r, DotMapMaker.IImages img, string dir)
    {
        string P(string n) => System.IO.Path.Combine(dir, n);
        img.Save(P("layer_terrain_native.png"), r.W, r.H, r.ground);
        img.Save(P("layer_terrain_sunless_native.png"), r.W, r.H, r.groundSunless);
        img.Save(P("layer_roads_native.png"), r.W, r.H, r.roads);
        img.Save(P("layer_roads_sunless_native.png"), r.W, r.H, r.roadsSunless);
        img.Save(P("layer_outline_native.png"), r.W, r.H, r.outline);
        img.Save(P("layer_objects_atlas.png"), r.atlasW, r.atlasH, r.atlas);
        img.Save(P("layer_objects_occ.png"), r.atlasW, r.atlasH, r.occAtlas);
        img.Save(P("layer_terrain_occ.png"), r.W, r.H, r.terrainOcc);
        img.SaveText(P("layer_objects.csv"), r.objectsCsv);
        img.Save(P("layer_live_ground.png"), r.W, r.H, r.liveGround);
        img.Save(P("layer_live_info.png"), r.W, r.H, r.liveInfo);
        img.Save(P("layer_live_raw.png"), r.atlasW, r.atlasH, r.liveRaw);
        img.SaveText(P("layer_live.csv"), r.liveCsv);
    }
    // live info flags (layer_live_info.png, green): the ground's road edge, bridge or court ground, bridge deck or side, bridge reflection
    // FlagBridgeDrawn: a deck pixel drawn on open ground (not under an object drawn before the bridge): never outlined, even when an object covers it
    public const int FlagRoadEdge = 1, FlagGround = 2, FlagBridge = 4, FlagBridgeRefl = 8, FlagBridgeDrawn = 16;

    class Composer
    {
        readonly int W, H, OX, OY;
        readonly int[] px, g;                          // the picture as it is drawn; the ground under the objects
        readonly int[] gi;                             // the ground with the bridges and courts only (no shadow, no reflection)
        readonly bool[] reflFlag, liveBridge;
        readonly byte[] kind;
        readonly bool[] roadEdge, stamped, sunShadow, treeMask, bridgePx, groundStamped;
        readonly int[] objId;
        readonly HashSet<int> spriteCols = new HashSet<int>(), bldCols = new HashSet<int>(), lampCols = new HashSet<int>(), castleCols;
        int specialFamilies;
        readonly List<int> bridgeRefl = new List<int>();
        readonly List<DotMapMaker.ComposeOp> ops;
        readonly List<Obj> objs = new List<Obj>();
        int[] ring;                                    // outline ring pixels: the ring's colour (0 = none)
        double[] shadeK;                               // forest depth: the factor a tree pixel there takes (0 = none)
        readonly Dictionary<int, int> pmap = new Dictionary<int, int>();   // palette: colour -> its set's centre
        readonly List<int>[] centres = new List<int>[3];

        public Composer(DotMapMaker.ComposeData d)
        {
            W = d.W; H = d.H; OX = d.OX; OY = d.OY; ops = d.ops;
            px = (int[])d.floor.Clone(); g = (int[])d.floor.Clone(); gi = (int[])d.floor.Clone(); reflFlag = new bool[d.W * d.H]; liveBridge = new bool[d.W * d.H]; kind = d.kind;
            roadEdge = (bool[])d.roadEdge.Clone(); stamped = (bool[])d.stamped.Clone(); sunShadow = (bool[])d.sunShadow.Clone(); treeMask = (bool[])d.treeMask.Clone();
            groundStamped = (bool[])d.stamped.Clone(); bridgePx = new bool[W * H]; objId = new int[W * H];
            castleCols = new HashSet<int>(d.keepCols);
        }

        // ---- the objects pass, step by step as the generator drew it ----
        public void Objects()
        {
            foreach (var op in ops)
            {
                if (op.type == 0) Stamp(op);
                else if (op.type == 1) Bridge(op.b);
                else Court(op.x0, op.y0, op.x1, op.y1);
            }
        }

        void Stamp(DotMapMaker.ComposeOp op)
        {
            string name = op.name; int x = op.x, y = op.y;
            var s = DotMapMaker.GetSpr(name, op.angle); int ox = (x + OX) / 2 - s.fx, oy = (y + OY) / 2 - s.fy;
            int fx = (x + OX) / 2, fy = (y + OY) / 2;
            if (fx >= 0 && fy >= 0 && fx < W && fy < H)   // objects stand on land only
                for (int dx = -2; dx <= 2; dx += 2) { int qx = Math.Max(0, Math.Min(W - 1, fx + dx)); if (kind[fy * W + qx] == 1) return; }
            int id = objs.Count + 1;
            bool isBld = name.StartsWith("buildings", StringComparison.Ordinal), isVeg = name.StartsWith("vegetation", StringComparison.Ordinal);
            bool isTree = name.StartsWith("vegetation/tree", StringComparison.Ordinal), isLamp = name.StartsWith("lamps/", StringComparison.Ordinal);
            bool isCastle = name.StartsWith("buildings/castle_", StringComparison.Ordinal);
            // its reflection: one flat colour per object on the water below it
            int waterBelow = -1;
            for (int k = 1; k <= 6 && fy + k < H; k++) if (fx >= 0 && fx < W && fy + k >= 0 && kind[(fy + k) * W + fx] == 1) { waterBelow = k; break; }
            var W0 = DotMapMaker.Water;
            int[] refl = isBld ? new[] { W0[3], W0[4], DotMapMaker.C("#5f6a78") } : new[] { W0[0], W0[1], DotMapMaker.C("#2f3f3c"), DotMapMaker.C("#34403f") };
            int rc = refl[(int)(DotMapMaker.Hash(x, y, 97) * refl.Length) % refl.Length];   // (kept for the live ground even with no water below)
            if (waterBelow > 0)
            {
                for (int sy = 0; sy <= s.fy; sy++) for (int sx = 0; sx < s.w; sx++)
                {
                    if (s.p[sy * s.w + sx] == 0) continue;
                    int ty = fy + (s.fy - sy) + 1, tx = ox + sx;
                    if (tx < 0 || ty < 0 || tx >= W || ty >= H) continue;
                    int i = ty * W + tx; if (kind[i] != 1 || stamped[i]) continue;
                    px[i] = rc; g[i] = rc;
                }
            }
            // its drop shadow on the ground, light from the upper left: its outline moved right and down (the castle and a
            // mine further; a mine from its lower part only), each pixel once
            {
                var shaded = new HashSet<int>(); bool mine = name == DotMapMaker.MineName;
                int sy0 = mine ? 15 : 0, d = isCastle ? DotMapMaker.CastleShadow : mine ? DotMapMaker.MineShadow : DotMapMaker.ObjShadow;
                for (int sy = sy0; sy < s.h; sy++) for (int sx = 0; sx < s.w; sx++)
                {
                    if (s.p[sy * s.w + sx] == 0) continue;
                    int tx = ox + sx + d, ty = oy + sy + d;
                    if (tx < 0 || ty < 0 || tx >= W || ty >= H) continue; int i = ty * W + tx;
                    if (!stamped[i] && shaded.Add(i)) Shadow(i);
                }
            }
            int fam = isBld ? DotMapMaker.SpecialFamily(name) : -1; if (fam >= 0) specialFamilies |= 1 << fam;
            if (name == DotMapMaker.MineName) specialFamilies |= 16;
            int ruinTop = 0; if (op.ruin) { ruinTop = s.h; for (int k = 0; k < s.w * s.h; k++) if (s.p[k] != 0) { ruinTop = k / s.w; break; } }
            // the whole sprite in its own colours, then onto the map
            var full = new int[s.w * s.h];
            for (int sy = 0; sy < s.h; sy++) for (int sx = 0; sx < s.w; sx++)
            {
                int c = s.p[sy * s.w + sx]; if (c == 0) continue;
                int tx = ox + sx, ty = oy + sy;
                if (op.ruin && isBld) c = DotMapMaker.RuinColor(s, sx, sy, ruinTop, tx, ty);
                if (op.variant != 0 && isVeg) c = DotMapMaker.Tint(c, op.variant);
                if (isTree)
                {
                    bool up = sy == 0 || s.p[(sy - 1) * s.w + sx] == 0, left = sx == 0 || s.p[sy * s.w + sx - 1] == 0;
                    bool down = sy == s.h - 1 || s.p[(sy + 1) * s.w + sx] == 0, down2 = sy >= s.h - 2 || s.p[(sy + 2) * s.w + sx] == 0;
                    if (up || (left && !down)) c = DotMapMaker.Lift(c, 1.22);
                    else if (down) c = DotMapMaker.Lift(c, 0.62);
                    else if (down2) c = DotMapMaker.Lift(c, 0.8);
                }
                full[sy * s.w + sx] = c;
                if (tx < 0 || ty < 0 || tx >= W || ty >= H) continue;
                int j = ty * W + tx;
                px[j] = c; stamped[j] = true; objId[j] = id; spriteCols.Add(c);
                if (op.variant == 7 && isVeg) castleCols.Add(c);
                if (isBld) { bldCols.Add(c); if (op.ruin || isCastle) castleCols.Add(c); treeMask[j] = false; }
                else if (isTree) treeMask[j] = true;
                else if (isLamp) lampCols.Add(c);
            }
            // keep it, clipped to the map
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
            for (int sy = 0; sy < s.h; sy++) for (int sx = 0; sx < s.w; sx++)
            {
                if (full[sy * s.w + sx] == 0) continue; int tx = ox + sx, ty = oy + sy; if (tx < 0 || ty < 0 || tx >= W || ty >= H) continue;
                if (tx < x0) x0 = tx; if (tx > x1) x1 = tx; if (ty < y0) y0 = ty; if (ty > y1) y1 = ty;
            }
            var o = new Obj { id = id, name = name, angle = op.angle, variant = op.variant, ruin = op.ruin, footX = fx, footY = fy,
                              kind = isBld ? "building" : isVeg ? "tree" : isLamp ? "lamp" : "object",
                              refl = rc, shadow = isCastle ? 1 : name == DotMapMaker.MineName ? 2 : 0, sox = ox, soy = oy, sfy = s.fy, sw = s.w, sh = s.h };
            if (x1 >= 0)
            {
                o.x = x0; o.y = y0; o.w = x1 - x0 + 1; o.h = y1 - y0 + 1; o.px = new int[o.w * o.h];
                for (int ty = y0; ty <= y1; ty++) for (int tx = x0; tx <= x1; tx++) o.px[(ty - y0) * o.w + tx - x0] = full[(ty - oy) * s.w + tx - ox];
                o.raw = (int[])o.px.Clone();
            }
            {   // (an object wholly off the map has no box, yet its shadow or reflection may fall on it)
                bool off = false;
                for (int sy = 0; sy < s.h && !off; sy++) for (int sx = 0; sx < s.w; sx++)
                { if (s.p[sy * s.w + sx] == 0) continue; int tx = ox + sx, ty = oy + sy; if (tx < 0 || ty < 0 || tx >= W || ty >= H) { off = true; break; } }
                if (off)
                {
                    var hb = new StringBuilder();
                    for (int k = 0; k < s.w * s.h; k += 4)
                    { int v = 0; for (int b = 0; b < 4; b++) if (k + b < s.w * s.h && s.p[k + b] != 0) v |= 8 >> b; hb.Append("0123456789ABCDEF"[v]); }
                    o.mask = hb.ToString();
                }
            }
            objs.Add(o);
        }
        void Shadow(int i) { int c = DotMapMaker.Darker(px[i]); px[i] = c; g[i] = c; sunShadow[i] = true; }

        bool IsDeck(bool[] deck, int bw, int x0, int y0, int x1, int y1, int x, int y) { return x >= x0 && x <= x1 && y >= y0 && y <= y1 && deck[(y - y0) * bw + (x - x0)]; }
        // the road carried over the water (DrawBridge in DotMapMaker.cs)
        void Bridge(double[] b)
        {
            double ax = (b[0] + OX) / 2.0, ay = (b[1] + OY) / 2.0, bx = (b[2] + OX) / 2.0, by = (b[3] + OY) / 2.0;
            double dx = bx - ax, dy = by - ay, len = Math.Sqrt(dx * dx + dy * dy); if (len < 1e-6) return;
            dx /= len; dy /= len;
            double half = Math.Max(1.25, b[4] / 4.0 - 0.5);
            int x0 = (int)Math.Floor(Math.Min(ax, bx) - half) - 3, x1 = (int)Math.Floor(Math.Max(ax, bx) + half) + 3;
            int y0 = (int)Math.Floor(Math.Min(ay, by) - half) - 4, y1 = (int)Math.Floor(Math.Max(ay, by) + half) + 7;
            int bw = x1 - x0 + 1, bh = y1 - y0 + 1; var deck = new bool[bw * bh];
            int ns = (int)(len * 4) + 1, nw = (int)(half * 8) + 1;
            for (int s = 0; s <= ns; s++)
            {
                double t = s / (double)ns, cx = ax + dx * len * t, cy = ay + dy * len * t;
                double lift = Math.Floor(DotMapMaker.DSin(t * Math.PI) * 1.5 + 0.5);
                for (int k = 0; k <= nw; k++)
                {
                    double v = -half + 2 * half * k / nw;
                    int xx = (int)Math.Floor(cx - dy * v + 0.5), yy = (int)Math.Floor(cy + dx * v - lift + 0.5);
                    if (xx >= x0 && xx <= x1 && yy >= y0 && yy <= y1) deck[(yy - y0) * bw + (xx - x0)] = true;
                }
            }
            int side1 = DotMapMaker.Nearest(DotMapMaker.Mul(DotMapMaker.PathC[0], 0.6));
            int roadCol = DotMapMaker.PathC[1], best = 0; var seen = new Dictionary<int, int>();
            for (int y = y0 - 6; y <= y1 + 6; y++) for (int x = x0 - 6; x <= x1 + 6; x++)
            {
                if (x < 0 || y < 0 || x >= W || y >= H) continue;
                int i = y * W + x; if (kind[i] != 3 || stamped[i] || sunShadow[i]) continue;
                seen.TryGetValue(px[i], out int n); seen[px[i]] = ++n;
                if (n > best) { best = n; roadCol = px[i]; }
            }
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
            {
                if (x < 0 || y < 0 || x >= W || y >= H) continue;
                int i = y * W + x; bool on = IsDeck(deck, bw, x0, y0, x1, y1, x, y);
                if (on && kind[i] != 1 && objId[i] > 0) { g[i] = roadCol; gi[i] = roadCol; groundStamped[i] = true; liveBridge[i] = true; continue; }   // under a tree or house drawn already: only the ground
                if (on) { px[i] = roadCol; g[i] = roadCol; gi[i] = roadCol; stamped[i] = true; groundStamped[i] = true; roadEdge[i] = true; bridgePx[i] = true; liveBridge[i] = true; }
                else if (kind[i] == 1 && IsDeck(deck, bw, x0, y0, x1, y1, x, y - 1)) { px[i] = side1; g[i] = side1; gi[i] = side1; stamped[i] = true; groundStamped[i] = true; roadEdge[i] = false; bridgePx[i] = true; liveBridge[i] = true; }
            }
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
            {
                if (x < 0 || y < 0 || x >= W || y >= H) continue;
                int i = y * W + x;
                if (stamped[i] || kind[i] != 1) continue;
                if (IsDeck(deck, bw, x0, y0, x1, y1, x, y - 3) || IsDeck(deck, bw, x0, y0, x1, y1, x, y - 4) || IsDeck(deck, bw, x0, y0, x1, y1, x - 1, y - 3) || IsDeck(deck, bw, x0, y0, x1, y1, x - 1, y - 4))
                { px[i] = DotMapMaker.Water[3]; g[i] = px[i]; gi[i] = px[i]; bridgeRefl.Add(i); reflFlag[i] = true; }
            }
        }

        // an old manor's walled court (DrawCourt in DotMapMaker.cs): ground
        void Put(int x, int y, int c)
        {
            x = (x + OX) / 2; y = (y + OY) / 2; if (x < 0 || y < 0 || x >= W || y >= H) return;
            int i = y * W + x; px[i] = c; g[i] = c; gi[i] = c; stamped[i] = true; groundStamped[i] = true; roadEdge[i] = false; liveBridge[i] = false; reflFlag[i] = false;
        }
        void Court(int x0, int y0, int x1, int y1)
        {
            var Stone = DotMapMaker.Stone; var PathC = DotMapMaker.PathC;
            int gate = (x0 + x1) / 2;
            for (int y = y0 + 1; y < y1; y++) for (int x = x0 + 1; x < x1; x++) Put(x, y, (DotMapMaker.Hash(x / 8, y / 6, 90) < 0.2) ? Stone[1] : PathC[0]);
            void WallPx(int x, int y, bool horiz) { Put(x, y - 3, Stone[3]); Put(x, y - 2, Stone[2]); Put(x, y - 1, Stone[1]); Put(x, y, Stone[0]); if (horiz && x % 3 == 0) Put(x, y - 4, Stone[2]); }
            for (int x = x0; x <= x1; x++) { WallPx(x, y0, true); if (Math.Abs(x - gate) > 4) WallPx(x, y1, true); }
            for (int y = y0; y <= y1; y++) { WallPx(x0, y, false); WallPx(x1, y, false); }
            for (int x = gate - 4; x <= gate + 4; x++) Put(x, y1 + 1, PathC[1]);
        }

        // ---- one outline round each clump of objects, none inside (OutlineClusters(110) in DotMapMaker.cs) ----
        public void Outline()
        {
            const int minArea = 110;
            var comp = new int[W * H]; var area = new List<int> { 0 }; var hasBld = new List<bool> { false };
            var stack = new Stack<int>(); int id = 0;
            for (int i = 0; i < W * H; i++)
            {
                if (!stamped[i] || comp[i] != 0) continue;
                id++; int a = 0; bool bld = false; stack.Push(i); comp[i] = id;
                while (stack.Count > 0)
                {
                    int j = stack.Pop(); a++; int jx = j % W, jy = j / W;
                    if (!bld && objId[j] > 0) { var nm = objs[objId[j] - 1].name; if (nm.StartsWith("buildings", StringComparison.Ordinal) || nm.StartsWith("lamps/", StringComparison.Ordinal)) bld = true; }
                    for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = jx + dx, ny = jy + dy; if (nx < 0 || ny < 0 || nx >= W || ny >= H) continue;
                        int n = ny * W + nx; if (stamped[n] && comp[n] == 0) { comp[n] = id; stack.Push(n); }
                    }
                }
                area.Add(a); hasBld.Add(bld);
            }
            var src = (int[])px.Clone(); ring = new int[W * H];
            var nb = new int[4];
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            {
                int i = y * W + x; if (stamped[i]) continue;
                nb[0] = x > 0 ? i - 1 : -1; nb[1] = x < W - 1 ? i + 1 : -1; nb[2] = y > 0 ? i - W : -1; nb[3] = y < H - 1 ? i + W : -1;
                foreach (int n in nb)
                {
                    if (n < 0 || !stamped[n] || bridgePx[n]) continue;
                    if (area[comp[n]] < minArea && !treeMask[n] && !hasBld[comp[n]]) continue;
                    int rc = DotMapMaker.Mul(src[n], 0.42), under = DotMapMaker.Mul(src[i], 0.55);
                    if (DotMapMaker.R(rc) * 30 + DotMapMaker.G(rc) * 59 + DotMapMaker.B(rc) * 11 > DotMapMaker.R(under) * 30 + DotMapMaker.G(under) * 59 + DotMapMaker.B(under) * 11) rc = under;
                    px[i] = DotMapMaker.Nearest(rc); ring[i] = px[i]; objId[i] = objId[n]; sunShadow[i] = false; if (objId[n] == 0 && roadEdge[n]) roadEdge[i] = true;
                    break;
                }
            }
        }

        // ---- forest interiors darker, the deeper inside the canopy (InnerShade in DotMapMaker.cs) ----
        public void Shade()
        {
            var dist = new int[W * H]; const int INF = 9999; shadeK = new double[W * H];
            for (int i = 0; i < W * H; i++) dist[i] = treeMask[i] ? INF : 0;
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) { int i = y * W + x; if (dist[i] == 0) continue; int d = INF; if (x > 0) d = Math.Min(d, dist[i - 1] + 1); if (y > 0) d = Math.Min(d, dist[i - W] + 1); if (x > 0 && y > 0) d = Math.Min(d, dist[i - W - 1] + 1); if (x < W - 1 && y > 0) d = Math.Min(d, dist[i - W + 1] + 1); if (x == 0 || y == 0) d = Math.Min(d, 1); dist[i] = d; }
            for (int y = H - 1; y >= 0; y--) for (int x = W - 1; x >= 0; x--) { int i = y * W + x; if (dist[i] == 0) continue; int d = dist[i]; if (x < W - 1) d = Math.Min(d, dist[i + 1] + 1); if (y < H - 1) d = Math.Min(d, dist[i + W] + 1); if (x < W - 1 && y < H - 1) d = Math.Min(d, dist[i + W + 1] + 1); if (x > 0 && y < H - 1) d = Math.Min(d, dist[i + W - 1] + 1); dist[i] = d; }
            for (int i = 0; i < W * H; i++)
            {
                if (!treeMask[i] || dist[i] <= 2) continue;
                double k = 1 - Math.Min(DotMapMaker.InnerShadeMax, (dist[i] - 2) * 0.06);
                shadeK[i] = k;
                int c = DotMapMaker.Lift(px[i], k); px[i] = c; spriteCols.Add(c);
            }
            // every tree's whole sprite takes the same shade where the canopy is (also where another tree covers it)
            foreach (var o in objs)
            {
                if (o.px == null || o.kind != "tree") continue;
                for (int yy = 0; yy < o.h; yy++) for (int xx = 0; xx < o.w; xx++)
                {
                    int q = yy * o.w + xx; if (o.px[q] == 0) continue;
                    double k = shadeK[(o.y + yy) * W + o.x + xx]; if (k > 0) o.px[q] = DotMapMaker.Lift(o.px[q], k);
                }
            }
        }

        // ---- the palette: terrain 14, trees 28, buildings 8 (+ families) (ReducePalette in DotMapMaker.cs) ----
        int SetOf(int c) { return castleCols.Contains(c) ? 3 : bldCols.Contains(c) || lampCols.Contains(c) ? 2 : (spriteCols.Contains(c) ? 1 : 0); }
        public void Palette()
        {
            if (!DotMapMaker.PaletteRule) return;
            int fams = 0; for (int f = 0; f < 4; f++) if ((specialFamilies & (1 << f)) != 0) fams++;
            ReduceSet(14, 0); ReduceSet(28, 1); ReduceSet(8 + 3 * fams + (lampCols.Count > 0 ? 2 : 0) + ((specialFamilies & 16) != 0 ? 3 : 0), 2);
            foreach (int i in bridgeRefl) if (!stamped[i] && kind[i] == 1) px[i] = DotMapMaker.Water[3];
        }
        void ReduceSet(int n, int set)
        {
            var count = new Dictionary<int, int>(); foreach (var c in px) { count.TryGetValue(c, out int v); count[c] = v + 1; }
            var cols = new List<int>();
            foreach (var k in count.Keys) if (SetOf(k) == set) cols.Add(k);
            if (cols.Count <= n) return;
            DotMapMaker.SortNetFx(cols, (a, b) => count[b].CompareTo(count[a]));
            var cent = new List<int> { cols[0] };
            while (cent.Count < n)
            {
                int best = cols[0]; double bd = -1;
                foreach (var c in cols) { double d = 1e18; foreach (var m in cent) d = Math.Min(d, DotMapMaker.Dist2(c, m)); d *= Math.Sqrt(count[c]); if (d > bd) { bd = d; best = c; } }
                cent.Add(best);
            }
            var assign = new Dictionary<int, int>();
            for (int it = 0; it < 8; it++)
            {
                var sr = new double[n]; var sg = new double[n]; var sb = new double[n]; var sw = new double[n];
                foreach (var c in cols) { int bi = 0; double bd = 1e18; for (int k = 0; k < n; k++) { double d = DotMapMaker.Dist2(c, cent[k]); if (d < bd) { bd = d; bi = k; } } assign[c] = bi; double w = count[c]; sr[bi] += DotMapMaker.R(c) * w; sg[bi] += DotMapMaker.G(c) * w; sb[bi] += DotMapMaker.B(c) * w; sw[bi] += w; }
                for (int k = 0; k < n; k++)
                {
                    if (sw[k] == 0) continue;
                    int mean = unchecked((int)0xFF000000) | ((int)(sr[k] / sw[k]) << 16) | ((int)(sg[k] / sw[k]) << 8) | (int)(sb[k] / sw[k]);
                    int snap = cent[k]; double bd = 1e18; foreach (var c in cols) if (assign[c] == k) { double d = DotMapMaker.Dist2(c, mean); if (d < bd) { bd = d; snap = c; } }
                    cent[k] = snap;
                }
            }
            for (int i = 0; i < px.Length; i++) { int c = px[i]; if (assign.TryGetValue(c, out int a)) px[i] = cent[a]; }
            foreach (var kv in assign) pmap[kv.Key] = cent[kv.Value];
            centres[set] = cent;
        }
        // a colour that is not in the picture (a covered part of a sprite, the ground under an object): its set's nearest centre
        int Map(int c, int set)
        {
            if (c == 0) return 0;
            if (pmap.TryGetValue(c, out int m)) return m;
            if (set > 2 || centres[set] == null) return c;
            int best = c; double bd = 1e18; foreach (var k in centres[set]) { double d = DotMapMaker.Dist2(c, k); if (d < bd) { bd = d; best = k; } }
            pmap[c] = best; return best;
        }
        int MapAs(int c, int fallback) { int s = SetOf(c); return Map(c, s == 0 ? fallback : s); }

        // ---- the outputs ----
        public Result Finish(string coreCsv)
        {
            var r = new Result { W = W, H = H, visible = px, objects = objs };
            // ground: under every object too; the bridges' reflections painted again like the picture
            var ground = new int[W * H];
            for (int i = 0; i < W * H; i++) ground[i] = Map(g[i], SetOf(g[i]));
            foreach (int i in bridgeRefl) if (kind[i] == 1 && !groundStamped[i]) ground[i] = DotMapMaker.Water[3];
            for (int i = 0; i < W * H; i++) if (!stamped[i] && ring[i] == 0) ground[i] = px[i];   // the open ground exactly as the picture
            // without the daylight drop shadows (SunlessGround in DotMapMaker.cs, from the finished picture)
            var sunless = (int[])ground.Clone();
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            {
                int j = y * W + x; if (!sunShadow[j] || stamped[j]) continue;
                bool found = false;
                for (int rr = 1; rr <= 8 && !found; rr++)
                    for (int dy = -rr; dy <= rr && !found; dy++) for (int dx = -rr; dx <= rr; dx++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != rr) continue;
                        int nx = x + dx, ny = y + dy; if (nx < 0 || ny < 0 || nx >= W || ny >= H) continue;
                        int n = ny * W + nx; if (sunShadow[n] || stamped[n] || ring[n] != 0 || kind[n] != kind[j]) continue;   // (never an outline ring: SunlessGround)
                        sunless[j] = px[n]; found = true; break;
                    }
            }
            r.ground = ground; r.groundSunless = sunless;
            r.roads = new int[W * H]; r.roadsSunless = new int[W * H]; r.outline = new int[W * H]; r.terrainOcc = new int[W * H];
            for (int i = 0; i < W * H; i++)
            {
                bool road = roadEdge[i] || (kind[i] == 3 && !groundStamped[i]);
                if (road) { r.roads[i] = ground[i]; r.roadsSunless[i] = sunless[i]; }
                if (ring[i] != 0) r.outline[i] = px[i];
                if (groundStamped[i] && bldCols.Contains(ground[i])) r.terrainOcc[i] = unchecked((int)0xFF00FF00);
            }
            // every object's whole sprite in the picture's palette
            foreach (var o in objs)
            {
                if (o.px == null) continue;
                int fb = o.kind == "tree" ? 1 : 2;
                for (int q = 0; q < o.px.Length; q++) o.px[q] = MapAs(o.px[q], fb);
            }
            Atlas(r);
            r.objectsCsv = Csv(coreCsv, r);
            Live(r);
            return r;
        }

        int[] ax, ay;
        void Atlas(Result r)
        {
            var ids = new List<int>(); for (int k = 0; k < objs.Count; k++) if (objs[k].px != null) ids.Add(k);
            DotMapMaker.SortNetFx(ids, (a, b) => objs[a].h != objs[b].h ? objs[b].h.CompareTo(objs[a].h) : a.CompareTo(b));
            ax = new int[objs.Count]; ay = new int[objs.Count];
            int AW = 2048, AH = 0;
            for (int tries = 0; tries < 4; tries++)
            {
                int cx = 1, cy = 1, rowH = 0;
                foreach (int k in ids)
                {
                    var o = objs[k];
                    if (cx + o.w + 1 > AW) { cx = 1; cy += rowH + 1; rowH = 0; }
                    ax[k] = cx; ay[k] = cy; cx += o.w + 1; if (o.h > rowH) rowH = o.h;
                }
                AH = cy + rowH + 1;
                if (AH <= AW * 2 || AW >= 8192) break;
                AW *= 2;   // a big map: a wider atlas (a texture side stops at 16384)
            }
            r.atlasW = AW; r.atlasH = AH; r.atlas = new int[AW * AH]; r.occAtlas = new int[AW * AH];
            int tree = unchecked((int)0xFFFF0000), bld = unchecked((int)0xFF00FF00);
            foreach (int k in ids)
            {
                var o = objs[k];
                for (int yy = 0; yy < o.h; yy++) for (int xx = 0; xx < o.w; xx++)
                {
                    int c = o.px[yy * o.w + xx]; if (c == 0) continue;
                    int a = (ay[k] + yy) * AW + ax[k] + xx; r.atlas[a] = c;
                    r.occAtlas[a] = o.kind == "tree" ? tree : bldCols.Contains(c) ? bld : 0;   // what it does to light (LightOccluders)
                }
            }
        }

        // what the live ground needs (DotMapLiveGround): see Result
        void Live(Result r)
        {
            r.liveGround = new int[W * H]; r.liveInfo = new int[W * H];
            for (int i = 0; i < W * H; i++)
            {
                r.liveGround[i] = gi[i];
                int f = (roadEdge[i] ? FlagRoadEdge : 0)   // (the road edge after the bridges and courts; objects never change it)
                     | (groundStamped[i] ? FlagGround : 0) | (liveBridge[i] ? FlagBridge : 0) | (reflFlag[i] ? FlagBridgeRefl : 0) | (bridgePx[i] ? FlagBridgeDrawn : 0);
                r.liveInfo[i] = unchecked((int)0xFF000000) | (kind[i] << 16) | (f << 8);
            }
            r.liveRaw = new int[r.atlasW * r.atlasH];
            for (int k = 0; k < objs.Count; k++)
            {
                var o = objs[k]; if (o.raw == null) continue;
                for (int yy = 0; yy < o.h; yy++) for (int xx = 0; xx < o.w; xx++) { int c = o.raw[yy * o.w + xx]; if (c != 0) r.liveRaw[(ay[k] + yy) * r.atlasW + ax[k] + xx] = c; }
            }
            var sb = new StringBuilder();
            string Hex(int c) => ((uint)c).ToString("X8");
            void Line(string head, IEnumerable<int> cols) { sb.Append(head); foreach (var c in cols) sb.Append(',').Append(Hex(c)); sb.Append('\n'); }
            sb.Append("# Dot Map Maker live ground (DotMapLiveGround): the palette and the sets as the map was made, and per object its reflection colour, shadow kind\n");
            sb.Append("# (0 squashed, 1 castle, 2 mine) and its sprite's origin (from its box), foot row and size. Colours are ARGB hex.\n");
            Line("master", DotMapMaker.MasterPalette);
            sb.Append("map"); foreach (var kv in pmap) sb.Append(',').Append(Hex(kv.Key)).Append(':').Append(Hex(kv.Value)); sb.Append('\n');
            for (int k = 0; k < 3; k++) Line("centres" + k, centres[k] ?? new List<int>());
            Line("castle", castleCols); Line("bld", bldCols); Line("lamp", lampCols); Line("sprite", spriteCols);
            sb.Append("water3,").Append(Hex(DotMapMaker.Water[3])).Append('\n');
            foreach (var o in objs)
            {
                if (o.raw == null && o.mask == null) continue;   // (wholly off the map: box 0 at 0, 0, only its shape)
                sb.Append("obj,").Append(o.id).Append(',').Append(Hex(o.refl)).Append(',').Append(o.shadow).Append(',').Append(o.sox - o.x).Append(',').Append(o.soy - o.y).Append(',')
                  .Append(o.sfy).Append(',').Append(o.sw).Append(',').Append(o.sh).Append(',').Append(o.footX - o.x).Append(',').Append(o.footY - o.y).Append('\n');
                if (o.mask != null) sb.Append("mask,").Append(o.id).Append(',').Append(o.mask).Append('\n');
            }
            r.liveCsv = sb.ToString();
        }

        // the object table: the generator's rows (group, village) with each object's whole box and its place in the atlas
        string Csv(string coreCsv, Result r)
        {
            var rows = new Dictionary<int, string[]>();
            if (coreCsv != null)
                foreach (var raw in coreCsv.Split('\n'))
                {
                    string line = raw.Trim(); if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("order,")) continue;
                    var f = line.Split(','); if (int.TryParse(f[0], out int ord)) rows[ord] = f;
                }
            var sb = new StringBuilder();
            sb.Append("# Dot Map Maker object layer, put together in Unity (DotMapCompose): every object's whole sprite. Native px, origin = top-left of the map.\n");
            sb.Append("# Draw the terrain, the roads, the outlines, then the objects by order. x,y,w,h = the object's box on the map; atlasX,atlasY = the same box in layer_objects_atlas.png.\n");
            sb.Append("order,kind,name,angle,variant,x,y,w,h,footX,footY,atlasX,atlasY,group,village\n");
            for (int k = 0; k < objs.Count; k++)
            {
                var o = objs[k]; if (o.px == null) continue;
                string group = o.kind == "building" ? "house" : o.kind, village = "0";
                if (rows.TryGetValue(o.id, out var f) && f.Length > 14) { group = f[13]; village = f[14]; }
                sb.Append(o.id).Append(',').Append(o.kind).Append(',').Append(o.name).Append(',').Append(o.angle).Append(',').Append(o.variant).Append(',')
                  .Append(o.x).Append(',').Append(o.y).Append(',').Append(o.w).Append(',').Append(o.h).Append(',')
                  .Append(o.footX).Append(',').Append(o.footY).Append(',').Append(ax[k]).Append(',').Append(ay[k]).Append(',').Append(group).Append(',').Append(village).Append('\n');
            }
            return sb.ToString();
        }
    }
}
