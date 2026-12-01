using System.Collections.Generic;
using UnityEngine;

// Tiny people of a generated map (Play mode). Each one lives in a house (any building but the manor's), so there are
// never more walkers than houses. The road network comes from the DotMapRoad segments (roads and bridges, joined where
// they meet or touch, leftover pieces linked over dry land). Every walker gets a random way of spending its day:
//   Wanderer  strolls the roads (another way at every crossing), comes home, rests, goes again;
//   Commuter  goes to a place of work (the manor gate or a busy crossing), stays a while, comes back;
//   Visitor   goes into another house for a while, then home;
//   Homebody  stays in most of the time and only walks a little near home;
//   NightOwl  rests by day and walks at night (with its lantern). Everyone else goes home when night falls.
// At most `maxOutside` are out at once (big maps): past a share of it, homebodies stay in first, then visitors,
// then commuters (see Crowded).
// A walker inside a house is hidden (its GameObject off: nothing to draw). Figures are drawn on whole map pixels, slip
// between the buildings and trees by their foot (sortingOrder 2*row+3 sits after a row of objects), rise over bridge
// humps, and take the map's time of day and weather through the same material.
// Resources: the figure sprites, shadow/light shapes and materials are made once and shared, and freed in OnDestroy;
// changing `count` only adds or removes the difference; a walk allocates nothing per frame (each walker reuses its route
// list) and shortest paths are cached per starting node.
[ExecuteAlways]
public class DotMapWalkers : MonoBehaviour
{
    public enum FigureSize { Tiny, Small }
    public enum Pattern { Wanderer, Commuter, Visitor, Homebody, NightOwl, Fisher, Woodcutter, Miner }   // new ones at the end
    [Tooltip("Tiny: 1×3 픽셀(머리·옷·바지, 걸을 때 1픽셀 들썩), Small: 3×6 픽셀")] public FigureSize size = FigureSize.Tiny;
    [Tooltip("집마다 한 명씩 (영주 저택 제외). 끄면 아래 count만큼")] public bool everyHouse = true;
    [Tooltip("everyHouse를 끈 때의 사람 수. 영주 저택을 뺀 집 수보다 많을 수 없어요")] [Range(0, 200)] public int count = 0;
    [Tooltip("걷는 속도 (맵 픽셀/초)")] public float speed = 6f;
    [Tooltip("사람이 창문 불빛을 가리게 해요 (DotMapLightOccluder; 움직일 때마다 불빛을 다시 계산해서 무거워요)")] public bool blockLight = false;
    [Tooltip("행동 패턴 비율: 산책꾼, 출퇴근, 이웃 방문, 집돌이, 밤 산책꾼, 낚시꾼, 나무꾼, 광부")] public float[] patternWeights = { 25, 25, 20, 20, 10, 8, 8, 8 };
    [Tooltip("밤(사람들이 집에 들어가는 시간): 시작 시각과 끝 시각")] public Vector2 nightHours = new Vector2(20f, 5.5f);
    [Tooltip("해가 떠 있는 동안만 다녀요 (해가 지면 집으로, 해가 뜨면 밖으로). 끄면 nightHours")] public bool followSun = true;
    public Material material;   // DotMap/Atmosphere, so walkers follow day and night (null: plain sprites)

    // road graph in map-local units
    readonly List<Vector2> nodes = new List<Vector2>();
    readonly List<int[]> edges = new List<int[]>();          // { a, b, kind: 0 road, 1 bridge, 2 across open ground }
    readonly List<List<int>> adj = new List<List<int>>();    // node -> edge ids
    float[] footY; int[] footRow;                             // objects by draw order, for sorting walkers among them
    readonly List<Vector2> doors = new List<Vector2>();       // one per house: the spot in front of its door (its foot)
    readonly List<Vector2> works = new List<Vector2>();       // places of work: the manor gate, busy crossings
    DotMapAtmosphere atmosphere;

    public int NodeCount => nodes.Count;
    public int EdgeCount => edges.Count;
    public int WalkerCount => walkers.Count;
    public int HouseCount => doors.Count;
    public int MaxWalkers => doors.Count;
    public int OutsideCount { get { int n = 0; foreach (var w in walkers) if (w.state != State.Inside) n++; return n; } }

    public void Init(DotMapRoad[] roads, DotMapObject[] objects, Material mat, Texture2D waterMask = null, List<DotMapLayers.Entry> fixedTrees = null)
    {
        material = mat;
        BuildGraph(roads);
        // the castle's ground (user choice): nobody walks around or through it; the road ends at its gate
        castleRects.Clear();
        foreach (var o in objects)
            if (o.spriteName != null && o.spriteName.StartsWith("buildings/castle_", System.StringComparison.Ordinal))
            { var lp = (Vector2)o.transform.localPosition; castleRects.Add(new Vector4(lp.x - 1, lp.y - 1, lp.x + o.boxSize.x + 1, lp.y + o.boxSize.y + 1)); }
        LinkPieces(waterMask);
        var objs = new List<DotMapObject>(objects); objs.Sort((a, b) => a.order.CompareTo(b.order));
        // every object's foot in draw order, the merged trees (DotMapTrees) included
        var feet = new List<(int order, float y, int row)>(objs.Count + (fixedTrees != null ? fixedTrees.Count : 0));
        foreach (var o in objs) feet.Add((o.order, o.foot.y, o.row));
        if (fixedTrees != null) foreach (var e in fixedTrees) feet.Add((e.order, e.localFootY, e.row));
        feet.Sort((a, b) => a.order.CompareTo(b.order));
        footY = new float[feet.Count]; footRow = new int[feet.Count];
        for (int i = 0; i < feet.Count; i++) { footY[i] = feet[i].y; footRow[i] = feet[i].row; }
        // homes: every building that isn't the manor's; work: the manor gate (below its keep) and the busiest crossings
        doors.Clear(); works.Clear(); mines.Clear(); homeIndex.Clear(); Vector2 manorSum = Vector2.zero; int manorN = 0; float manorLow = float.MaxValue;
        foreach (var o in objs)
        {
            if (o.kind != "building") continue;
            if (o.group == "manor") { manorSum += o.foot; manorN++; manorLow = Mathf.Min(manorLow, o.foot.y); continue; }
            if (o.group == "mine") { mines.Add(o.foot + new Vector2(0, -1)); continue; }
            if (o.group == "ruin") continue;   // an abandoned house: nobody lives there   // the miners' work, nobody's home
            if (o.group == "special") { works.Add(o.foot + new Vector2(0, -1)); continue; }   // the inn, smithy, chapel, boathouse: places to go, not homes
            homeIndex[o] = doors.Count; doors.Add(o.foot + new Vector2(0, -1));
        }
        away = new bool[doors.Count];
        if (manorN > 0) works.Add(new Vector2(manorSum.x / manorN, manorLow - 3));
        for (int i = 0; i < nodes.Count; i++) if (adj[i].Count >= 3) works.Add(nodes[i]);
        if (works.Count == 0 && nodes.Count > 0) works.Add(nodes[0]);
        pathCache.Clear();
        atmosphere = GetComponent<DotMapAtmosphere>();
        BuildSpots(objs, fixedTrees);
    }

    // ---- graph: segments split where another segment's end touches them, ends closer than 3 px merged ----
    void BuildGraph(DotMapRoad[] roads)
    {
        nodes.Clear(); edges.Clear(); adj.Clear(); nodeGrid.Clear();
        var segs = new List<(Vector2 a, Vector2 b, bool bridge)>();
        foreach (var r in roads) if ((r.end - r.start).sqrMagnitude > 0.25f) segs.Add((r.start, r.end, r.bridge));
        var ends = new List<Vector2>(); foreach (var s in segs) { ends.Add(s.a); ends.Add(s.b); }
        // ends by 8 px cell: a segment looks only at the ends near it (a 4x map has thousands of segments)
        const float EC = 8f; var endGrid = new Dictionary<long, List<int>>();
        for (int i = 0; i < ends.Count; i++) { long key = Key(Mathf.FloorToInt(ends[i].x / EC), Mathf.FloorToInt(ends[i].y / EC)); if (!endGrid.TryGetValue(key, out var l)) endGrid[key] = l = new List<int>(); l.Add(i); }
        var near = new List<int>();
        foreach (var s in segs)
        {
            var ts = new List<float> { 0f, 1f };
            Vector2 d = s.b - s.a; float l2 = d.sqrMagnitude;
            near.Clear();
            int gx0 = Mathf.FloorToInt((Mathf.Min(s.a.x, s.b.x) - 3f) / EC), gx1 = Mathf.FloorToInt((Mathf.Max(s.a.x, s.b.x) + 3f) / EC);
            int gy0 = Mathf.FloorToInt((Mathf.Min(s.a.y, s.b.y) - 3f) / EC), gy1 = Mathf.FloorToInt((Mathf.Max(s.a.y, s.b.y) + 3f) / EC);
            for (int gy = gy0; gy <= gy1; gy++) for (int gx = gx0; gx <= gx1; gx++) if (endGrid.TryGetValue(Key(gx, gy), out var l)) near.AddRange(l);
            near.Sort();   // the ends in their list order, as before (equal t values sort the same either way)
            foreach (int pi in near)
            {
                var p = ends[pi];
                float t = Vector2.Dot(p - s.a, d) / l2; if (t <= 0.02f || t >= 0.98f) continue;
                if ((s.a + d * t - p).sqrMagnitude < 2.5f * 2.5f) ts.Add(t);   // a T-junction: another road ends on this one
            }
            ts.Sort();
            for (int k = 0; k + 1 < ts.Count; k++)
            {
                Vector2 pa = s.a + d * ts[k], pb = s.a + d * ts[k + 1];
                int na = Node(pa), nb = Node(pb); if (na == nb) continue;
                int id = edges.Count; edges.Add(new[] { na, nb, s.bridge ? 1 : 0 }); adj[na].Add(id); adj[nb].Add(id);
            }
        }
    }

