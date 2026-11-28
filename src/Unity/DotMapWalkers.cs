using System.Collections.Generic;
using UnityEngine;

// Tiny people walking along the roads of a generated map (Play mode). The road network comes from the DotMapRoad
// segments (roads and bridges, joined where they meet or touch). At every crossing a walker picks another way at
// random (it turns back only at a dead end). Each walker is a 3x6 px pixel figure with a two-frame step, drawn on whole
// map pixels; it slips between the buildings and trees by its foot (sortingOrder 2*row+3 sits after a row of objects), rises
// over bridge humps, and takes the map's time of day and weather through the same material.
[ExecuteAlways]
public class DotMapWalkers : MonoBehaviour
{
    public enum FigureSize { Tiny, Small }
    [Tooltip("Tiny: 1×3 픽셀(머리·옷·바지, 걸을 때 1픽셀 들썩), Small: 3×6 픽셀")] public FigureSize size = FigureSize.Tiny;
    [Tooltip("걷는 사람 수 (기본 0: 꺼짐)")] [Range(0, 200)] public int count = 0;
    [Tooltip("걷는 속도 (맵 픽셀/초)")] public float speed = 6f;
    [Tooltip("사람이 창문 불빛을 가리게 해요 (DotMapLightOccluder; 움직일 때마다 불빛을 다시 계산해서 무거워요)")] public bool blockLight = false;
    public Material material;   // DotMap/Atmosphere, so walkers follow day and night (null: plain sprites)

    // road graph in map-local units
    readonly List<Vector2> nodes = new List<Vector2>();
    readonly List<int[]> edges = new List<int[]>();          // { a, b, bridge (0/1) }
    readonly List<List<int>> adj = new List<List<int>>();    // node -> edge ids
    float[] footY; int[] footRow;                             // objects by draw order, for sorting walkers among them

    class Walker { public Transform t; public SpriteRenderer sr, shadow, lantern, glow; public Sprite[] frames; public int edge, from; public float dist, anim; }
    [Tooltip("밤에 등불을 들고 다녀요: 손에 밝은 픽셀 하나 + 발밑을 따뜻하게 밝히는 빛 (창문 불빛이 켜질 때 함께 켜져요)")] public bool lanterns = true;
    Material lanternMat, glowMat;
    Sprite lanternShape, glowShape;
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
    Material ShaderMat(ref Material m, string name)
    {
        if (m != null) return m;
        var sh = Shader.Find(name); if (sh == null) return null;
        m = new Material(sh) { hideFlags = HideFlags.DontSave }; made.Add(m); return m;
    }
    [Tooltip("발 아래에 해 그림자를 그려요 (밤·비에는 사라져요)")] public bool shadows = true;
    Material shadowMat;
    readonly Dictionary<int, Sprite> shadowShapes = new Dictionary<int, Sprite>();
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
    readonly List<Walker> walkers = new List<Walker>();
    readonly List<Object> made = new List<Object>();         // runtime textures and sprites to free
    bool wasPlaying;

    public int NodeCount => nodes.Count;
    public int EdgeCount => edges.Count;
    public int WalkerCount => walkers.Count;

    public void Init(DotMapRoad[] roads, DotMapObject[] objects, Material mat, Texture2D waterMask = null)
    {
        material = mat;
        BuildGraph(roads);
        LinkPieces(waterMask);
        var objs = new List<DotMapObject>(objects); objs.Sort((a, b) => a.order.CompareTo(b.order));
        footY = new float[objs.Count]; footRow = new int[objs.Count];
        for (int i = 0; i < objs.Count; i++) { footY[i] = objs[i].foot.y; footRow[i] = objs[i].row; }
    }

