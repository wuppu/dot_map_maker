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
    public enum Pattern { Wanderer, Commuter, Visitor, Homebody, NightOwl }
    [Tooltip("Tiny: 1×3 픽셀(머리·옷·바지, 걸을 때 1픽셀 들썩), Small: 3×6 픽셀")] public FigureSize size = FigureSize.Tiny;
    [Tooltip("집마다 한 명씩 (영주 저택 제외). 끄면 아래 count만큼")] public bool everyHouse = true;
    [Tooltip("everyHouse를 끈 때의 사람 수. 영주 저택을 뺀 집 수보다 많을 수 없어요")] [Range(0, 200)] public int count = 0;
    [Tooltip("걷는 속도 (맵 픽셀/초)")] public float speed = 6f;
    [Tooltip("사람이 창문 불빛을 가리게 해요 (DotMapLightOccluder; 움직일 때마다 불빛을 다시 계산해서 무거워요)")] public bool blockLight = false;
    [Tooltip("행동 패턴 비율: 산책꾼, 출퇴근, 이웃 방문, 집돌이, 밤 산책꾼")] public float[] patternWeights = { 25, 25, 20, 20, 10 };
    [Tooltip("밤(사람들이 집에 들어가는 시간): 시작 시각과 끝 시각")] public Vector2 nightHours = new Vector2(20f, 5.5f);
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
        doors.Clear(); works.Clear(); Vector2 manorSum = Vector2.zero; int manorN = 0; float manorLow = float.MaxValue;
        foreach (var o in objs)
        {
            if (o.kind != "building") continue;
            if (o.group == "manor") { manorSum += o.foot; manorN++; manorLow = Mathf.Min(manorLow, o.foot.y); continue; }
            if (o.group == "special") { works.Add(o.foot + new Vector2(0, -1)); continue; }   // the inn, smithy, chapel, boathouse: places to go, not homes
            doors.Add(o.foot + new Vector2(0, -1));
        }
        if (manorN > 0) works.Add(new Vector2(manorSum.x / manorN, manorLow - 3));
        for (int i = 0; i < nodes.Count; i++) if (adj[i].Count >= 3) works.Add(nodes[i]);
        if (works.Count == 0 && nodes.Count > 0) works.Add(nodes[0]);
        pathCache.Clear();
        atmosphere = GetComponent<DotMapAtmosphere>();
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
    void LinkPieces(Texture2D water)
    {
        Color32[] wp = null; int ww = 0, wh = 0;
        if (water != null && water.isReadable) { wp = water.GetPixels32(); ww = water.width; wh = water.height; }
        float mapW = ww > 0 ? ww / 2f : 440, mapH = wh > 0 ? wh / 2f : 450;   // the mask is the 1x map (2 px per map pixel)
        System.Func<Vector2, bool> wet = p =>
        {
            if (wp == null) return false;
            int mx = Mathf.FloorToInt(p.x + mapW / 2f), my = Mathf.FloorToInt(mapH / 2f - p.y);
            if (mx < 0 || my < 0 || mx >= mapW || my >= mapH) return true;
            return wp[(wh - 1 - my * 2) * ww + mx * 2].r > 128;
        };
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
            }
            : new[]
            {
                new[] { ".", "s", "c", "p" },   // head, shirt, legs, standing on the road
                new[] { "s", "c", "p", "." },   // the step: the whole body one pixel up
            };
        int w = rows[0][0].Length, h = rows[0].Length;
        f = new Sprite[2];
        for (int k = 0; k < 2; k++)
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
    enum State { Inside, Walking, Standing }
    enum Goal { Home, Work, Visit, Stroll }
    class Walker
    {
        public GameObject go; public Transform t; public SpriteRenderer sr, shadow, lantern, glow, leak; public Sprite[] frames;
        public int home; public Pattern pattern; public Vector2 work;
        public State state; public float timer; public Goal goal; public int visit = -1;
        public readonly List<Vector2> route = new List<Vector2>(); public readonly List<byte> bridge = new List<byte>();   // reused every walk
        public int seg; public float segDist; public Vector2 pos; public float anim; public bool left;
    }
    readonly List<Walker> walkers = new List<Walker>();
    bool wasPlaying; FigureSize builtSize; bool builtShadows, builtLanterns, builtLeak;

    bool Night()
    {
        if (atmosphere == null) return false;
        float h = atmosphere.timeOfDay;
        return nightHours.x > nightHours.y ? (h >= nightHours.x || h < nightHours.y) : (h >= nightHours.x && h < nightHours.y);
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
        bool night = Night();
        // night falls (or day breaks for the night owls): whoever is out on an errand turns home right away, instead of
        // finishing the walk first (with a fast clock the night could be over before they got anywhere)
        if (night != wasNight)
        {
            foreach (var w in walkers)
                if (w.state != State.Inside && w.goal != Goal.Home && (w.pattern == Pattern.NightOwl) != night) Walk(w, Goal.Home, doors[w.home]);
            wasNight = night;
        }
        // the walkers live by the game's clock: when it runs fast their steps, rests and errands run as much faster
        float pace = Pace();
        outsideNow = 0; foreach (var w in walkers) if (w.state != State.Inside) outsideNow++;
        foreach (var w in walkers) { bool was = w.state != State.Inside; Step(w, dt * pace, night); bool now = w.state != State.Inside; if (was != now) outsideNow += now ? 1 : -1; }
    }

    [Tooltip("이 하루 길이(초)에서 사람들이 보통 빠르기로 걸어요. 게임 시간이 이보다 빨리 흐르면 그만큼 빨리 움직여요")] public float naturalDayLength = 1200f;
    [Tooltip("시간이 빨리 흐를 때 사람들이 빨라지는 최대 배수")] [Range(1, 20)] public float maxPace = 8f;
    bool wasNight;
    /// <summary>How much faster than normal the walkers live right now (1 unless the game's clock runs fast).</summary>
    public float Pace()
    {
        if (atmosphere == null || !atmosphere.timeFlows) return 1f;
        return Mathf.Clamp(naturalDayLength / Mathf.Max(1f, atmosphere.dayLengthSeconds), 1f, maxPace);
    }

    void RemoveAll() { foreach (var w in walkers) Free(w); walkers.Clear(); }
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
            w.pattern = (Pattern)Mathf.Clamp(p, 0, 4);
            w.work = works[Random.Range(0, works.Count)];
            w.state = State.Inside; w.timer = Random.Range(0f, 12f);   // they come out one by one
            w.go.SetActive(false);
            walkers.Add(w);
        }
    }

    Walker MakeWalker(int index)
    {
        var go = new GameObject("walker_" + index.ToString("000")) { hideFlags = HideFlags.DontSave };
        go.transform.SetParent(transform, false);
        var w = new Walker { go = go, t = go.transform, sr = go.AddComponent<SpriteRenderer>(), frames = Figure(Random.Range(0, Shirts.Length)), anim = Random.value };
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
            if (w.goal == Goal.Work && w.state == State.Walking) { Stand(w, Random.Range(10f, 25f)); return; }   // at work: stay a while
            if (w.goal == Goal.Visit && w.state == State.Walking) { GoIn(w, Random.Range(6f, 15f), true); return; }
            Walk(w, Goal.Home, doors[w.home]); return;
        }
        if (w.state == State.Walking) { GoIn(w, RestTime(w.pattern)); return; }   // just came home
        // a crowd already out: the stay-at-home kinds give up their walk first (they look out again later)
        if (Crowded(w.pattern)) { GoIn(w, RestTime(w.pattern) * 0.5f + Random.Range(5f, 15f)); return; }
        // at home and rested: out for the pattern's errand
        switch (w.pattern)
        {
            case Pattern.Commuter: Walk(w, Goal.Work, w.work); break;
            case Pattern.Visitor:
                if (doors.Count > 1) { int v; do v = Random.Range(0, doors.Count); while (v == w.home); w.visit = v; Walk(w, Goal.Visit, doors[v]); }
                else Stroll(w, 3); break;
            case Pattern.Homebody: Stroll(w, Random.Range(1, 4)); break;
            default: Stroll(w, Random.Range(5, 13)); break;   // Wanderer, NightOwl at night
        }
    }
    // ---- how many are out at once: a big map has a walker in every house (892 on 4x), but a street needs fewer.
    // Over `maxOutside` x the pattern's share, that pattern stays in: homebodies already at 50 %, visitors at 70 %,
    // commuters at 85 %, wanderers and night owls only at the full number. So the crowd thins the natural way. ----
    [Tooltip("한꺼번에 밖에 나와 있는 사람 수의 상한 (0 = 제한 없음). 넘으면 집돌이부터 집에 머물러요")] public int maxOutside = 120;
    static readonly float[] CrowdShare = { 1f, 0.85f, 0.7f, 0.5f, 1f };   // Wanderer, Commuter, Visitor, Homebody, NightOwl
    int outsideNow;
    bool Crowded(Pattern p) { return maxOutside > 0 && outsideNow >= maxOutside * CrowdShare[(int)p]; }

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
        w.state = State.Inside; w.timer = seconds; if (!visiting) w.visit = -1;
        if (visiting && w.visit >= 0) w.pos = doors[w.visit];
        w.go.SetActive(false);
    }
    void Stand(Walker w, float seconds) { w.state = State.Standing; w.timer = seconds; }

    // a walk from where the walker is to `to`: out to the nearest road, along the shortest roads, then over to `to`
    void Walk(Walker w, Goal goal, Vector2 to)
    {
        w.goal = goal; w.route.Clear(); w.bridge.Clear(); w.route.Add(w.pos);
        Nearest(w.pos, out int ea, out float ta, out Vector2 pa, out _);
        Nearest(to, out int eb, out float tb, out Vector2 pb, out _);
        if (ea < 0 || eb < 0) { Add(w, to, 0); Begin(w); return; }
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
            if (bu < 0) { Add(w, to, 0); Begin(w); return; }   // not connected: just cut across
            Add(w, nodes[bu], (byte)(edges[ea][2] == 1 ? 1 : 0));
            int mark = w.route.Count; var prev = From(bu).prev;
            for (int n = bv; n != bu && n >= 0; n = prev[n]) w.route.Insert(mark, nodes[n]);   // nodes after bu, in order
            for (int k = mark; k < w.route.Count; k++) w.bridge.Add(BridgeBetween(w.route[k - 1], w.route[k]));
            Add(w, pb, (byte)(edges[eb][2] == 1 ? 1 : 0));
        }
        Add(w, to, 0);
        Begin(w);
    }
    // a stroll: out to the road, then `hops` crossings at random (back only at a dead end), then home again later
    void Stroll(Walker w, int hops)
    {
        w.goal = Goal.Stroll; w.route.Clear(); w.bridge.Clear(); w.route.Add(w.pos);
        Nearest(w.pos, out int e, out _, out Vector2 pa, out _);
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
        w.state = State.Walking; w.seg = 0; w.segDist = 0;
        if (!w.go.activeSelf) w.go.SetActive(true);
        if (w.route.Count < 2) w.timer = 0;
    }

    void Step(Walker w, float dt, bool night)
    {
        switch (w.state)
        {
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
        float hump = w.bridge[w.seg] == 1 ? Mathf.Sin(Mathf.PI * Mathf.Clamp01(t)) * 1.5f : 0;   // over the bridge deck's arch
        if (Mathf.Abs(b.x - a.x) > 0.01f) w.left = b.x < a.x;
        w.anim += dt * speed / (size == FigureSize.Small ? 3f : 2f);
        Place(w, w.pos, true, hump);
    }

    // put the figure on whole map pixels, with its shadow and lantern, between the objects by its foot
    void Place(Walker w, Vector2 p, bool walking, float hump)
    {
        int fx = Mathf.RoundToInt(p.x), fy = Mathf.RoundToInt(p.y + hump);
        w.t.localPosition = new Vector3(size == FigureSize.Small ? fx - 1 : fx, fy, 0);
        int frame = walking ? ((int)(w.anim * 2)) & 1 : 0;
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