    // Roads often stop at open ground: every road leaves the plaza's edge on its own, and the hand-made layout leaves a
    // gap across the plaza. Join the pieces where they come closest, walking straight over land (never over water,
    // at most `maxLink` px), nearest pair first, until one piece is left or nothing more can be joined.
    [Tooltip("길 조각을 땅 위로 이어 걸을 수 있는 최대 거리 (맵 픽셀)")] public float maxLink = 160f;
    // the water mask (red = open water), kept for the whole walk: nobody ever crosses water except on a bridge
    // (one flag per map pixel: the mask itself is the 1x map, 2 px per map pixel, about 50 MB as colours on a 4x map)
    bool[] wetMap; int mapW = 440, mapH = 450;
    readonly List<Vector4> castleRects = new List<Vector4>();   // x0, y0, x1, y1 (local): no walking there, like water
    bool wet(Vector2 p)
    {
        foreach (var c in castleRects) if (p.x >= c.x && p.x <= c.z && p.y >= c.y && p.y <= c.w) return true;
        if (wetMap == null) return false;
        int mx = Mathf.FloorToInt(p.x + mapW / 2f), my = Mathf.FloorToInt(mapH / 2f - p.y);
        if (mx < 0 || my < 0 || mx >= mapW || my >= mapH) return true;
        return wetMap[my * mapW + mx];
    }
    // a straight walk from a to b stays on land (checked every map pixel)
    bool DryLine(Vector2 a, Vector2 b)
    {
        int n = Mathf.CeilToInt(Vector2.Distance(a, b));
        for (int k = 1; k < n; k++) if (wet(Vector2.Lerp(a, b, k / (float)n))) return false;
        return true;
    }
    void LinkPieces(Texture2D water)
    {
        wetMap = null; mapW = 440; mapH = 450;
        if (water != null && water.isReadable)
        {
            var wp = water.GetPixels32(); int ww = water.width, wh = water.height;
            mapW = ww / 2; mapH = wh / 2; wetMap = new bool[mapW * mapH];
            for (int my = 0; my < mapH; my++) for (int mx = 0; mx < mapW; mx++) wetMap[my * mapW + mx] = wp[(wh - 1 - my * 2) * ww + mx * 2].r > 128;
        }
        // node pairs closer than maxLink come from neighbouring cells of a maxLink grid; the pick is the same as over all
        // pairs: the shortest dry link, ties to the first pair in (i, j) order
        float lc = Mathf.Max(1f, maxLink); var grid = new Dictionary<long, List<int>>();
        for (int i = 0; i < nodes.Count; i++) { long key = Key(Mathf.FloorToInt(nodes[i].x / lc), Mathf.FloorToInt(nodes[i].y / lc)); if (!grid.TryGetValue(key, out var l)) grid[key] = l = new List<int>(); l.Add(i); }
        var cand = new List<int>();
        for (int guard = 0; guard < 64; guard++)
        {
            var comp = ComponentIds(); int nComp = 0; foreach (int c in comp) nComp = Mathf.Max(nComp, c + 1);
            if (nComp <= 1) return;
            int bi = -1, bj = -1; float bd = float.MaxValue;
            for (int i = 0; i < nodes.Count; i++)
            {
                int cx = Mathf.FloorToInt(nodes[i].x / lc), cy = Mathf.FloorToInt(nodes[i].y / lc);
                cand.Clear();
                for (int gy = cy - 1; gy <= cy + 1; gy++) for (int gx = cx - 1; gx <= cx + 1; gx++) if (grid.TryGetValue(Key(gx, gy), out var l)) foreach (int j in l) if (j > i) cand.Add(j);
                cand.Sort();
                foreach (int j in cand)
                {
                    if (comp[i] == comp[j]) continue;
                    float d = Vector2.Distance(nodes[i], nodes[j]); if (d >= bd || d > maxLink) continue;
                    bool dry = true; int n = Mathf.CeilToInt(d);
                    for (int k = 1; k < n && dry; k++) if (wet(Vector2.Lerp(nodes[i], nodes[j], k / (float)n))) dry = false;
                    if (dry) { bd = d; bi = i; bj = j; }
                }
            }
            if (bi < 0) return;
            int id = edges.Count; edges.Add(new[] { bi, bj, 2 }); adj[bi].Add(id); adj[bj].Add(id);   // 2 = across open ground
        }
    }

    int[] ComponentIds()
    {
        var id = new int[nodes.Count]; for (int i = 0; i < id.Length; i++) id[i] = -1;
        int c = 0; var stack = new Stack<int>();
        for (int i = 0; i < nodes.Count; i++)
        {
            if (id[i] >= 0) continue; stack.Push(i); id[i] = c;
            while (stack.Count > 0) { int n = stack.Pop(); foreach (int e in adj[n]) { int m = Other(e, n); if (id[m] < 0) { id[m] = c; stack.Push(m); } } }
            c++;
        }
        return id;
    }
    // how many separate pieces the road network has (1 = every road reaches every other)
    public int Components() { int n = 0; foreach (int c in ComponentIds()) n = Mathf.Max(n, c + 1); return n; }

    // the first node within 3 px, else a new one; nodes are found through a 4 px grid (same answer as a scan in order)
    readonly Dictionary<long, List<int>> nodeGrid = new Dictionary<long, List<int>>();
    static long Key(int gx, int gy) { return ((long)gx << 32) ^ (uint)gy; }
    int Node(Vector2 p)
    {
        const float NC = 4f; int cx = Mathf.FloorToInt(p.x / NC), cy = Mathf.FloorToInt(p.y / NC), best = -1;
        for (int gy = cy - 1; gy <= cy + 1; gy++) for (int gx = cx - 1; gx <= cx + 1; gx++)
            if (nodeGrid.TryGetValue(Key(gx, gy), out var l)) foreach (int i in l) if ((best < 0 || i < best) && (nodes[i] - p).sqrMagnitude < 9f) best = i;
        if (best >= 0) return best;
        nodes.Add(p); adj.Add(new List<int>());
        long k = Key(cx, cy); if (!nodeGrid.TryGetValue(k, out var cell)) nodeGrid[k] = cell = new List<int>(); cell.Add(nodes.Count - 1);
        return nodes.Count - 1;
    }
    int Other(int e, int n) { return edges[e][0] == n ? edges[e][1] : edges[e][0]; }
    float EdgeLength(int e) { return Vector2.Distance(nodes[edges[e][0]], nodes[edges[e][1]]); }