    // ---- graph: segments split where another segment's end touches them, ends closer than 3 px merged ----
    void BuildGraph(DotMapRoad[] roads)
    {
        nodes.Clear(); edges.Clear(); adj.Clear();
        var segs = new List<(Vector2 a, Vector2 b, bool bridge)>();
        foreach (var r in roads) if ((r.end - r.start).sqrMagnitude > 0.25f) segs.Add((r.start, r.end, r.bridge));
        var ends = new List<Vector2>(); foreach (var s in segs) { ends.Add(s.a); ends.Add(s.b); }
        foreach (var s in segs)
        {
            var ts = new List<float> { 0f, 1f };
            Vector2 d = s.b - s.a; float l2 = d.sqrMagnitude;
            foreach (var p in ends)
            {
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
        for (int guard = 0; guard < 64; guard++)
        {
            var comp = ComponentIds(); int nComp = 0; foreach (int c in comp) nComp = Mathf.Max(nComp, c + 1);
            if (nComp <= 1) return;
            int bi = -1, bj = -1; float bd = float.MaxValue;
            for (int i = 0; i < nodes.Count; i++) for (int j = i + 1; j < nodes.Count; j++)
            {
                if (comp[i] == comp[j]) continue;
                float d = Vector2.Distance(nodes[i], nodes[j]); if (d >= bd || d > maxLink) continue;
                bool dry = true; int n = Mathf.CeilToInt(d);
                for (int k = 1; k < n && dry; k++) if (wet(Vector2.Lerp(nodes[i], nodes[j], k / (float)n))) dry = false;
                if (dry) { bd = d; bi = i; bj = j; }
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
            while (stack.Count > 0) { int n = stack.Pop(); foreach (int e in adj[n]) { int m = edges[e][0] == n ? edges[e][1] : edges[e][0]; if (id[m] < 0) { id[m] = c; stack.Push(m); } } }
            c++;
        }
        return id;
    }

    int Node(Vector2 p)
    {
        for (int i = 0; i < nodes.Count; i++) if ((nodes[i] - p).sqrMagnitude < 9f) return i;
        nodes.Add(p); adj.Add(new List<int>()); return nodes.Count - 1;
    }

    // ---- 3x6 px figures, two frames (legs apart / together) ----
    static readonly Color32 Skin = new Color32(224, 180, 140, 255), Hair = new Color32(58, 42, 34, 255), Pants = new Color32(47, 53, 64, 255);
    static readonly Color32[] Shirts =
    {
        new Color32(184, 74, 58, 255), new Color32(63, 107, 138, 255), new Color32(201, 162, 69, 255),
        new Color32(93, 122, 74, 255), new Color32(138, 90, 138, 255), new Color32(214, 206, 188, 255),
    };
    readonly Dictionary<int, Sprite[]> figures = new Dictionary<int, Sprite[]>();
    Sprite[] Figure(int v)
    {
        int key = v + (size == FigureSize.Small ? 100 : 0);
        if (figures.TryGetValue(key, out var f)) return f;
        var shirt = Shirts[v % Shirts.Length]; var clear = new Color32(0, 0, 0, 0);
        // rows top to bottom; two frames per figure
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

    // ---- life cycle: walkers exist in Play mode only ----
    void Update()
    {
        if (Application.isPlaying != wasPlaying) { wasPlaying = Application.isPlaying; if (wasPlaying) Spawn(); else Despawn(); }
        if (!Application.isPlaying) return;
        if (walkers.Count != count || size != spawnedSize || shadows != spawnedShadows || lanterns != spawnedLanterns) Spawn();
        float dt = Time.deltaTime;
        foreach (var w in walkers) Step(w, dt);
    }

    void OnDisable() { Despawn(); }

    FigureSize spawnedSize; bool spawnedShadows, spawnedLanterns;
    void Spawn()
    {
        Despawn(); spawnedSize = size; spawnedShadows = shadows; spawnedLanterns = lanterns;
        if (edges.Count == 0 || count <= 0) return;
        for (int i = 0; i < count; i++)
        {
            var go = new GameObject("walker_" + i.ToString("00")) { hideFlags = HideFlags.DontSave };
            go.transform.SetParent(transform, false);
            var w = new Walker { t = go.transform, sr = go.AddComponent<SpriteRenderer>(), frames = Figure(Random.Range(0, Shirts.Length)) };
            if (material != null) w.sr.sharedMaterial = material;
            w.edge = Random.Range(0, edges.Count); w.from = edges[w.edge][Random.value < 0.5f ? 0 : 1];
            w.dist = Random.value * EdgeLength(w.edge); w.anim = Random.value;
            if (blockLight) go.AddComponent<DotMapLightOccluder>();
            if (shadows)
            {
                if (shadowMat == null) { var sh = Shader.Find("DotMap/Shadow"); if (sh != null) { shadowMat = new Material(sh) { hideFlags = HideFlags.DontSave }; made.Add(shadowMat); } }
                if (shadowMat != null)
                {
                    var sgo = new GameObject("shadow") { hideFlags = HideFlags.DontSave };
                    sgo.transform.SetParent(go.transform, false);
                    // feet at (fx, fy): the row below them, from one (tiny) or two (small) pixels left of the feet to as far right
                    // (z slightly back: drawn under the figure). The small figure's sprite already starts at fx - 1.
                    sgo.transform.localPosition = size == FigureSize.Small ? new Vector3(-1, -1, 0.01f) : new Vector3(-1, -1, 0.01f);
                    w.shadow = sgo.AddComponent<SpriteRenderer>(); w.shadow.sharedMaterial = shadowMat;
                    w.shadow.sprite = ShadowShape(size == FigureSize.Small ? 5 : 3);
                }
            }
            if (lanterns && ShaderMat(ref lanternMat, "DotMap/Lantern") != null && ShaderMat(ref glowMat, "DotMap/Glow") != null)
            {
                var lgo = new GameObject("lantern") { hideFlags = HideFlags.DontSave }; lgo.transform.SetParent(go.transform, false);
                w.lantern = lgo.AddComponent<SpriteRenderer>(); w.lantern.sharedMaterial = lanternMat; w.lantern.sprite = ShadowShape(1);   // a 1x1 white pixel
                var ggo = new GameObject("lantern light") { hideFlags = HideFlags.DontSave }; ggo.transform.SetParent(go.transform, false);
                w.glow = ggo.AddComponent<SpriteRenderer>(); w.glow.sharedMaterial = glowMat; w.glow.sprite = GlowShape();
            }
            walkers.Add(w); Step(w, 0f);
        }
    }

    void Despawn()
    {
        foreach (var w in walkers) if (w.t != null) { if (Application.isPlaying) Destroy(w.t.gameObject); else DestroyImmediate(w.t.gameObject); }
        walkers.Clear();
    }

    void OnDestroy()
    {
        Despawn();
        foreach (var o in made) if (o != null) { if (Application.isPlaying) Destroy(o); else DestroyImmediate(o); }
        made.Clear(); figures.Clear(); shadowShapes.Clear(); shadowMat = null; lanternMat = null; glowMat = null; glowShape = null;
    }

    float EdgeLength(int e) { return Vector2.Distance(nodes[edges[e][0]], nodes[edges[e][1]]); }

    // walk everyone for `seconds` right now, also outside Play mode (tests, a still preview in the Editor)
    public void Simulate(float seconds, float dt = 0.05f)
    {
        if (walkers.Count != count) Spawn();
        for (float s = 0; s < seconds; s += dt) foreach (var w in walkers) Step(w, dt);
    }
    // how many separate pieces the road network has (1 = every road reaches every other)
    public int Components()
    {
        var seen = new bool[nodes.Count]; int comps = 0; var stack = new Stack<int>();
        for (int i = 0; i < nodes.Count; i++)
        {
            if (seen[i]) continue; comps++; stack.Push(i); seen[i] = true;
            while (stack.Count > 0) { int n = stack.Pop(); foreach (int e in adj[n]) { int m = edges[e][0] == n ? edges[e][1] : edges[e][0]; if (!seen[m]) { seen[m] = true; stack.Push(m); } } }
        }
        return comps;
    }

    void Step(Walker w, float dt)
    {
        float len = EdgeLength(w.edge);
        w.dist += speed * dt;
        while (w.dist >= len && len > 0)
        {
            // arrived at the far node: pick another way at random, back only at a dead end
            w.dist -= len;
            var e = edges[w.edge]; int at = e[0] == w.from ? e[1] : e[0];
            var ways = adj[at]; int next = w.edge;
            if (ways.Count > 1) { do next = ways[Random.Range(0, ways.Count)]; while (next == w.edge); }
            w.edge = next; w.from = at; len = EdgeLength(w.edge);
        }
        var ed = edges[w.edge]; Vector2 a = nodes[w.from], b = nodes[ed[0] == w.from ? ed[1] : ed[0]];
        float t = len > 0 ? w.dist / len : 0f;
        Vector2 p = Vector2.Lerp(a, b, t);
        if (ed[2] == 1) p.y += Mathf.Sin(Mathf.PI * Mathf.Clamp01(t)) * 1.5f;   // over the bridge hump (the deck arches 1.5 px)

        // whole map pixels: the figure stands with its middle column on the road
        int fx = Mathf.RoundToInt(p.x), fy = Mathf.RoundToInt(p.y);
        w.t.localPosition = new Vector3(size == FigureSize.Small ? fx - 1 : fx, fy, 0);
        w.anim += dt * speed / (size == FigureSize.Small ? 3f : 2f);
        int frame = ((int)(w.anim * 2)) & 1;
        w.sr.sprite = w.frames[frame];
        bool left = b.x < a.x;
        w.sr.flipX = left;
        w.sr.sortingOrder = SortingFor(fy);
        if (w.shadow != null) w.shadow.sortingOrder = w.sr.sortingOrder;   // same slot, drawn first (it sits a little further back)
        if (w.lantern != null)
        {
            // held at hand height on the walking side; it bobs with the step (the tiny figure's body rises on frame 1)
            int bob = size == FigureSize.Tiny && frame == 1 ? 1 : 0;
            int hx = size == FigureSize.Small ? (left ? -1 : 3) : (left ? -1 : 1), hy = (size == FigureSize.Small ? 2 : 1) + bob;
            w.lantern.transform.localPosition = new Vector3(hx, hy, -0.01f);
            w.glow.transform.localPosition = new Vector3(hx - 4, -2, 0.02f);   // the 9x5 pool, centred under the lantern at ground level
            w.lantern.sortingOrder = w.sr.sortingOrder; w.glow.sortingOrder = w.sr.sortingOrder;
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