    // ---- shortest paths on the road graph, cached per starting node (Dijkstra; the graph is a few hundred nodes) ----
    readonly Dictionary<int, (float[] dist, int[] prev)> pathCache = new Dictionary<int, (float[], int[])>();
    (float[] dist, int[] prev) From(int src)
    {
        if (pathCache.TryGetValue(src, out var r)) return r;
        int n = nodes.Count; var dist = new float[n]; var prev = new int[n]; var done = new bool[n];
        for (int i = 0; i < n; i++) { dist[i] = float.MaxValue; prev[i] = -1; }
        dist[src] = 0;
        // a heap ordered by (distance, node index): it settles the nodes in the same order as scanning for the smallest
        // distance (lowest index first), so routes are the same, in n log n instead of n * n (thousands of nodes on 4x)
        heapD.Clear(); heapN.Clear(); Push(0, src);
        while (heapD.Count > 0)
        {
            float best = heapD[0]; int u = heapN[0]; Pop();
            if (done[u] || best > dist[u]) continue;
            done[u] = true;
            foreach (int e in adj[u]) { int v = Other(e, u); float d = best + EdgeLength(e); if (d < dist[v]) { dist[v] = d; prev[v] = u; Push(d, v); } }
        }
        r = (dist, prev); pathCache[src] = r; return r;
    }
    readonly List<float> heapD = new List<float>(); readonly List<int> heapN = new List<int>();
    bool HLess(int a, int b) { return heapD[a] < heapD[b] || (heapD[a] == heapD[b] && heapN[a] < heapN[b]); }
    void HSwap(int a, int b) { float td = heapD[a]; heapD[a] = heapD[b]; heapD[b] = td; int tn = heapN[a]; heapN[a] = heapN[b]; heapN[b] = tn; }
    void Push(float d, int v)
    {
        heapD.Add(d); heapN.Add(v); int i = heapD.Count - 1;
        while (i > 0) { int p = (i - 1) / 2; if (!HLess(i, p)) break; HSwap(i, p); i = p; }
    }
    void Pop()
    {
        int last = heapD.Count - 1; heapD[0] = heapD[last]; heapN[0] = heapN[last]; heapD.RemoveAt(last); heapN.RemoveAt(last);
        int i = 0;
        while (true)
        {
            int l = 2 * i + 1, rr = l + 1, m = i;
            if (l < heapD.Count && HLess(l, m)) m = l;
            if (rr < heapD.Count && HLess(rr, m)) m = rr;
            if (m == i) break; HSwap(i, m); i = m;
        }
    }
    // nearest point of the road network to p: edge, parameter from its first node, the point, and how far it is
    void Nearest(Vector2 p, out int edge, out float t, out Vector2 at, out float far)
    {
        edge = -1; t = 0; at = p; far = float.MaxValue;
        for (int e = 0; e < edges.Count; e++)
        {
            Vector2 a = nodes[edges[e][0]], b = nodes[edges[e][1]], d = b - a; float l2 = d.sqrMagnitude;
            float u = l2 > 0 ? Mathf.Clamp01(Vector2.Dot(p - a, d) / l2) : 0; Vector2 q = a + d * u; float dd = (p - q).sqrMagnitude;
            if (dd < far) { far = dd; edge = e; t = u; at = q; }
        }
        far = Mathf.Sqrt(far);
    }
    // the nearest road point reachable from p in a straight line over land (a house by the river must not step onto
    // the far bank's road): the nearest one if that walk is dry, else the next nearest that is; -1 when none is
    readonly List<KeyValuePair<float, int>> nearCand = new List<KeyValuePair<float, int>>();
    void NearestDry(Vector2 p, out int edge, out float t, out Vector2 at)
    {
        Nearest(p, out edge, out t, out at, out _);
        if (edge < 0 || DryLine(p, at)) return;
        nearCand.Clear();
        for (int e = 0; e < edges.Count; e++)
        {
            Vector2 a = nodes[edges[e][0]], b = nodes[edges[e][1]], d = b - a; float l2 = d.sqrMagnitude;
            float u = l2 > 0 ? Mathf.Clamp01(Vector2.Dot(p - a, d) / l2) : 0;
            nearCand.Add(new KeyValuePair<float, int>((p - (a + d * u)).sqrMagnitude, e));
        }
        nearCand.Sort((x, y) => x.Key != y.Key ? x.Key.CompareTo(y.Key) : x.Value.CompareTo(y.Value));
        for (int k = 0; k < nearCand.Count && k < 64; k++)
        {
            int e = nearCand[k].Value; Vector2 a = nodes[edges[e][0]], b = nodes[edges[e][1]], d = b - a; float l2 = d.sqrMagnitude;
            float u = l2 > 0 ? Mathf.Clamp01(Vector2.Dot(p - a, d) / l2) : 0; Vector2 q = a + d * u;
            if (DryLine(p, q)) { edge = e; t = u; at = q; return; }
        }
        edge = -1; t = 0; at = p;
    }

    // ---- 3x6 px figures, two frames (legs apart / together) ----
    static readonly Color32 Skin = new Color32(224, 180, 140, 255), Hair = new Color32(58, 42, 34, 255), Pants = new Color32(47, 53, 64, 255);
    static readonly Color32[] Shirts =
    {
        new Color32(184, 74, 58, 255), new Color32(63, 107, 138, 255), new Color32(201, 162, 69, 255),
        new Color32(93, 122, 74, 255), new Color32(138, 90, 138, 255), new Color32(214, 206, 188, 255),
    };
    readonly Dictionary<int, Sprite[]> figures = new Dictionary<int, Sprite[]>();
    readonly List<Object> made = new List<Object>();         // runtime textures, sprites and materials (shared, freed in OnDestroy)
    Sprite[] Figure(int v)
    {
        int key = v + (size == FigureSize.Small ? 100 : 0);
        if (figures.TryGetValue(key, out var f)) return f;
        var shirt = Shirts[v % Shirts.Length]; var clear = new Color32(0, 0, 0, 0);
        string[][] rows = size == FigureSize.Small
            ? new[]
            {
                new[] { ".h.", ".s.", "ccc", ".c.", "p.p", "p.p" },   // step: legs apart
                new[] { ".h.", ".s.", "ccc", ".c.", ".p.", ".p." },   // legs together
                new[] { "...", "...", ".h.", ".s.", "ccc", "cpp" },   // sitting: two rows lower, legs out in front
            }
            : new[]
            {
                new[] { ".", "s", "c", "p" },   // head, shirt, legs, standing on the road
                new[] { "s", "c", "p", "." },   // the step: the whole body one pixel up
                new[] { ".", ".", "s", "c" },   // sitting: one pixel lower, the legs hidden
            };
        int w = rows[0][0].Length, h = rows[0].Length;
        f = new Sprite[rows.Length];
        for (int k = 0; k < rows.Length; k++)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                char c = rows[k][y][x];
                px[(h - 1 - y) * w + x] = c == 'h' ? Hair : c == 's' ? Skin : c == 'c' ? shirt : c == 'p' ? Pants : clear;
            }
            tex.SetPixels32(px); tex.Apply(false);
            f[k] = Sprite.Create(tex, new Rect(0, 0, w, h), Vector2.zero, 1f, 0, SpriteMeshType.FullRect);
            f[k].hideFlags = HideFlags.DontSave; made.Add(tex); made.Add(f[k]);
        }
        figures[key] = f; return f;
    }

    // ---- shadow and lantern ----
    [Tooltip("발 아래에 해 그림자를 그려요 (밤·비에는 사라져요)")] public bool shadows = true;
    [Tooltip("밤에 등불을 들고 다녀요: 손에 밝은 픽셀 하나 + 발밑을 따뜻하게 밝히는 빛 (창문 불빛이 켜질 때 함께 켜져요)")] public bool lanterns = true;
    [Tooltip("등불 빛이 앞을 가린 나무 사이로 조금 새어 나와요 (건물은 빛을 막아요)")] public bool leakThroughTrees = true;
    [Tooltip("나무 사이로 새는 등불 빛의 세기 (0~1)")] [Range(0, 1)] public float leakStrength = 0.35f;
    Material shadowMat, lanternMat, glowMat, leakMat;
    const int LeakOrder = 32000;   // above every object (objects use 2 * row + 2, a few thousand at most)
    readonly Dictionary<int, Sprite> shadowShapes = new Dictionary<int, Sprite>();
    Sprite glowShape;
    Material ShaderMat(ref Material m, string name)
    {
        if (m != null) return m;
        var sh = Shader.Find(name); if (sh == null) return null;
        m = new Material(sh) { hideFlags = HideFlags.DontSave }; made.Add(m); return m;
    }
    Material LeakMat()
    {
        if (leakMat == null && ShaderMat(ref leakMat, "DotMap/Glow") != null) { leakMat.name = "DotMap lantern through leaves"; leakMat.SetFloat("_Leak", 1); }
        if (leakMat != null) leakMat.SetFloat("_LeakK", leakStrength);
        return leakMat;
    }
    // a one-pixel row right under the feet, centred on the figure: 3 px for the tiny figure, 5 px for the small one
    Sprite ShadowShape(int w)
    {
        if (shadowShapes.TryGetValue(w, out var s)) return s;
        var tex = new Texture2D(w, 1, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
        var px = new Color32[w]; for (int i = 0; i < w; i++) px[i] = new Color32(255, 255, 255, 255);
        tex.SetPixels32(px); tex.Apply(false);
        s = Sprite.Create(tex, new Rect(0, 0, w, 1), Vector2.zero, 1f, 0, SpriteMeshType.FullRect); s.hideFlags = HideFlags.DontSave;
        made.Add(tex); made.Add(s); shadowShapes[w] = s; return s;
    }
    // the light pool: a 9x5 ellipse (oblique ground) in three stepped bands, strength in the red channel
    Sprite GlowShape()
    {
        if (glowShape != null) return glowShape;
        const int W = 9, H = 5; var tex = new Texture2D(W, H, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
        var px = new Color32[W * H];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            float dx = (x + 0.5f - W / 2f) / (W / 2f), dy = (y + 0.5f - H / 2f) / (H / 2f), d = Mathf.Sqrt(dx * dx + dy * dy);
            byte band = d < 0.45f ? (byte)255 : d < 0.75f ? (byte)150 : d < 1.0f ? (byte)75 : (byte)0;
            px[y * W + x] = new Color32(band, 0, 0, band > 0 ? (byte)255 : (byte)0);
        }
        tex.SetPixels32(px); tex.Apply(false);
        glowShape = Sprite.Create(tex, new Rect(0, 0, W, H), Vector2.zero, 1f, 0, SpriteMeshType.FullRect); glowShape.hideFlags = HideFlags.DontSave;
        made.Add(tex); made.Add(glowShape); return glowShape;
    }

    // ---- walkers ----
    enum State { Inside, Walking, Standing, Resting, Working }   // Resting: sitting beside the road on a stroll (the walk goes on after); Working: fishing or chopping at the spot
    enum Goal { Home, Work, Visit, Stroll }
    class Walker
    {
        public GameObject go; public Transform t; public SpriteRenderer sr, shadow, lantern, glow, leak; public Sprite[] frames;
        public int home; public Pattern pattern; public Vector2 work;
        public State state; public float timer; public Goal goal; public int visit = -1;
        public readonly List<Vector2> route = new List<Vector2>(); public readonly List<byte> bridge = new List<byte>();   // reused every walk
        public int seg; public float segDist; public Vector2 pos; public float anim; public bool left;
        public int restAt = -1;   // the route point beside the road where it sits down (-1: none planned)
        public bool inMine;   // a miner at work underground (out of sight, its home empty)
        public Vector2 spot; public bool spotLeft; public SpriteRenderer tool;   // fishers and woodcutters: their place and tool
        public SpriteRenderer bobber, ripple; public int castK; public float castTimer, rippleAt;   // the fisher's float and rings
        public float dusk, dawn; public bool wasNight;   // its own hours: home this long after sunset (less than 0: before), out this long after sunrise
    }
    readonly List<Walker> walkers = new List<Walker>();
    bool wasPlaying; FigureSize builtSize; bool builtShadows, builtLanterns, builtLeak;

    // each walker's own night: everyone keeps their own hours around sunset and sunrise (user choice: they don't all go
    // home at once) - home from `duskBefore` hours before sunset to `duskAfter` after, out again up to `dawnSpread` hours
    // after sunrise
    [Tooltip("해 지기 몇 시간 전부터 사람들이 하나둘 집에 가요")] [Range(0, 3)] public float duskBefore = 1f;
    [Tooltip("해 진 뒤 몇 시간까지 모두 집에 가요")] [Range(0, 3)] public float duskAfter = 0.5f;
    [Tooltip("해 뜬 뒤 몇 시간에 걸쳐 사람들이 하나둘 나와요")] [Range(0, 3)] public float dawnSpread = 1f;
    [Tooltip("늦게까지 일하는 일꾼(출퇴근·낚시·나무·광부)의 비율")] [Range(0, 1)] public float lateShare = 0.25f;
    [Tooltip("늦게까지 일하는 일꾼이 해 진 뒤 일하는 시간 (빛의 시간, 최소~최대)")] public Vector2 lateHours = new Vector2(1f, 4f);
    bool Night(Walker w)
    {
        if (atmosphere == null) return false;
        float h = atmosphere.SunHour;   // the light's hour: follows the real sunset when the atmosphere does
        float a, b;
        // out while the sun is up (user choice): night from sunset to sunrise, the real ones with the real sun
        if (followSun) { a = DotMapAtmosphere.ModelSunset; b = DotMapAtmosphere.ModelSunrise; } else { a = nightHours.x; b = nightHours.y; }
        a = Mathf.Repeat(a + w.dusk, 24f); b = Mathf.Repeat(b + w.dawn, 24f);
        return a > b ? (h >= a || h < b) : (h >= a && h < b);
    }

    void Update()
    {
        if (Application.isPlaying != wasPlaying) { wasPlaying = Application.isPlaying; if (!wasPlaying) RemoveAll(); }
        if (!Application.isPlaying) return;
        Tick(Time.deltaTime);
    }
    void OnDisable() { RemoveAll(); }
    void OnDestroy()
    {
        RemoveAll();
        foreach (var o in made) if (o != null) { if (Application.isPlaying) Destroy(o); else DestroyImmediate(o); }
        made.Clear(); figures.Clear(); shadowShapes.Clear(); shadowMat = null; lanternMat = null; glowMat = null; leakMat = null; glowShape = null;
        pathCache.Clear();
    }

    // walk everyone for `seconds` right now, also outside Play mode (tests, a still preview in the Editor)
    public void Simulate(float seconds, float dt = 0.05f) { for (float s = 0; s < seconds; s += dt) Tick(dt); }

    void Tick(float dt)
    {
        // a change of look rebuilds the figures; a change of count only adds or removes the difference
        if (size != builtSize || shadows != builtShadows || lanterns != builtLanterns || leakThroughTrees != builtLeak) RemoveAll();
        int want = everyHouse ? doors.Count : Mathf.Min(count, doors.Count); if (edges.Count == 0) want = 0;
        while (walkers.Count > want) { var w = walkers[walkers.Count - 1]; Free(w); walkers.RemoveAt(walkers.Count - 1); }
        if (walkers.Count < want) AddWalkers(want - walkers.Count);
        // night falls (or day breaks for the night owls): whoever is out on an errand turns home right away, instead of
        // finishing the walk first (with a fast clock the night could be over before they got anywhere)
        // rain or snow sets in: whoever is out for a stroll heads home (errands to work or a neighbour go on)
        bool wetNow = Wet();
        if (wetNow && !wasWet)
            foreach (var w in walkers) if (w.state != State.Inside && (w.goal == Goal.Stroll || w.state == State.Working)) { HideTool(w); Walk(w, Goal.Home, doors[w.home]); }
        wasWet = wetNow;
        foreach (var w in walkers)   // (each at their own hour)
        {
            bool n = Night(w); if (n == w.wasNight) continue;
            if ((w.state != State.Inside || w.inMine) && w.goal != Goal.Home && (w.pattern == Pattern.NightOwl) != n) Walk(w, Goal.Home, doors[w.home]);   // (a miner comes up out of the mine)
            w.wasNight = n;
        }
        // the walkers live by the game's clock: when it runs fast their steps, rests and errands run as much faster
        float pace = Pace();
        outsideNow = 0; foreach (var w in walkers) if (w.state != State.Inside) outsideNow++;
        foreach (var w in walkers) { bool was = w.state != State.Inside; Step(w, dt * pace, w.wasNight); bool now = w.state != State.Inside; if (was != now) outsideNow += now ? 1 : -1; }
        // whose home is empty right now (out, or inside a neighbour's): DotMapLights keeps its windows dark
        if (away != null)
        {
            System.Array.Clear(away, 0, away.Length); if (resident == null || resident.Length != away.Length) resident = new bool[away.Length]; else System.Array.Clear(resident, 0, resident.Length);
            foreach (var w in walkers) { resident[w.home] = true; if (w.state != State.Inside || w.visit >= 0 || w.inMine) away[w.home] = true; }
        }
    }
    readonly Dictionary<DotMapObject, int> homeIndex = new Dictionary<DotMapObject, int>();
    bool[] away;
    /// <summary>True while the walker who lives in this house is out (or visiting); false for a house nobody lives in,
    /// and whenever the walkers are off.</summary>
    bool[] resident;
    /// <summary>True when a walker lives in this house (false with the walkers off).</summary>
    public bool HasResident(DotMapObject house)
    {
        if (!isActiveAndEnabled || resident == null || house == null || !homeIndex.TryGetValue(house, out int i) || i >= resident.Length) return false;
        return resident[i];
    }
    public bool IsAway(DotMapObject house)
    {
        if (!isActiveAndEnabled || away == null || house == null || !homeIndex.TryGetValue(house, out int i)) return false;
        return away[i];
    }

    [Tooltip("이 하루 길이(초)에서 사람들이 보통 빠르기로 걸어요. 게임 시간이 이보다 빨리 흐르면 그만큼 빨리 움직여요")] public float naturalDayLength = 1200f;
    [Tooltip("시간이 빨리 흐를 때 사람들이 빨라지는 최대 배수")] [Range(1, 20)] public float maxPace = 8f;
    /// <summary>How much faster than normal the walkers live right now (1 unless the game's clock runs fast).</summary>
    public float Pace()
    {
        if (atmosphere == null || !atmosphere.timeFlows) return 1f;
        return Mathf.Clamp(naturalDayLength / Mathf.Max(1f, atmosphere.dayLengthSeconds), 1f, maxPace);
    }

    void RemoveAll() { foreach (var w in walkers) Free(w); walkers.Clear(); if (away != null) System.Array.Clear(away, 0, away.Length); if (resident != null) System.Array.Clear(resident, 0, resident.Length); }
    void Free(Walker w) { if (w.go != null) { if (Application.isPlaying) Destroy(w.go); else DestroyImmediate(w.go); } }

    void AddWalkers(int n)
    {
        builtSize = size; builtShadows = shadows; builtLanterns = lanterns; builtLeak = leakThroughTrees;
        // free homes, in random order: one walker per house
        var taken = new bool[doors.Count]; foreach (var w in walkers) taken[w.home] = true;
        var free = new List<int>(); for (int i = 0; i < doors.Count; i++) if (!taken[i]) free.Add(i);
        for (int i = free.Count - 1; i > 0; i--) { int j = Random.Range(0, i + 1); int tmp = free[i]; free[i] = free[j]; free[j] = tmp; }
        float wsum = 0; foreach (float x in patternWeights) wsum += Mathf.Max(0, x);
        for (int k = 0; k < n && k < free.Count; k++)
        {
            var w = MakeWalker(walkers.Count);
            w.home = free[k]; w.pos = doors[w.home];
            float u = Random.value * wsum; int p = 0;
            for (; p < patternWeights.Length - 1; p++) { u -= Mathf.Max(0, patternWeights[p]); if (u < 0) break; }
            w.pattern = (Pattern)Mathf.Clamp(p, 0, 7);
            // some workers stay late (user choice): they keep at their work 1-4 light hours after sunset, then go home
            bool worker = w.pattern == Pattern.Commuter || w.pattern == Pattern.Fisher || w.pattern == Pattern.Woodcutter || w.pattern == Pattern.Miner;
            if (worker && Random.value < lateShare) { w.dusk = Random.Range(lateHours.x, lateHours.y); w.wasNight = Night(w); }
            w.work = works[NearPick(works, w.pos)];   // a work place near home
            if (w.pattern == Pattern.Miner)   // a mine too far from home (twice workRange): a woodcutter instead (or a wanderer)
            {
                bool near = false; foreach (var m in mines) if ((m - w.pos).sqrMagnitude <= 4f * workRange * workRange) near = true;
                if (!near) w.pattern = woodSpots.Count > 0 ? Pattern.Woodcutter : Pattern.Wanderer;
            }

            w.state = State.Inside; w.timer = Random.Range(0f, 12f);   // they come out one by one
            w.go.SetActive(false);
            walkers.Add(w);
        }
    }

    Walker MakeWalker(int index)
    {
        var go = new GameObject("walker_" + index.ToString("000")) { hideFlags = HideFlags.DontSave };
        go.transform.SetParent(transform, false);
        var w = new Walker { go = go, t = go.transform, sr = go.AddComponent<SpriteRenderer>(), frames = Figure(Random.Range(0, Shirts.Length)), anim = Random.value,
                             dusk = Random.Range(-duskBefore, duskAfter), dawn = Random.Range(0f, dawnSpread) };
        w.wasNight = Night(w);
        if (material != null) w.sr.sharedMaterial = material;
        if (blockLight) go.AddComponent<DotMapLightOccluder>();
        if (shadows && ShaderMat(ref shadowMat, "DotMap/Shadow") != null)
        {
            var sgo = new GameObject("shadow") { hideFlags = HideFlags.DontSave }; sgo.transform.SetParent(go.transform, false);
            // the row below the feet, from one pixel left of them (z slightly back: drawn under the figure)
            sgo.transform.localPosition = new Vector3(-1, -1, 0.01f);
            w.shadow = sgo.AddComponent<SpriteRenderer>(); w.shadow.sharedMaterial = shadowMat; w.shadow.sprite = ShadowShape(size == FigureSize.Small ? 5 : 3);
        }
        if (lanterns && ShaderMat(ref lanternMat, "DotMap/Lantern") != null && ShaderMat(ref glowMat, "DotMap/Glow") != null)
        {
            var lgo = new GameObject("lantern") { hideFlags = HideFlags.DontSave }; lgo.transform.SetParent(go.transform, false);
            w.lantern = lgo.AddComponent<SpriteRenderer>(); w.lantern.sharedMaterial = lanternMat; w.lantern.sprite = ShadowShape(1);   // a 1x1 white pixel
            var ggo = new GameObject("lantern light") { hideFlags = HideFlags.DontSave }; ggo.transform.SetParent(go.transform, false);
            w.glow = ggo.AddComponent<SpriteRenderer>(); w.glow.sharedMaterial = glowMat; w.glow.sprite = GlowShape();
            // the same pool again over every object, lighting only leaves a little: light through the trees in front
            if (leakThroughTrees && LeakMat() != null)
            {
                var kgo = new GameObject("lantern light through leaves") { hideFlags = HideFlags.DontSave }; kgo.transform.SetParent(ggo.transform, false);
                w.leak = kgo.AddComponent<SpriteRenderer>(); w.leak.sharedMaterial = leakMat; w.leak.sprite = GlowShape(); w.leak.sortingOrder = LeakOrder;
            }
        }
        return w;
    }

    // ---- what to do next: a walker is at a door (inside or just out), or standing somewhere ----
    void Decide(Walker w, bool night)
    {
        bool atHome = (w.pos - doors[w.home]).sqrMagnitude < 4f;
        bool owl = w.pattern == Pattern.NightOwl;
        bool restTime = owl ? !night : night;   // night owls rest by day
        if (restTime)
        {
            if (!atHome) { Walk(w, Goal.Home, doors[w.home]); return; }
            GoIn(w, owl ? Random.Range(20f, 50f) : Random.Range(6f, 12f));   // night: look out again now and then (dawn)
            return;
        }
        if (w.state == State.Inside && w.visit >= 0) { w.visit = -1; w.go.SetActive(true); Walk(w, Goal.Home, doors[w.home]); return; }   // leaving the neighbour's
        if (!atHome)
        {
            if (w.goal == Goal.Work && w.state == State.Walking && w.pattern == Pattern.Miner) { GoIn(w, Random.Range(mineSeconds.x, mineSeconds.y)); w.inMine = true; return; }   // into the mine
            if (w.goal == Goal.Work && w.state == State.Walking && (w.pattern == Pattern.Fisher || w.pattern == Pattern.Woodcutter)) { StartWork(w); return; }
            if (w.goal == Goal.Work && w.state == State.Walking) { Stand(w, Random.Range(30f, 60f)); return; }   // at work: stay a while (long enough to be worth the walk)
            if (w.goal == Goal.Visit && w.state == State.Walking) { GoIn(w, Random.Range(6f, 15f), true); return; }
            Walk(w, Goal.Home, doors[w.home]); return;
        }
        if (w.state == State.Walking) { GoIn(w, RestTime(w.pattern)); return; }   // just came home
        // a crowd already out: the stay-at-home kinds give up their walk first (they look out again later)
        if (Crowded(w.pattern)) { GoIn(w, RestTime(w.pattern) * 0.5f + Random.Range(5f, 15f)); return; }
        // rain or snow: most stay in and look out again later
        bool wet = Wet();
        if (wet && w.pattern != Pattern.Miner && (w.pattern == Pattern.Homebody || w.pattern == Pattern.Visitor || Random.value >= wetGoOut)) { GoIn(w, RestTime(w.pattern) * 1.5f + Random.Range(5f, 15f)); return; }
        // at home and rested: out for the pattern's errand
        switch (w.pattern)
        {
            case Pattern.Commuter: Walk(w, Goal.Work, w.work); break;
            case Pattern.Miner:
                if (mines.Count == 0) { Stroll(w, Random.Range(3, 8)); break; }
                { int best = 0; for (int i = 1; i < mines.Count; i++) if ((mines[i] - doors[w.home]).sqrMagnitude < (mines[best] - doors[w.home]).sqrMagnitude) best = i; Walk(w, Goal.Work, mines[best]); } break;   // the nearest mine
            case Pattern.Fisher: case Pattern.Woodcutter:
                if ((w.pattern == Pattern.Fisher ? fishSpots : woodSpots).Count == 0) { Stroll(w, Random.Range(3, 8)); break; }
                GiveSpot(w); Walk(w, Goal.Work, w.spot); break;   // a new spot every trip
            case Pattern.Visitor:
                if (doors.Count > 1) { int v; do v = Random.Range(0, doors.Count); while (v == w.home); w.visit = v; Walk(w, Goal.Visit, doors[v]); }
                else Stroll(w, 3); break;
            case Pattern.Homebody: Stroll(w, Random.Range(1, 4)); break;
            default: Stroll(w, wet ? Random.Range(1, 4) : Random.Range(5, 13)); break;   // Wanderer, NightOwl at night (short in the rain)
        }
    }
    // ---- how many are out at once: a big map has a walker in every house (892 on 4x), but a street needs fewer.
    // Over `maxOutside` x the pattern's share, that pattern stays in: homebodies already at 50 %, visitors at 70 %,
    // commuters at 85 %, wanderers and night owls only at the full number. So the crowd thins the natural way. ----
    [Tooltip("한꺼번에 밖에 나와 있는 사람 수의 상한 (0 = 제한 없음). 넘으면 집돌이부터 집에 머물러요")] public int maxOutside = 120;
    static readonly float[] CrowdShare = { 1f, 0.85f, 0.7f, 0.5f, 1f, 0.85f, 0.85f, 0.85f };   // Wanderer, Commuter, Visitor, Homebody, NightOwl, Fisher, Woodcutter, Miner
    int outsideNow;
    bool Crowded(Pattern p)
    {
        if (Wet()) { int cap = maxOutside > 0 ? maxOutside : doors.Count; return outsideNow >= cap * CrowdShare[(int)p] * wetShare; }
        return maxOutside > 0 && outsideNow >= maxOutside * CrowdShare[(int)p];
    }
    // ---- rain and snow keep people in (user choice): strollers head home when it sets in, homebodies and visitors stay
    // in, the others go out only now and then (`wetGoOut`) and for short walks, and at most `wetShare` of the usual crowd
    // is out at once ----
    [Tooltip("비·눈이 올 때 밖에 나와 있을 수 있는 사람 수 (평소 상한에 곱하는 비율)")] [Range(0, 1)] public float wetShare = 0.3f;
    [Tooltip("비·눈이 올 때 쉬고 난 사람이 밖에 나갈 확률")] [Range(0, 1)] public float wetGoOut = 0.4f;
    bool wasWet;
    bool Wet() { return atmosphere != null && (atmosphere.RainNow > 0.5f || atmosphere.SnowNow > 0.5f); }

    static float RestTime(Pattern p)
    {
        switch (p)
        {
            case Pattern.Homebody: return Random.Range(30f, 70f);
            case Pattern.Commuter: return Random.Range(15f, 35f);
            case Pattern.Visitor: return Random.Range(15f, 35f);
            default: return Random.Range(6f, 20f);
        }
    }
    void GoIn(Walker w, float seconds, bool visiting = false)
    {
        w.state = State.Inside; w.timer = seconds; if (!visiting) w.visit = -1; HideTool(w);
        if (visiting && w.visit >= 0) w.pos = doors[w.visit];
        w.go.SetActive(false);
    }
    void Stand(Walker w, float seconds) { w.state = State.Standing; w.timer = seconds; }

    // a walk from where the walker is to `to`: out to the nearest road, along the shortest roads, then over to `to`
    void Walk(Walker w, Goal goal, Vector2 to)
    {
        w.goal = goal; w.route.Clear(); w.bridge.Clear(); w.route.Add(w.pos);
        NearestDry(w.pos, out int ea, out float ta, out Vector2 pa);
        NearestDry(to, out int eb, out float tb, out Vector2 pb);
        if (ea < 0 || eb < 0) { Unreachable(w, goal, to); return; }
        Add(w, pa, 0);
        if (ea == eb) Add(w, pb, (byte)(edges[ea][2] == 1 ? 1 : 0));
        else
        {
            // best of the four ways: leave edge a by either end, enter edge b by either end
            float best = float.MaxValue; int bu = -1, bv = -1;
            for (int i = 0; i < 2; i++)
            {
                int u = edges[ea][i]; float du = Vector2.Distance(pa, nodes[u]); var from = From(u);
                for (int j = 0; j < 2; j++)
                {
                    int v = edges[eb][j]; if (from.dist[v] == float.MaxValue) continue;
                    float c = du + from.dist[v] + Vector2.Distance(nodes[v], pb);
                    if (c < best) { best = c; bu = u; bv = v; }
                }
            }
            if (bu < 0) { Unreachable(w, goal, to); return; }   // not connected by road
            Add(w, nodes[bu], (byte)(edges[ea][2] == 1 ? 1 : 0));
            int mark = w.route.Count; var prev = From(bu).prev;
            for (int n = bv; n != bu && n >= 0; n = prev[n]) w.route.Insert(mark, nodes[n]);   // nodes after bu, in order
            for (int k = mark; k < w.route.Count; k++) w.bridge.Add(BridgeBetween(w.route[k - 1], w.route[k]));
            Add(w, pb, (byte)(edges[eb][2] == 1 ? 1 : 0));
        }
        Add(w, to, 0);
        Begin(w);
    }
    // no road leads there: straight over land if that is dry; else never over the water - home is reached out of
    // sight (the walker goes in; it can only happen to one who was put down off the network), anything else gives way
    // to a stroll on this side
    void Unreachable(Walker w, Goal goal, Vector2 to)
    {
        if (DryLine(w.pos, to)) { w.route.Clear(); w.bridge.Clear(); w.route.Add(w.pos); w.goal = goal; Add(w, to, 0); Begin(w); return; }
        if (goal == Goal.Home) { w.pos = to; GoIn(w, RestTime(w.pattern)); return; }
        w.visit = -1; Stroll(w, 3);
    }
    // a stroll: out to the road, then `hops` crossings at random (back only at a dead end), then home again later
    void Stroll(Walker w, int hops)
    {
        w.goal = Goal.Stroll; w.route.Clear(); w.bridge.Clear(); w.route.Add(w.pos);
        NearestDry(w.pos, out int e, out _, out Vector2 pa);
        if (e < 0) { Stand(w, 5f); return; }
        Add(w, pa, 0);
        int at = edges[e][Random.value < 0.5f ? 0 : 1], came = e;
        Add(w, nodes[at], (byte)(edges[e][2] == 1 ? 1 : 0));
        for (int h = 0; h < hops; h++)
        {
            var ways = adj[at]; int next = came;
            if (ways.Count > 1) { do next = ways[Random.Range(0, ways.Count)]; while (next == came); }
            else if (ways.Count == 1) next = ways[0];
            at = Other(next, at); came = next;
            Add(w, nodes[at], (byte)(edges[next][2] == 1 ? 1 : 0));
        }
        Begin(w);
    }
    void Add(Walker w, Vector2 p, byte bridge)
    {
        if ((w.route[w.route.Count - 1] - p).sqrMagnitude < 0.01f) return;
        w.route.Add(p); w.bridge.Add(bridge);
    }
    byte BridgeBetween(Vector2 a, Vector2 b)
    {
        int na = FindNode(a), nb = FindNode(b); if (na < 0 || nb < 0) return 0;
        foreach (int e in adj[na]) if (Other(e, na) == nb) return (byte)(edges[e][2] == 1 ? 1 : 0);
        return 0;
    }
    int FindNode(Vector2 p) { for (int i = 0; i < nodes.Count; i++) if ((nodes[i] - p).sqrMagnitude < 0.25f) return i; return -1; }   // look only (Node() adds)
    void Begin(Walker w)
    {
        w.state = State.Walking; w.seg = 0; w.segDist = 0; w.restAt = -1; w.inMine = false; HideTool(w);
        if (!w.go.activeSelf) w.go.SetActive(true);
        if (w.route.Count < 2) w.timer = 0;
    }

    // ---- jobs (user choice): fishers sit on a shore with a rod over the water, woodcutters chop at a tree ----
    // Spots: shore land with open water beside it (left or right, 4 px out for the float) and trees with dry ground at
    // their side, anywhere on the map that some road point reaches in a straight line over land (user choice: not only
    // near home or a road), up to 400 of each spread evenly. Every trip a worker picks a spot of its own at random;
    // with none on the map it strolls instead.
    [Tooltip("낚시하는 시간 (초, 최소~최대)")] public Vector2 fishSeconds = new Vector2(80f, 160f);
    [Tooltip("광부가 갱도 안에서 일하는 시간 (초, 최소~최대)")] public Vector2 mineSeconds = new Vector2(120f, 240f);
    readonly List<Vector2> mines = new List<Vector2>();   // the mine doors (layer group mine)
    [Tooltip("나무하는 시간 (초, 최소~최대)")] public Vector2 chopSeconds = new Vector2(60f, 120f);
    readonly List<Vector2> fishSpots = new List<Vector2>(), woodSpots = new List<Vector2>();
    readonly List<bool> fishLeft = new List<bool>(), woodLeft = new List<bool>();
    bool Reachable(Vector2 p) { NearestDry(p, out int e, out _, out _); return e >= 0; }
    // the boxes of every object drawn in front of a spot (foot lower on the screen) that could hide a worker there: a
    // spot is used only where none covers the figure (a woodcutter deep in the forest or a fisher under a crown is
    // never seen)
    readonly Dictionary<long, List<Vector4>> coverGrid = new Dictionary<long, List<Vector4>>();   // x0, y0, x1, y1 (local), w = foot y in a parallel list
    readonly Dictionary<long, List<float>> coverFoot = new Dictionary<long, List<float>>();
    const float CoverCell = 32f;
    void AddCover(float x0, float y0, float x1, float y1, float footY)
    {
        for (int gy = Mathf.FloorToInt(y0 / CoverCell); gy <= Mathf.FloorToInt(y1 / CoverCell); gy++)
            for (int gx = Mathf.FloorToInt(x0 / CoverCell); gx <= Mathf.FloorToInt(x1 / CoverCell); gx++)
            {
                long k = Key(gx, gy);
                if (!coverGrid.TryGetValue(k, out var l)) { coverGrid[k] = l = new List<Vector4>(); coverFoot[k] = new List<float>(); }
                l.Add(new Vector4(x0, y0, x1, y1)); coverFoot[k].Add(footY);
            }
    }
    bool Covered(Vector2 p)
    {
        long k = Key(Mathf.FloorToInt(p.x / CoverCell), Mathf.FloorToInt(p.y / CoverCell));
        if (!coverGrid.TryGetValue(k, out var l)) return false;
        var f = coverFoot[k];
        for (int i = 0; i < l.Count; i++)
        {
            if (f[i] >= p.y) continue;   // stands behind the spot: drawn first
            var b = l[i];
            if (p.x + 2f > b.x && p.x - 2f < b.z && p.y + 4f > b.y && p.y < b.w) return true;   // the figure (and its rod or axe) inside the box
        }
        return false;
    }
    void BuildSpots(List<DotMapObject> objs, List<DotMapLayers.Entry> fixedTrees)
    {
        fishSpots.Clear(); fishLeft.Clear(); woodSpots.Clear(); woodLeft.Clear(); coverGrid.Clear(); coverFoot.Clear();
        if (edges.Count == 0) return;
        foreach (var o in objs) { var lp = (Vector2)o.transform.localPosition; AddCover(lp.x, lp.y, lp.x + o.boxSize.x, lp.y + o.boxSize.y, o.foot.y); }
        if (fixedTrees != null) foreach (var e in fixedTrees) AddCover(e.x - mapW / 2f, mapH / 2f - (e.y + e.h), e.x + e.w - mapW / 2f, mapH / 2f - e.y, e.localFootY);
        Vector2 Local(int mx, int my) => new Vector2(mx - mapW / 2f + 0.5f, mapH / 2f - my - 0.5f);
        bool W(int mx, int my) => wetMap == null || mx < 0 || my < 0 || mx >= mapW || my >= mapH || wetMap[my * mapW + mx];
        // shores (every 3rd map pixel), then up to 400 spread evenly over them
        var shore = new List<Vector3>();
        if (wetMap != null)
            for (int my = 1; my < mapH - 1; my += 3) for (int mx = 4; mx < mapW - 4; mx += 3)
            {
                if (W(mx, my)) continue;
                bool right = W(mx + 1, my) && W(mx + 4, my) && W(mx + 4, my + 1), left = W(mx - 1, my) && W(mx - 4, my) && W(mx - 4, my + 1);
                if (right || left) { var p = Local(mx, my); shore.Add(new Vector3(p.x, p.y, right ? 0 : 1)); }
            }
        int sStride = Mathf.Max(1, shore.Count / 400);
        for (int i = 0; i < shore.Count && fishSpots.Count < 400; i += sStride)
        {
            var p = new Vector2(shore[i].x, shore[i].y); if (Covered(p) || !Reachable(p)) continue;
            fishSpots.Add(p); fishLeft.Add(shore[i].z > 0.5f);
        }
        // trees: beside the trunk, one step in front, facing it (every tree up to 3000 tried, spread over the list)
        var feet = new List<Vector2>();
        foreach (var o in objs) if (o.group == "tree") feet.Add(o.foot);
        if (fixedTrees != null) foreach (var e in fixedTrees) feet.Add(new Vector2(e.footX - mapW / 2f, e.localFootY));
        int stride = Mathf.Max(1, feet.Count / 400);
        for (int i = 0; i < feet.Count && woodSpots.Count < 400; i += stride)
        {
            bool fromLeft = ((i * 7919) & 1) == 0;
            var p = feet[i] + new Vector2(fromLeft ? -2 : 2, -1);
            if (wet(p) || Covered(p) || !Reachable(p)) continue;
            woodSpots.Add(p); woodLeft.Add(!fromLeft);   // standing left of the trunk it faces right
        }
    }
    void GiveSpot(Walker w)
    {
        var list = w.pattern == Pattern.Fisher ? fishSpots : woodSpots; var sides = w.pattern == Pattern.Fisher ? fishLeft : woodLeft;
        if (list.Count == 0) return;
        int pick = NearPick(list, doors[w.home]);   // a spot of its own choosing, not far from home
        w.spot = list[pick]; w.spotLeft = sides[pick];
    }
    // work at a fair distance (user choice: far errands left no time to work, next door was too near): one of the places
    // between `workMin` and `workRange` map px of the door, at random; with fewer than 3 there, one of the 3 nearest
    // beyond workMin (or of all, when nothing is that far)
    [Tooltip("일꾼이 일하러 가는 곳의 최대 거리 (맵 픽셀, 이 안에 3곳이 안 되면 가장 가까운 3곳 중)")] public float workRange = 120f;
    [Tooltip("일꾼이 일하러 가는 곳의 최소 거리 (맵 픽셀): 집 바로 옆에서는 일하지 않아요")] public float workMin = 40f;
    readonly List<int> nearIdx = new List<int>();
    int NearPick(List<Vector2> places, Vector2 home)
    {
        nearIdx.Clear(); float r2 = workRange * workRange, m2 = workMin * workMin;
        for (int i = 0; i < places.Count; i++) { float d = (places[i] - home).sqrMagnitude; if (d <= r2 && d >= m2) nearIdx.Add(i); }
        if (nearIdx.Count < 3)
        {
            nearIdx.Clear();
            bool anyFar = false; for (int i = 0; i < places.Count; i++) if ((places[i] - home).sqrMagnitude >= m2) anyFar = true;
            for (int i = 0; i < places.Count; i++)
            {
                if (anyFar && (places[i] - home).sqrMagnitude < m2) continue;
                nearIdx.Add(i);
                for (int k = nearIdx.Count - 1; k > 0 && (places[nearIdx[k]] - home).sqrMagnitude < (places[nearIdx[k - 1]] - home).sqrMagnitude; k--) { int t = nearIdx[k]; nearIdx[k] = nearIdx[k - 1]; nearIdx[k - 1] = t; }
                if (nearIdx.Count > 3) nearIdx.RemoveAt(3);
            }
        }
        return nearIdx[Random.Range(0, nearIdx.Count)];
    }
    void StartWork(Walker w)
    {
        w.state = State.Working; w.pos = w.spot; w.left = w.spotLeft; w.anim = Random.value;
        w.timer = w.pattern == Pattern.Fisher ? Random.Range(fishSeconds.x, fishSeconds.y) : Random.Range(chopSeconds.x, chopSeconds.y);
        SpriteRenderer Part(string name)
        {
            var g = new GameObject(name) { hideFlags = HideFlags.DontSave }; g.transform.SetParent(w.go.transform, false);
            var r = g.AddComponent<SpriteRenderer>(); if (material != null) r.sharedMaterial = material; return r;
        }
        if (w.tool == null) w.tool = Part("tool");
        w.tool.sprite = ToolSprite(w.pattern == Pattern.Fisher ? 0 : 1); w.tool.enabled = true;
        if (w.pattern == Pattern.Fisher)
        {
            if (w.bobber == null) { w.bobber = Part("float"); w.ripple = Part("ripple"); w.bobber.sprite = ToolSprite(2); }
            w.bobber.enabled = true; w.ripple.enabled = false;
            Cast(w);
        }
        PlaceWork(w);
    }
    void HideTool(Walker w)
    {
        if (w.tool != null) w.tool.enabled = false;
        if (w.bobber != null) { w.bobber.enabled = false; w.ripple.enabled = false; }
    }
    // tools are drawn in half pixels (like the live rain and snow), so they stay smaller than the figure. A sprite
    // flipped for a walker facing left mirrors around its own origin, so a part at x on the right sits at -x on the left.
    int FigW => size == FigureSize.Small ? 3 : 1;
    float HandY => size == FigureSize.Small ? 1f : 0.5f;
    // the fisher casts again every 12-20 s: the float lands 1.5-4 px out from the rod tip, wherever that is open water
    void Cast(Walker w)
    {
        float dir = w.left ? -1f : 1f; var ok = new List<int>();
        for (int k = 3; k <= 8; k++) if (wet(w.pos + new Vector2(dir * (FigW + 1.5f + k * 0.5f + 0.25f), -0.25f))) ok.Add(k);
        w.castK = ok.Count > 0 ? ok[Random.Range(0, ok.Count)] : 3;
        w.castTimer = w.anim + Random.Range(12f, 20f);   // (anim runs on the game-paced clock)

        w.rippleAt = w.anim;   // a ring where it lands
    }
    // the fisher sits with the rod out over the water, the float rocks and rings spread now and then; the woodcutter
    // swings the axe up and down at the trunk
    void PlaceWork(Walker w)
    {
        bool fisher = w.pattern == Pattern.Fisher;
        bool up = !fisher && ((int)(w.anim / 0.4f) & 1) == 0;
        Place(w, w.pos, false, 0, fisher);
        if (!fisher) w.sr.sprite = w.frames[up ? 1 : 0];
        if (w.tool == null) return;
        int order = w.sr.sortingOrder; float s = w.left ? -1f : 1f;
        w.tool.flipX = w.left; w.tool.sortingOrder = order;
        if (!fisher) { w.tool.transform.localPosition = new Vector3(s * FigW, up ? (size == FigureSize.Small ? 4f : 2f) : 0.5f, -0.01f); return; }   // axe 1 x 1.5 px
        if (w.bobber == null) return;
        if (w.anim >= w.castTimer) Cast(w);
        // rod 1.5 x 1.5 px from the hand, the float out on the water (no line: user choice)
        w.tool.transform.localPosition = new Vector3(s * FigW, HandY, -0.01f);
        float fx = FigW + 1.5f + w.castK * 0.5f;
        // the float sits half under water (a muted red mixed with the water); now and then it goes under for a moment
        w.bobber.enabled = Mathf.Repeat(w.anim, 2.4f) >= 0.4f;
        w.bobber.flipX = w.left; w.bobber.sortingOrder = order; w.bobber.transform.localPosition = new Vector3(s * fx, 0, -0.012f);
        // rings: a small one, then a wider one, every 2.6 s (and right after a cast)
        float since = Mathf.Repeat(w.anim - w.rippleAt, 2.6f);
        w.ripple.enabled = since < 0.9f;
        if (w.ripple.enabled)
        {
            bool wide = since >= 0.45f;
            w.ripple.sprite = ToolSprite(wide ? 4 : 3); w.ripple.flipX = w.left; w.ripple.sortingOrder = order;
            float half = wide ? 1f : 0.5f;   // the ring sprite is 5 or 3 half px wide, centred on the float
            w.ripple.transform.localPosition = new Vector3(s * (fx - half), 0, -0.011f);
        }
    }
    readonly Dictionary<int, Sprite> tools = new Dictionary<int, Sprite>();
    Sprite MakeSprite(string[] rows, int key)
    {
        int w = rows[0].Length, h = rows.Length;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
        var px = new Color32[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            char c = rows[y][x];
            px[(h - 1 - y) * w + x] = c == 'r' ? new Color32(107, 74, 44, 255) : c == 'l' ? new Color32(200, 204, 196, 255) : c == 'f' ? new Color32(200, 60, 48, 255)
                                    : c == 'g' ? new Color32(150, 156, 160, 255) : c == 'w' ? new Color32(150, 170, 190, 255)
                                    : c == 'b' ? new Color32(122, 74, 70, 255) : new Color32(0, 0, 0, 0);   // b: the float, a muted red half under the water
        }
        tex.SetPixels32(px); tex.Apply(false);
        var sp = Sprite.Create(tex, new Rect(0, 0, w, h), Vector2.zero, 2f, 0, SpriteMeshType.FullRect); sp.hideFlags = HideFlags.DontSave;   // 2 texels per map pixel: half pixels
        made.Add(tex); made.Add(sp); tools[key] = sp; return sp;
    }
    // 0 rod, 1 axe (grey head over a wooden handle), 2 float, 3 small ring, 4 wide ring (pale water around the float)
    Sprite ToolSprite(int kind)
    {
        if (tools.TryGetValue(kind, out var sp)) return sp;
        string[] rows = kind == 0 ? new[] { "..r", ".r.", "r.." } : kind == 1 ? new[] { "gg", ".r", ".r" } : kind == 2 ? new[] { "b" }
                      : kind == 3 ? new[] { "w.w" } : new[] { "w...w" };
        return MakeSprite(rows, kind);
    }

    // ---- a rest beside the road (user choice): on a stroll, anywhere along the way now and then (`restChance` per 10 s
    // of walking, game-paced), the walker steps 2 px off the road onto dry land, sits for `restSeconds` and walks on;
    // never on a bridge, never in rain or snow ----
    [Tooltip("산책 중 길 옆에 앉아 쉴 확률 (걷는 10초마다)")] [Range(0, 1)] public float restChance = 0.3f;
    [Tooltip("길 옆에서 쉬는 시간 (초, 최소~최대)")] public Vector2 restSeconds = new Vector2(8f, 25f);
    // split the current segment where the walker is: out to a spot beside the road, back, and on
    void TryRest(Walker w)
    {
        int k = w.seg; if (w.bridge[k] == 1) return;   // not on a bridge
        Vector2 a = w.route[k], b = w.route[k + 1], d = b - a, at = w.pos;
        if (d.sqrMagnitude < 0.01f) return;
        d.Normalize(); var perp = new Vector2(-d.y, d.x);
        float side = Random.value < 0.5f ? 1f : -1f;
        for (int tryN = 0; tryN < 2; tryN++, side = -side)
        {
            var spot = new Vector2(Mathf.Round(at.x + perp.x * side * 2f), Mathf.Round(at.y + perp.y * side * 2f));
            if (wet(spot) || !DryLine(at, spot)) continue;
            w.route.Insert(k + 1, at); w.route.Insert(k + 2, spot); w.route.Insert(k + 3, at);
            w.bridge.Insert(k + 1, 0); w.bridge.Insert(k + 1, 0); w.bridge.Insert(k + 1, 0);   // (the last part keeps segment k's flag: 0 here)
            w.segDist = Vector2.Distance(a, at);   // still exactly where it was, now at the end of segment k
            w.restAt = k + 2; return;
        }
    }

    void Step(Walker w, float dt, bool night)
    {
        switch (w.state)
        {
            case State.Working:
                w.timer -= dt; w.anim += dt;
                if (w.timer > 0) { PlaceWork(w); return; }
                HideTool(w);
                Decide(w, night); if (w.state != State.Walking) return;   // done: home again
                break;
            case State.Resting:
                w.timer -= dt;
                if (w.timer > 0) { Place(w, w.pos, false, 0, true); return; }
                w.state = State.Walking; break;   // up again: on along the route
            case State.Inside:
            case State.Standing:
                w.timer -= dt;
                if (w.timer <= 0) Decide(w, night);
                if (w.state != State.Walking) { if (w.state == State.Standing) Place(w, w.pos, false, 0); return; }
                break;
        }
        // walking along the route
        w.segDist += speed * dt;
        while (w.seg < w.route.Count - 1)
        {
            float len = Vector2.Distance(w.route[w.seg], w.route[w.seg + 1]);
            if (w.segDist < len) break;
            w.segDist -= len; w.seg++;
            if (w.seg == w.restAt && w.seg < w.route.Count - 1)   // at the spot beside the road: sit down a while
            {
                w.restAt = -1; w.pos = w.route[w.seg]; w.segDist = 0;
                w.state = State.Resting; w.timer = Random.Range(restSeconds.x, restSeconds.y);
                Place(w, w.pos, false, 0, true); return;
            }
        }
        if (w.seg >= w.route.Count - 1)
        {
            w.pos = w.route[w.route.Count - 1];
            Decide(w, night);   // arrived
            if (w.state != State.Walking) { if (w.go.activeSelf) Place(w, w.pos, false, 0); return; }
            return;
        }
        Vector2 a = w.route[w.seg], b = w.route[w.seg + 1];
        float l = Vector2.Distance(a, b), t = l > 0 ? w.segDist / l : 0;
        w.pos = Vector2.Lerp(a, b, t);
        if (w.goal == Goal.Stroll && w.restAt < 0 && !Wet() && Random.value < restChance * dt / 10f) TryRest(w);
        float hump = w.bridge[w.seg] == 1 ? Mathf.Sin(Mathf.PI * Mathf.Clamp01(t)) * 1.5f : 0;   // over the bridge deck's arch
        if (Mathf.Abs(b.x - a.x) > 0.01f) w.left = b.x < a.x;
        w.anim += dt * speed / (size == FigureSize.Small ? 3f : 2f);
        Place(w, w.pos, true, hump);
    }

    // put the figure on whole map pixels, with its shadow and lantern, between the objects by its foot
    void Place(Walker w, Vector2 p, bool walking, float hump, bool sitting = false)
    {
        int fx = Mathf.RoundToInt(p.x), fy = Mathf.RoundToInt(p.y + hump);
        w.t.localPosition = new Vector3(size == FigureSize.Small ? fx - 1 : fx, fy, 0);
        int frame = sitting ? 2 : walking ? ((int)(w.anim * 2)) & 1 : 0;
        w.sr.sprite = w.frames[frame];
        w.sr.flipX = w.left;
        int order = SortingFor(fy);
        w.sr.sortingOrder = order;
        if (w.shadow != null) w.shadow.sortingOrder = order;   // same slot, drawn first (it sits a little further back)
        if (w.lantern != null)
        {
            // held at hand height on the walking side; it bobs with the step (the tiny figure's body rises on frame 1)
            int bob = size == FigureSize.Tiny && frame == 1 ? 1 : 0;
            int hx = size == FigureSize.Small ? (w.left ? -1 : 3) : (w.left ? -1 : 1), hy = (size == FigureSize.Small ? 2 : 1) + bob;
            w.lantern.transform.localPosition = new Vector3(hx, hy, -0.01f);
            w.glow.transform.localPosition = new Vector3(hx - 4, -2, 0.02f);   // the 9x5 pool, centred under the lantern at ground level
            w.lantern.sortingOrder = order; w.glow.sortingOrder = order;
        }
    }

    // between the objects: after every object standing higher on the screen (foot above), before the rest
    int SortingFor(float y)
    {
        if (footY == null || footY.Length == 0) return 1;
        int lo = 0, hi = footY.Length;   // footY descends with draw order (the generator draws top to bottom)
        while (lo < hi) { int mid = (lo + hi) / 2; if (footY[mid] > y) lo = mid + 1; else hi = mid; }
        return lo == 0 ? 1 : footRow[lo - 1] * 2 + 3;   // just after the row of the last object standing above (rows sort as 2 * row + 2)
    }
}
