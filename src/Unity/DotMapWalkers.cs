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
public partial class DotMapWalkers : MonoBehaviour
{
    public enum FigureSize { Tiny, Small }
    public enum Pattern { Wanderer, Commuter, Visitor, Homebody, NightOwl, Fisher, Woodcutter, Miner, Merchant, Repairer, Keeper }   // new ones at the end; Keeper: the owner living in an inn, smithy, chapel or boathouse
    [Tooltip("Tiny: 1×3 픽셀(머리·옷·바지, 걸을 때 1픽셀 들썩), Small: 3×6 픽셀")] public FigureSize size = FigureSize.Tiny;
    [Tooltip("집마다 한 명씩 (영주 저택 제외). 끄면 아래 count만큼")] public bool everyHouse = true;
    [Tooltip("everyHouse를 끈 때의 사람 수. 영주 저택을 뺀 집 수보다 많을 수 없어요")] [Range(0, 200)] public int count = 0;
    [Tooltip("걷는 속도 (맵 픽셀/초)")] public float speed = 6f;
    [Tooltip("사람이 창문 불빛을 가리게 해요 (DotMapLightOccluder; 움직일 때마다 불빛을 다시 계산해서 무거워요)")] public bool blockLight = false;
    [Tooltip("행동 패턴 비율: 산책꾼, 출퇴근, 이웃 방문, 집돌이, 밤 산책꾼, 낚시꾼, 나무꾼, 광부, 상인, 수리공")] public float[] patternWeights = { 25, 25, 20, 20, 10, 8, 8, 8, 8, 8 };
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

    /// <summary>How long the parts of the last Init took, in ms (for checks; stepped: with the frames waited).</summary>
    public static string InitTimes = "";
    public void Init(DotMapRoad[] roads, DotMapObject[] objects, Material mat, Texture2D waterMask = null, List<DotMapLayers.Entry> fixedTrees = null)
    {
        var it = InitSteps(roads, objects, mat, waterMask, fixedTrees, true);
        while (it.MoveNext()) { }
    }
    /// <summary>Init a little each frame (DotMapLayers.BuildStepped): the parts that need no Unity calls (the road graph
    /// and its joins, the work spots) run on a worker thread while it yields; wait: block on them instead (Init).</summary>
    public System.Collections.IEnumerator InitSteps(DotMapRoad[] roads, DotMapObject[] objects, Material mat, Texture2D waterMask = null, List<DotMapLayers.Entry> fixedTrees = null, bool wait = false)
    {
        JoinLandGrid(); material = mat; var TT = System.Diagnostics.Stopwatch.StartNew(); var TS = new System.Text.StringBuilder(); void TM(string n) { TS.Append(n).Append(' ').Append(TT.ElapsedMilliseconds).Append(", "); TT.Restart(); }
        // (Unity calls first: the boxes' places, the water mask's pixels)
        // the castle's ground (user choice): nobody walks around or through it; the road ends at its gate
        castleRects.Clear(); buildingBoxes.Clear();
        foreach (var o in objects)   // every building's box (merchants never trade standing over one)
            if (o.kind == "building") { var lb = (Vector2)o.transform.localPosition; buildingBoxes.Add(new Vector4(lb.x, lb.y, lb.x + o.boxSize.x, lb.y + o.boxSize.y)); }
        foreach (var o in objects)
            if (o.spriteName != null && o.spriteName.StartsWith("buildings/castle_", System.StringComparison.Ordinal))
            { var lp = (Vector2)o.transform.localPosition; castleRects.Add(new Vector4(lp.x - 1, lp.y - 1, lp.x + o.boxSize.x + 1, lp.y + o.boxSize.y + 1)); }
        castleBox = new Vector4(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);   // (both pieces and the ground between them: one block for the monsters)
        foreach (var c in castleRects) castleBox = new Vector4(Mathf.Min(castleBox.x, c.x), Mathf.Min(castleBox.y, c.y), Mathf.Max(castleBox.z, c.z), Mathf.Max(castleBox.w, c.w));
        Color32[] wp = waterMask != null && waterMask.isReadable ? waterMask.GetPixels32() : null; int ww = waterMask != null ? waterMask.width : 0, wh = waterMask != null ? waterMask.height : 0;
        var objs = new List<DotMapObject>(objects); objs.Sort((a, b) => a.order.CompareTo(b.order));
        var objPos = new Vector2[objs.Count]; for (int i = 0; i < objs.Count; i++) objPos[i] = objs[i].transform.localPosition;
        TM("boxes");
        { var job = System.Threading.Tasks.Task.Run(() => { BuildGraph(roads); LinkPieces(wp, ww, wh); });
          if (wait) job.Wait(); else while (!job.IsCompleted) yield return null;
          if (job.IsFaulted) throw job.Exception.InnerException; }
        TM("graph+link");
        // every object's foot in draw order, the merged trees (DotMapTrees) included
        var feet = new List<(int order, float y, int row)>(objs.Count + (fixedTrees != null ? fixedTrees.Count : 0));
        foreach (var o in objs) feet.Add((o.order, o.foot.y, o.row));
        if (fixedTrees != null) foreach (var e in fixedTrees) feet.Add((e.order, e.localFootY, e.row));
        feet.Sort((a, b) => a.order.CompareTo(b.order));
        footY = new float[feet.Count]; footRow = new int[feet.Count];
        for (int i = 0; i < feet.Count; i++) { footY[i] = feet[i].y; footRow[i] = feet[i].row; }
        // homes: every building that isn't the manor's; work: the manor gate (below its keep) and the busiest crossings
        keeperDoors.Clear(); doors.Clear(); works.Clear(); mines.Clear(); homeIndex.Clear(); workBuildings.Clear(); innDoors.Clear(); doorVillage.Clear(); landmarks.Clear(); landmarkVillage.Clear(); Vector2 manorSum = Vector2.zero; int manorN = 0; float manorLow = float.MaxValue;
        foreach (var o in objs)
        {
            if (o.kind != "building") continue;
            if (o.group == "manor") { manorSum += o.foot; manorN++; manorLow = Mathf.Min(manorLow, o.foot.y); continue; }
            if (o.group == "mine") { mines.Add(DoorOf(o)); continue; }
            if (o.group == "ruin") continue;   // an abandoned house: nobody lives there   // the miners' work, nobody's home
            // an inn, smithy, chapel or boathouse has its owner living in it (user choice; an old manor's buildings none)
            if (o.group == "special" && DotMapVillage.BuildingKind(o) != "MANOR") { keeperDoors.Add(doors.Count); homeIndex[o] = doors.Count; doors.Add(DoorOf(o)); doorVillage.Add(o.village); }
            if (o.group == "special") { workBuildings.Add(DoorOf(o)); if (o.spriteName != null && o.spriteName.Contains("_inn")) innDoors.Add(DoorOf(o)); works.Add(DoorOf(o)); if (o.village > 0) { landmarks.Add(DoorOf(o)); landmarkVillage.Add(o.village); } continue; }   // the inn, smithy, chapel, boathouse: places to go, not homes
            homeIndex[o] = doors.Count; doors.Add(DoorOf(o)); doorVillage.Add(o.village);
        }
        away = new bool[doors.Count]; resident = new bool[doors.Count];
        doorsAtInit = doors.Count; closed = new bool[doors.Count]; lost = 0; deadList.Clear(); refugeDoors.Clear(); RemoveRaidThings();
        placesCache = null; ruinsCache = null; shelterPlace.Clear();   // (a new map: found again)
        group0.Clear(); foreach (var o in objs) group0[o] = o.group;   // (the groups as the map was made: a fallen village's buildings get theirs back when mended)
        TM("homes"); FindRuins(objs); TM("ruins");   // the ruined village: its monsters, and the people keep away
        if (manorN > 0) { works.Add(new Vector2(manorSum.x / manorN, manorLow - 3)); workBuildings.Add(new Vector2(manorSum.x / manorN, manorLow - 3)); }   // (the castle, by its gate)
        for (int i = 0; i < nodes.Count; i++) if (adj[i].Count >= 3 && !InRuin(nodes[i])) works.Add(nodes[i]);
        if (works.Count == 0 && nodes.Count > 0) works.Add(nodes[0]);
        ClearPaths(); roadDist.Clear();
        atmosphere = GetComponent<DotMapAtmosphere>();
        TM("works");
        { var job = System.Threading.Tasks.Task.Run(() => BuildSpots(objs, objPos, fixedTrees));
          if (wait) job.Wait(); else while (!job.IsCompleted) yield return null;
          if (job.IsFaulted) throw job.Exception.InnerException; }
        TM("spots");
        StartLandGrid(); TM("landgrid"); InitTimes = TS.ToString();   // (the ground the monsters cross, once per map: DotMapWalkers.Raid)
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
    readonly List<Vector4> castleRects = new List<Vector4>(); Vector4 castleBox;   // x0, y0, x1, y1 (local): no walking there, like water
    // a building's door: one map pixel below its foot, kept on the map (a house at the edge of a medium village stood with
    // its foot off the map: its door was water, its people never came out)
    Vector2 DoorOf(DotMapObject o)
    {
        var d = o.foot + new Vector2(0, -1);
        return new Vector2(Mathf.Clamp(d.x, -mapW / 2f + 0.5f, mapW / 2f - 0.5f), Mathf.Clamp(d.y, -mapH / 2f + 0.5f, mapH / 2f - 0.5f));
    }
    bool wet(Vector2 p)
    {
        foreach (var c in castleRects) if (p.x >= c.x && p.x <= c.z && p.y >= c.y && p.y <= c.w) return true;
        if (wetMap == null) return false;
        int mx = Mathf.FloorToInt(p.x + mapW / 2f), my = Mathf.FloorToInt(mapH / 2f - p.y);
        if (mx < 0 || my < 0 || mx >= mapW || my >= mapH) return true;
        return wetMap[my * mapW + mx];
    }
    // a straight walk from a to b stays on land: every map pixel the line passes through between its two ends (a sample
    // a pixel missed the corners it cut: people walked 1 px into the water on the shore), and off the castle's ground
    bool DryLine(Vector2 a, Vector2 b)
    {
        if (castleRects.Count > 0)
        {
            int n = Mathf.CeilToInt(Vector2.Distance(a, b) * 2f);
            for (int k = 1; k < n; k++)
            {
                var p = Vector2.Lerp(a, b, k / (float)n);
                foreach (var c in castleRects) if (p.x >= c.x && p.x <= c.z && p.y >= c.y && p.y <= c.w) return false;
            }
        }
        return !WetCrossed(a, b);
    }
    // any water pixel (or off the map) the line a-b passes through, its two end pixels left out (grid traversal)
    bool WetCrossed(Vector2 a, Vector2 b)
    {
        if (wetMap == null) return false;
        float u0 = a.x + mapW / 2f, v0 = mapH / 2f - a.y, u1 = b.x + mapW / 2f, v1 = mapH / 2f - b.y;
        int x = Mathf.FloorToInt(u0), y = Mathf.FloorToInt(v0), xe = Mathf.FloorToInt(u1), ye = Mathf.FloorToInt(v1);
        float du = u1 - u0, dv = v1 - v0;
        int sx = du > 0 ? 1 : -1, sy = dv > 0 ? 1 : -1;
        float tdx = du != 0 ? Mathf.Abs(1f / du) : float.MaxValue, tdy = dv != 0 ? Mathf.Abs(1f / dv) : float.MaxValue;
        float tx = du != 0 ? (du > 0 ? x + 1 - u0 : u0 - x) * tdx : float.MaxValue;
        float ty = dv != 0 ? (dv > 0 ? y + 1 - v0 : v0 - y) * tdy : float.MaxValue;
        for (int guard = Mathf.Abs(xe - x) + Mathf.Abs(ye - y); guard > 0; guard--)
        {
            if (tx < ty) { x += sx; tx += tdx; } else { y += sy; ty += tdy; }
            if (x == xe && y == ye) return false;
            if (x < 0 || y < 0 || x >= mapW || y >= mapH || wetMap[y * mapW + x]) return true;
        }
        return false;
    }
    // (wp: the water mask's pixels, null without one; runs on a worker thread: no Unity calls)
    void LinkPieces(Color32[] wp, int ww, int wh)
    {
        lock (dryMemo) dryMemo.Clear();   // (a new map: new roads and water)
        wetMap = null; mapW = 440; mapH = 450;
        if (wp != null)
        {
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
    // routes while some danger is about (DotMapWalkers.Danger) are kept apart, so the ordinary ones stay ready for the
    // morning (no frame drop when the danger goes: everyone coming out at once used to work all their routes out again)
    readonly Dictionary<int, (float[] dist, int[] prev)> pathCacheDanger = new Dictionary<int, (float[], int[])>();
    bool baseCosts;   // true: the ordinary costs, danger or not (the work distances)
    int dangerSearches;   // danger-aware route searches this tick
    bool DangerCosts => danger.Count > 0 && !baseCosts;
    void ClearPaths() { pathCache.Clear(); pathCacheDanger.Clear(); }   // (the work distances stay: a village falling no longer makes everyone work them out again the next morning)
    (float[] dist, int[] prev) From(int src)
    {
        var cache = DangerCosts ? pathCacheDanger : pathCache;
        if (cache.TryGetValue(src, out var r)) return r;
        // a few new danger-aware searches a tick at most (no frame drop when many set out at once); the rest take the
        // ordinary roads, and the walk itself turns off any danger on them (DotMapWalkers.Danger)
        if (cache == pathCacheDanger) { if (dangerSearches >= 3) { cache = pathCache; if (cache.TryGetValue(src, out r)) return r; baseCosts = true; var rb = From(src); baseCosts = false; return rb; } dangerSearches++; }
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
            foreach (int e in adj[u]) { int v = Other(e, u); float d = best + EdgeCost(e); if (d < dist[v]) { dist[v] = d; prev[v] = u; Push(d, v); } }
        }
        r = (dist, prev); cache[src] = r; return r;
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
    // the answers kept per point (doors, work places and spots are asked about again and again: the first morning of a 2x
    // map asked every work building's for every house, 3-5 s in one frame); the roads and the water never change on a map
    readonly Dictionary<Vector2, (int edge, float t, Vector2 at)> dryMemo = new Dictionary<Vector2, (int, float, Vector2)>();
    void NearestDry(Vector2 p, out int edge, out float t, out Vector2 at)
    {
        lock (dryMemo) if (dryMemo.TryGetValue(p, out var m)) { edge = m.edge; t = m.t; at = m.at; return; }
        NearestDryWork(p, out edge, out t, out at);
        lock (dryMemo) { if (dryMemo.Count > 50000) dryMemo.Clear(); dryMemo[p] = (edge, t, at); }
    }
    bool RoadFrom(Vector2 p) { NearestDry(p, out int e, out _, out _); return e >= 0; }
    void NearestDryWork(Vector2 p, out int edge, out float t, out Vector2 at)
    {
        Nearest(p, out edge, out t, out at, out _);
        if (edge < 0 || DryLine(p, at)) return;
        // the 64 nearest roads, nearest first (ties: the lower index), kept sorted as they come: the same as sorting them
        // all (thousands on a big map, for every shore spot) and taking the first 64
        nearCand.Clear();
        for (int e = 0; e < edges.Count; e++)
        {
            Vector2 a = nodes[edges[e][0]], b = nodes[edges[e][1]], d = b - a; float l2 = d.sqrMagnitude;
            float u = l2 > 0 ? Mathf.Clamp01(Vector2.Dot(p - a, d) / l2) : 0;
            float key = (p - (a + d * u)).sqrMagnitude;
            if (nearCand.Count == 64 && key >= nearCand[63].Key) continue;   // (equal: the later index comes after it)
            int lo = 0, hi = nearCand.Count;
            while (lo < hi) { int mid = (lo + hi) >> 1; if (nearCand[mid].Key <= key) lo = mid + 1; else hi = mid; }   // (after every one not farther: lower indices first)
            nearCand.Insert(lo, new KeyValuePair<float, int>(key, e));
            if (nearCand.Count > 64) nearCand.RemoveAt(64);
        }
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
    Sprite glowShape, glowShapeSoft;
    // soft lights (DotMapAtmosphere.smoothLights, a test): lanterns, monsters and fires get smooth pools (read when made)
    bool SoftLights => atmosphere != null ? atmosphere.smoothLights : DotMapAtmosphere.SoftLightsOn;
    // with soft lights a lantern and a monster shine a little like a fire (user choice: faintly): a small glow added round
    // it (HaloShape, Blend One One) and both their lights breathe (_Flicker), each in its own phase (the renderers' colour red)
    [Tooltip("부드러운 빛일 때 등불과 몬스터 빛이 살짝 일렁여요 (0: 그대로)")] [Range(0, 0.5f)] public float lightFlicker = 0.25f;
    Material lanternHaloMat;
    readonly Dictionary<int, Sprite> haloShapes = new Dictionary<int, Sprite>();
    // a smooth disc s map px across, centred on its pivot, brightest in the middle (t^2), 4 texels a map pixel
    Sprite HaloShape(int s)
    {
        if (haloShapes.TryGetValue(s, out var sp) && sp != null) return sp;
        const int Q = 4; int n = s * Q; var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
        var px = new Color32[n * n];
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
        {
            float dx = (x + 0.5f) / (n / 2f) - 1, dy = (y + 0.5f) / (n / 2f) - 1, t = Mathf.Clamp01(1 - Mathf.Sqrt(dx * dx + dy * dy));
            px[y * n + x] = new Color32((byte)Mathf.RoundToInt(t * t * 255), 0, 0, 255);
        }
        tex.SetPixels32(px); tex.Apply(false);
        sp = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), Q, 0, SpriteMeshType.FullRect); sp.hideFlags = HideFlags.DontSave;
        made.Add(tex); made.Add(sp); haloShapes[s] = sp; return sp;
    }
    // an added glow (Blend One One) of colour `col`, breathing by lightFlicker
    Material HaloMat(ref Material m, string name, Color col)
    {
        if (m == null && ShaderMat(ref m, "DotMap/Glow") != null)
        {
            m.name = name; m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.One); m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.One);
        }
        if (m != null) { m.SetColor("_Warm", col); m.SetFloat("_Flicker", lightFlicker); }
        return m;
    }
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
    // soft: a smooth 15 x 9 pool round the same middle (it fades out, so it reaches further), read bilinearly, 4 texels a
    // map pixel; its pivot puts the 9 x 5 pool's corner where the stepped one's is, so it is placed the same way
    Sprite GlowShape() { return GlowShape(SoftLights); }
    Sprite GlowShape(bool soft)
    {
        if (soft)
        {
            if (glowShapeSoft != null) return glowShapeSoft;
            const int SW = 15, SH = 9, Q = 4; var st = new Texture2D(SW * Q, SH * Q, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
            var sp = new Color32[SW * Q * SH * Q];
            for (int y = 0; y < SH * Q; y++) for (int x = 0; x < SW * Q; x++)
            {
                float dx = (x + 0.5f - SW * Q / 2f) / (SW * Q / 2f), dy = (y + 0.5f - SH * Q / 2f) / (SH * Q / 2f), t = Mathf.Clamp01(1 - Mathf.Sqrt(dx * dx + dy * dy));
                sp[y * SW * Q + x] = new Color32((byte)Mathf.RoundToInt(t * t * (3 - 2 * t) * 255), 0, 0, 255);
            }
            st.SetPixels32(sp); st.Apply(false);
            glowShapeSoft = Sprite.Create(st, new Rect(0, 0, SW * Q, SH * Q), new Vector2(3f / SW, 2f / SH), Q, 0, SpriteMeshType.FullRect); glowShapeSoft.hideFlags = HideFlags.DontSave;
            made.Add(st); made.Add(glowShapeSoft); return glowShapeSoft;
        }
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
    enum State { Inside, Walking, Standing, Resting, Working, Fighting }   // Fighting: in a raid (DotMapWalkers.Raid moves it)   // Resting: sitting beside the road on a stroll (the walk goes on after); Working: fishing or chopping at the spot
    enum Goal { Home, Work, Visit, Stroll, Inn }   // Inn: a night at the inn, too far from home
    class Walker
    {
        public GameObject go; public Transform t; public SpriteRenderer sr, shadow, lantern, glow, leak, halo; public Sprite[] frames;
        public int home, shirt; public Pattern pattern; public Vector2 work;
        public string personName = "";   // random, never the same as another person's or a place's
        public State state; public float timer; public Goal goal; public int visit = -1;
        public readonly List<Vector2> route = new List<Vector2>(); public readonly List<byte> bridge = new List<byte>();   // reused every walk
        public int seg; public float segDist; public Vector2 pos; public float anim; public bool left;
        public int restAt = -1;   // the route point beside the road where it sits down (-1: none planned)
        public bool inMine;   // a miner at work underground (out of sight, its home empty)
        public Vector2 spot; public bool spotLeft; public SpriteRenderer tool;   // fishers and woodcutters: their place and tool
        public SpriteRenderer bobber, ripple; public int castK; public float castTimer, rippleAt;   // the fisher's float and rings
        public float dusk, dawn; public bool wasNight;
        public bool fighting, hiding, repairing, fleeing, hurrying; public int hp = 3, lane; public float atk;   // a raid: fighting, hiding at home; mending the house; fleeing: saw a monster, running home
        public int origHome = -1; public bool stayIn; public Damage job; public float outIn; public int evacTo = -1;   // evacTo: the shelter it leaves for when its own time comes (a raid seen)   // outIn: a fighter's seconds before it comes out   // a refugee's own house; a shelter day spent indoors; a repairer's house to mend
        public bool doneToday, lodging, onBreak, sitting, dayOff, mustGoHome; public float homeTrip; public int market;   // the workers' day: work done, a night at the inn, a break, sitting; the walk home; the merchant's village   // its own hours: home this long after sunset (less than 0: before), out this long after sunrise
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
        // catchUp > 1 (the app's fast-forward after a pause): their lives run that much faster, in steps of at most half a
        // second of their own time, so nobody skips a turn or a door
        float total = Time.deltaTime * Mathf.Max(1f, catchUp);
        int n = Mathf.Clamp(Mathf.CeilToInt(total * Pace() / 0.5f), 1, 60);
        for (int i = 0; i < n; i++) Tick(total / n);
        NightParts();
    }
    // the parts that draw nothing right now are switched off, not drawn and thrown away (same picture, user: less work):
    // a lantern pixel shows only above light 0.3, its pools above 0.01 (DotMap/Lantern and DotMap/Glow discard below),
    // a shadow only under the sun (DotMap/Shadow); with the effects off lanterns and pools never show, shadows always
    int partsKey = -1;
    void NightParts(bool force = false)
    {
        if (atmosphere == null) return;
        bool fx = atmosphere.effectsOn; float l = atmosphere.LampLight;
        bool lantern = fx && l > 0.3f, glow = fx && l > 0.01f, shadow = !fx || atmosphere.SunShadows;
        int key = (lantern ? 1 : 0) | (glow ? 2 : 0) | (shadow ? 4 : 0);
        if (key == partsKey && !force) return;
        partsKey = key;
        foreach (var w in walkers) PartsOf(w);
    }
    void PartsOf(Walker w)
    {
        if (partsKey < 0) return;
        if (w.lantern != null) w.lantern.enabled = (partsKey & 1) != 0;
        if (w.halo != null) w.halo.enabled = (partsKey & 1) != 0;
        if (w.glow != null) w.glow.enabled = (partsKey & 2) != 0;
        if (w.leak != null) w.leak.enabled = (partsKey & 2) != 0;
        if (w.shadow != null) w.shadow.enabled = (partsKey & 4) != 0;
    }
    [System.NonSerialized] public float catchUp = 1f;
    void OnDisable() { if (retired) return; RemoveAll(); RemoveMonsters(); RemoveRaidThings(); }
    // the map is put away a little at a time (MapObjectsView.Retire): stop, hide what is out now (the people inside are
    // off already) and leave the objects to be destroyed with the map; OnDestroy frees the rest. Destroying every
    // person at once took 20-35 ms of the frame of a 4x map's swap
    bool retired;
    public void Retire()
    {
        retired = true; enabled = false;
        foreach (var w in walkers) if (w.go != null && w.go.activeSelf) w.go.SetActive(false);
        foreach (var m in monsterList) if (m.go != null && m.go.activeSelf) m.go.SetActive(false);
        foreach (var d in damages) { if (d.stain != null) d.stain.SetActive(false); if (d.fire != null) d.fire.SetActive(false); }
        foreach (var f in flashes) if (f.g != null) f.g.SetActive(false);
    }
    void OnDestroy()
    {
        RemoveAll(); RemoveMonsters(); RemoveRaidThings();
        foreach (var o in made) if (o != null) { if (Application.isPlaying) Destroy(o); else DestroyImmediate(o); }
        made.Clear(); figures.Clear(); shadowShapes.Clear(); shadowMat = null; lanternMat = null; glowMat = null; leakMat = null; glowShape = null;
        ClearPaths();
    }

    // walk everyone for `seconds` right now, also outside Play mode (tests, a still preview in the Editor)
    public void Simulate(float seconds, float dt = 0.05f) { for (float s = 0; s < seconds; s += dt) Tick(dt); }

    void Tick(float dt)
    {
        // a change of look rebuilds the figures; a change of count only adds or removes the difference
        if (size != builtSize || shadows != builtShadows || lanterns != builtLanterns || leakThroughTrees != builtLeak) RemoveAll();
        // (the dead never come back: the people of the houses there were at the start, less those who died)
        int baseDoors = doorsAtInit > 0 ? doorsAtInit : doors.Count;
        int want = Mathf.Max(0, (everyHouse ? baseDoors : Mathf.Min(count, baseDoors)) - lost); if (edges.Count == 0) want = 0;
        while (walkers.Count > want) { var w = walkers[walkers.Count - 1]; Free(w); walkers.RemoveAt(walkers.Count - 1); }
        if (walkers.Count < want) AddWalkers(want - walkers.Count);
        // night falls (or day breaks for the night owls): whoever is out on an errand turns home right away, instead of
        // finishing the walk first (with a fast clock the night could be over before they got anywhere)
        // rain or snow sets in: whoever is out for a stroll heads home (errands to work or a neighbour go on); a worker on a
        // break under a roof's work goes back in, and the outdoor workers' day is over (they went home and out to work again)
        bool wetNow = Wet();
        if (wetNow && !wasWet)
            foreach (var w in walkers)
            {
                if (w.state == State.Inside || w.fighting) continue;
                bool roofed = w.pattern == Pattern.Commuter || w.pattern == Pattern.Miner || w.pattern == Pattern.Repairer;
                bool outdoor = w.pattern == Pattern.Fisher || w.pattern == Pattern.Woodcutter || w.pattern == Pattern.Merchant;
                if (w.onBreak && roofed && !w.fleeing)
                {
                    HideTool(w); w.onBreak = false; w.sitting = false;
                    if (w.pattern == Pattern.Repairer && w.job != null && w.job.house != null && damages.Contains(w.job)) Walk(w, Goal.Work, DoorOf(w.job.house)); else Walk(w, Goal.Work, w.work);
                }
                else if (outdoor && !w.fleeing && (w.state == State.Working || w.onBreak || w.goal == Goal.Work)) { w.sitting = false; EndShift(w); }
                else if (w.pattern == Pattern.Repairer && w.state == State.Working && w.repairing && w.job != null && w.job.house != null && damages.Contains(w.job) && w.job.worker == w)
                { HideTool(w); w.repairing = false; Walk(w, Goal.Work, DoorOf(w.job.house)); }   // a repairer pacing before the building it mends goes in and works on there (it walked home, up to an hour, and out to it again in the rain)
                else if (w.goal == Goal.Stroll || w.state == State.Working) { HideTool(w); w.repairing = false; w.sitting = false; Walk(w, Goal.Home, doors[w.home]); }
            }
        wasWet = wetNow;
        foreach (var w in walkers)   // (each at their own hour)
        {
            bool n = Night(w); if (n == w.wasNight || w.fighting || w.hiding) continue;
            if (n) { w.doneToday = false; w.dayOff = false; w.stayIn = w.home >= doorsAtInit && Random.value < shelterStay; }   // a new day tomorrow (at a shelter: some days indoors)
            bool owl = w.pattern == Pattern.NightOwl;
            if ((w.state != State.Inside || w.inMine) && !w.lodging && w.goal != Goal.Home && w.goal != Goal.Inn && owl != n) { if (owl) Walk(w, Goal.Home, doors[w.home]); else GoHomeOrInn(w); }   // (out of the mine or the work building; too far: an inn)
            w.wasNight = n;
        }
        // the walkers live by the game's clock: when it runs fast their steps, rests and errands run as much faster
        float pace = Pace();
        outsideNow = 0; foreach (var w in walkers) if (w.state != State.Inside) outsideNow++;
        foreach (var w in walkers) { bool was = w.state != State.Inside; Step(w, dt * pace, w.wasNight); bool now = w.state != State.Inside; if (was != now) outsideNow += now ? 1 : -1; }
        StepMonsters(dt * pace);
        RaidTick(dt * pace); DamageTick(dt); FlashTick(); UpdateDanger();
        FleeFromMonsters();
        WarmRoads();
        EnsureDoorArrays();
        // whose home is empty right now (out, or inside a neighbour's): DotMapLights keeps its windows dark
        if (away != null)
        {
            System.Array.Clear(away, 0, away.Length); if (resident == null || resident.Length != away.Length) resident = new bool[away.Length]; else System.Array.Clear(resident, 0, resident.Length);
            foreach (var w in walkers) { resident[w.home] = true; if (w.state != State.Inside || w.visit >= 0 || w.inMine || w.lodging) away[w.home] = true; }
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
    [Tooltip("시간이 빨리 흐를 때 사람들이 빨라지는 최대 배수 (안전 상한: 보통은 시간이 흐르는 속도와 똑같아요)")] [Range(1, 200)] public float maxPace = 100f;
    /// <summary>How much faster than normal the walkers live right now (1 unless the game's clock runs fast).</summary>
    public float Pace()
    {
        if (atmosphere == null || !atmosphere.timeFlows) return 1f;
        return Mathf.Clamp(naturalDayLength / Mathf.Max(1f, atmosphere.dayLengthSeconds), 1f, maxPace);
    }

    // ---- keeping the people over an app restart: where each one is, what it is doing and its whole walk, as text.
    // The first line names the map by its doors, so a state is only taken back by the same map. ----
    static string Num(float v) { return v.ToString("R", System.Globalization.CultureInfo.InvariantCulture); }
    static float Flt(string s) { return float.Parse(s, System.Globalization.CultureInfo.InvariantCulture); }
    string MapKey()
    {
        int n = doorsAtInit > 0 ? Mathf.Min(doorsAtInit, doors.Count) : doors.Count;   // (the map's own houses, not the shelters added later)
        double h = 0; for (int i = 0; i < n; i++) h = (h * 31 + doors[i].x * 7 + doors[i].y) % 1000000007;
        return n + ":" + ((long)h);
    }
    public string SaveState()
    {
        if (doors.Count == 0 || (walkers.Count == 0 && !monstersMade)) return "";
        var sb = new System.Text.StringBuilder();
        sb.Append("walkers1 ").Append(MapKey()).Append('\n');
        SaveWorld(sb);   // the dead, the fallen villages, the shelters, the stains (DotMapWalkers.Raid)
        SaveBands(sb);   // the raids going on (DotMapWalkers.Raid)
        foreach (var w in walkers)
        {
            sb.Append(w.home).Append(' ').Append((int)w.pattern).Append(' ').Append(w.shirt).Append(' ').Append(Num(w.dusk)).Append(' ').Append(Num(w.dawn)).Append(' ')
              .Append((int)w.state).Append(' ').Append((int)w.goal).Append(' ').Append(w.visit).Append(' ').Append(Num(w.timer)).Append(' ')
              .Append(Num(w.pos.x)).Append(' ').Append(Num(w.pos.y)).Append(' ').Append(w.left ? 1 : 0).Append(' ').Append(w.inMine ? 1 : 0).Append(' ')
              .Append(Num(w.work.x)).Append(' ').Append(Num(w.work.y)).Append(' ').Append(Num(w.spot.x)).Append(' ').Append(Num(w.spot.y)).Append(' ').Append(w.spotLeft ? 1 : 0).Append(' ')
              .Append(w.seg).Append(' ').Append(Num(w.segDist)).Append(' ').Append(w.restAt).Append(' ').Append(Num(w.anim)).Append(' ').Append(w.route.Count);
            for (int i = 0; i < w.route.Count; i++)
                sb.Append(' ').Append(Num(w.route[i].x)).Append(' ').Append(Num(w.route[i].y)).Append(' ').Append(i == 0 ? 0 : w.bridge[i - 1]);
            sb.Append(' ').Append(w.personName);   // (after the route: older saves simply have none)
            sb.Append(' ').Append((w.doneToday ? 1 : 0) | (w.lodging ? 2 : 0) | (w.onBreak ? 4 : 0) | (w.sitting ? 8 : 0) | (w.dayOff ? 16 : 0) | (w.mustGoHome ? 32 : 0) | (w.repairing ? 64 : 0) | (w.stayIn ? 128 : 0) | (w.hurrying ? 256 : 0)).Append(' ').Append(w.market).Append(' ').Append(w.origHome)
              .Append(' ').Append((w.fighting ? 1 : 0) | (w.hiding ? 2 : 0) | (w.fleeing ? 4 : 0) | (w.state == State.Fighting && !w.go.activeSelf ? 8 : 0)).Append(' ').Append(w.lane).Append(' ').Append(w.hp).Append(' ').Append(Num(w.atk))
              .Append(' ').Append(w.job != null && w.job.house != null ? w.job.house.order : -1).Append(' ').Append(Num(w.castTimer)).Append(' ').Append(Num(w.rippleAt)).Append(' ').Append(Num(w.outIn)).Append(' ').Append(w.evacTo);   // a raid, a repairer's house, the fisher's float   // the workers' day
            sb.Append('\n');
        }
        SaveMonsters(sb);   // and the ruin's monsters
        return sb.ToString();
    }
    /// <summary>Put the people back as SaveState wrote them; false (nothing changed) when the text is for another map
    /// or broken.</summary>
    public bool LoadState(string text)
    {
        if (string.IsNullOrEmpty(text) || doors.Count == 0) return false;
        var lines = text.Split('\n');
        if (lines.Length < 2 || lines[0].Trim() != "walkers1 " + MapKey()) return false;
        var list = new List<string[]>(); var monsterRows = new List<string[]>(); var bandRows = new List<string[]>(); bool inMonsters = false, sawMonsters = false;
        try
        {
            for (int k = 1; k < lines.Length; k++)
            {
                if (lines[k].StartsWith("world ", System.StringComparison.Ordinal)) { LoadWorld(lines[k].Trim()); continue; }   // (first: the walkers may live in its shelters)
                var f = lines[k].Trim().Split(' ');
                if (f[0] == "bands" || f[0] == "band") { bandRows.Add(f); continue; }
                if (f[0] == "monsters") { inMonsters = true; sawMonsters = true; continue; }
                if (inMonsters) { if (f.Length >= 11) { int.Parse(f[0]); Flt(f[2]); monsterRows.Add(f); } continue; }
                if (f.Length < 23) continue;
                int home = int.Parse(f[0]), n = int.Parse(f[22]);
                if (home < 0 || home >= doors.Count || f.Length < 23 + 3 * n) return false;
                list.Add(f);
            }
        }
        catch (System.FormatException) { return false; }
        if (list.Count == 0 && monsterRows.Count == 0 && !sawMonsters) return false;
        if (monsterRows.Count > 0) LoadMonsters(monsterRows, bandRows);
        else if (sawMonsters && monsters) { RemoveMonsters(); monstersMade = true; }   // every monster dead: none come back
        if (monsterRows.Count == 0) LoadBands(bandRows);   // (no monsters: still tonight's lights)
        RemoveAll();
        builtSize = size; builtShadows = shadows; builtLanterns = lanterns; builtLeak = leakThroughTrees;
        var taken = new bool[doors.Count]; var bySaved = new List<Walker>();
        foreach (var f in list)
        {
            int home = int.Parse(f[0]); if (home < doorsAtInit && taken[home]) { bySaved.Add(null); continue; } taken[home] = true;   // (a shelter takes many)
            var w = MakeWalker(walkers.Count);
            w.home = home; w.pattern = (Pattern)Mathf.Clamp(int.Parse(f[1]), 0, (int)Pattern.Keeper);
            w.shirt = int.Parse(f[2]); w.frames = Figure(w.shirt); w.dusk = Flt(f[3]); w.dawn = Flt(f[4]);
            int sti = int.Parse(f[5]); var st = sti >= 0 && sti <= 5 ? (State)sti : State.Standing;
            w.goal = (Goal)Mathf.Clamp(int.Parse(f[6]), 0, 4);
            w.visit = int.Parse(f[7]); if (w.visit >= doors.Count) w.visit = -1;
            w.timer = Flt(f[8]); w.pos = new Vector2(Flt(f[9]), Flt(f[10])); w.left = f[11] == "1"; w.inMine = f[12] == "1";
            w.work = new Vector2(Flt(f[13]), Flt(f[14])); w.spot = new Vector2(Flt(f[15]), Flt(f[16])); w.spotLeft = f[17] == "1";
            w.seg = int.Parse(f[18]); w.segDist = Flt(f[19]); w.restAt = int.Parse(f[20]); w.anim = Flt(f[21]);
            int n = int.Parse(f[22]);
            for (int i = 0; i < n; i++)
            {
                w.route.Add(new Vector2(Flt(f[23 + 3 * i]), Flt(f[24 + 3 * i])));
                if (i > 0) w.bridge.Add((byte)(f[25 + 3 * i] == "1" ? 1 : 0));
            }
            string saved = f.Length > 23 + 3 * n ? f[23 + 3 * n] : "";
            if (f.Length > 25 + 3 * n) { int fl = int.Parse(f[24 + 3 * n]); w.doneToday = (fl & 1) != 0; w.lodging = (fl & 2) != 0; w.onBreak = (fl & 4) != 0; w.sitting = (fl & 8) != 0; w.dayOff = (fl & 16) != 0; w.mustGoHome = (fl & 32) != 0; w.repairing = (fl & 64) != 0; w.stayIn = (fl & 128) != 0; w.hurrying = (fl & 256) != 0; w.market = int.Parse(f[25 + 3 * n]); }
            if (f.Length > 26 + 3 * n) { w.origHome = int.Parse(f[26 + 3 * n]); if (w.origHome >= doorsAtInit) w.origHome = -1; }
            bool unseen = false;   // (a fighter still in its house)
            if (f.Length > 33 + 3 * n)   // a raid: fighting, hiding, fleeing; a repairer's house; the fisher's float
            {
                int rf = int.Parse(f[27 + 3 * n]); unseen = (rf & 8) != 0; w.fighting = (rf & 1) != 0; w.hiding = (rf & 2) != 0; w.fleeing = (rf & 4) != 0;
                w.lane = int.Parse(f[28 + 3 * n]); w.hp = int.Parse(f[29 + 3 * n]); w.atk = Flt(f[30 + 3 * n]);
                int jo = int.Parse(f[31 + 3 * n]); if (jo >= 0) foreach (var d in damages) if (d.house != null && d.house.order == jo) { w.job = d; d.worker = w; break; }
                w.castTimer = Flt(f[32 + 3 * n]); w.rippleAt = Flt(f[33 + 3 * n]);
                if (f.Length > 34 + 3 * n) w.outIn = Flt(f[34 + 3 * n]);
                if (f.Length > 35 + 3 * n) { w.evacTo = int.Parse(f[35 + 3 * n]); if (w.evacTo >= doors.Count) w.evacTo = -1; }
            }
            if (st == State.Fighting && !w.fighting) { st = State.Standing; w.timer = 0; }   // (an older save: it decides again)
            w.homeTrip = RouteLen(w.pos, doors[w.home]);
            w.personName = saved.Length > 0 && !usedNames.Contains(saved) ? saved : NewName(); usedNames.Add(w.personName); w.go.name = "walker " + w.personName;
            w.wasNight = Night(w);
            bool walking = st == State.Walking || st == State.Resting;
            if (walking && (w.route.Count < 2 || w.seg < 0 || w.seg >= w.route.Count - 1)) { st = State.Standing; w.timer = 0; }   // a broken walk: decide again
            if (w.restAt >= w.route.Count) w.restAt = -1;
            w.state = st;
            if (st == State.Inside) w.go.SetActive(false);
            else if (st == State.Working)
            {
                if (w.repairing) { float left = w.timer, anim = w.anim; bool lf = w.left; ResumeRepair(w); w.timer = left; w.anim = anim; w.left = lf; PlaceWork(w); }   // (mending its house: whatever its job)
                else if (w.pattern == Pattern.Fisher || w.pattern == Pattern.Woodcutter) { float left = w.timer, anim = w.anim, ct = w.castTimer, ra = w.rippleAt; StartWork(w); w.timer = left; w.anim = anim; w.castTimer = ct; w.rippleAt = ra; }
                else if (w.pattern == Pattern.Merchant || w.pattern == Pattern.Keeper) { float left = w.timer, anim = w.anim; bool lf = w.left; w.pos = w.spot; StartTrade(w); w.timer = left; w.anim = anim; w.left = lf; PlaceWork(w); }
                else { w.state = State.Standing; Place(w, w.pos, false, 0); }
            }
            else Place(w, w.pos, st == State.Walking, 0, st == State.Resting || w.sitting);
            if (st == State.Fighting && unseen) w.go.SetActive(false);
            walkers.Add(w); bySaved.Add(w); PartsOf(w);
        }
        LinkRaid(bySaved);   // each monster's foe in the fight going on
        var lt = Lights(); if (lt != null) lt.SettleAll();   // (the houses' lights at once to who is home, the dead, the ruins)
        return true;
    }

    // ---- anyone out who sees a monster near (24 px) and is not fighting runs home (user choice): night owls, late workers,
    // anyone; whatever they were at, they drop it ----
    readonly List<Vector2> seenTmp = new List<Vector2>();
    void FleeFromMonsters()
    {
        if (monsterList.Count == 0) return;
        var seen = seenTmp; seen.Clear();   // (kept and reused: this runs every tick)
        foreach (var m in monsterList) if (m.go != null && m.go.activeSelf && m.state != MState.Dead && m.state != MState.Hidden) seen.Add(m.pos);
        if (seen.Count == 0) return;
        foreach (var w in walkers)
        {
            if (w.fighting || w.fleeing || w.state == State.Inside || w.go == null || !w.go.activeSelf) continue;
            bool near = false; foreach (var p in seen) if ((p - w.pos).sqrMagnitude < 24f * 24f) { near = true; break; }
            if (!near) continue;
            HideTool(w); w.fleeing = true; w.lane = Random.Range(-2, 3); w.onBreak = false; w.repairing = false; w.inMine = false;
            if (w.goal == Goal.Inn && w.state == State.Walking) continue;   // (on its way to a shelter: on there, running)
            w.lodging = false;
            Walk(w, Goal.Home, doors[w.home]);
        }
    }

    // ---- names (user choice): every person gets a random name from word parts, A-Z only (the app's pixel letters), never
    // one another person or a place (reservedNames, set by DotMapLayers.Build) already has; kept in SaveState ----
    public readonly HashSet<string> reservedNames = new HashSet<string>();
    readonly HashSet<string> usedNames = new HashSet<string>();
    static readonly string[] NameA = { "AL", "BRE", "CA", "DO", "E", "FI", "GA", "HA", "I", "JO", "KA", "LE", "MI", "NO", "O", "PE", "RO", "SA", "TO", "U", "VE", "WI", "YA", "ZE", "BA", "DA", "MA", "RA", "TA", "LI" };
    static readonly string[] NameB = { "", "", "LA", "RI", "NE", "DO", "MA", "SE", "VI", "LO" };
    static readonly string[] NameC = { "N", "RA", "TH", "LA", "RIC", "WEN", "DA", "MO", "SSA", "LD", "NA", "RIK", "TA", "RON", "BIN", "LE", "MIR", "SA" };
    string NewName()
    {
        for (int t = 0; t < 500; t++)
        {
            string s = NameA[Random.Range(0, NameA.Length)] + NameB[Random.Range(0, NameB.Length)] + NameC[Random.Range(0, NameC.Length)];
            if (!usedNames.Contains(s) && !reservedNames.Contains(s)) return s;
        }
        for (int k = 2; ; k++) { string s = NameA[Random.Range(0, NameA.Length)] + NameC[Random.Range(0, NameC.Length)] + k; if (!usedNames.Contains(s) && !reservedNames.Contains(s)) return s; }   // (thousands of people)
    }
    // ---- villages: visitors stay in their own village, merchants (user choice) go to the others ----
    readonly List<int> doorVillage = new List<int>();          // the village of each door (0 = none)
    readonly List<Vector2> landmarks = new List<Vector2>();    // the doors of the villages' inns, smithies, chapels, boathouses
    readonly List<int> landmarkVillage = new List<int>();
    int VillageOf(int door) { return door >= 0 && door < doorVillage.Count ? doorVillage[door] : 0; }
    // a random other house of the same village (-1: none)
    int Neighbour(int home)
    {
        if (home >= doorsAtInit) return -1;   // (a refugee has no neighbours to call on: it takes a walk)
        int v = VillageOf(home), n = 0;
        for (int i = 0; i < doors.Count; i++) if (i != home && VillageOf(i) == v && !IsClosedDoor(i)) n++;   // (never into the house of the dead)
        if (n == 0) return -1;
        int pick = Random.Range(0, n);
        for (int i = 0; i < doors.Count; i++) if (i != home && VillageOf(i) == v && !IsClosedDoor(i) && pick-- == 0) return i;
        return -1;
    }
    bool HasMarket(int home) { int v = VillageOf(home); if (v <= 0) return false; foreach (int d in doorVillage) if (d > 0 && d != v) return true; return false; }
    // where a merchant trades this trip: a landmark of another village, or a house door there
    Vector2? Market(int home)
    {
        int v = VillageOf(home); if (v <= 0) return null;
        int n = 0; for (int i = 0; i < landmarks.Count; i++) if (landmarkVillage[i] != v) n++;
        if (n > 0) { int pick = Random.Range(0, n); for (int i = 0; i < landmarks.Count; i++) if (landmarkVillage[i] != v && pick-- == 0) return landmarks[i]; }
        n = 0; for (int i = 0; i < doors.Count; i++) if (VillageOf(i) > 0 && VillageOf(i) != v) n++;
        if (n == 0) return null;
        { int pick = Random.Range(0, n); for (int i = 0; i < doors.Count; i++) if (VillageOf(i) > 0 && VillageOf(i) != v && pick-- == 0) return doors[i]; }
        return null;
    }
    /// <summary>The jobs as the app counts them (user choice: wanderers, visitors, homebodies and night owls are all strollers,
    /// they differ only in detail), in the pixel letters.</summary>
    public static readonly string[] JobNames = { "STROLLER", "COMMUTER", "FISHER", "WOODCUTTER", "MINER", "MERCHANT", "REPAIRER", "INNKEEPER", "SMITH", "PRIEST", "BOATMAN" };
    // an owner's job by its building: innkeeper, smith, priest, boatman
    int KeeperJob(int door)
    {
        foreach (var kv in homeIndex) if (kv.Value == door) { string k = DotMapVillage.BuildingKind(kv.Key); return k == "SMITHY" ? 8 : k == "CHAPEL" ? 9 : k == "BOATHOUSE" ? 10 : 7; }
        return 7;
    }
    static int JobOf(Pattern p)
    {
        switch (p) { case Pattern.Commuter: return 1; case Pattern.Fisher: return 2; case Pattern.Woodcutter: return 3; case Pattern.Miner: return 4; case Pattern.Merchant: return 5; case Pattern.Repairer: return 6; default: return 0; }
    }
    /// <summary>How many of the people living in these buildings have each job (JobNames order); the sum is the total.</summary>
    public int[] JobsIn(IEnumerable<DotMapObject> houses)
    {
        var counts = new int[JobNames.Length]; var homes = new HashSet<int>();
        foreach (var h in houses) if (h != null && homeIndex.TryGetValue(h, out int i)) homes.Add(i);
        foreach (var w in walkers) if (homes.Contains(w.home)) counts[w.pattern == Pattern.Keeper ? KeeperJob(w.home) : JobOf(w.pattern)]++;
        return counts;
    }

    /// <summary>The name of whoever lives in this house ("" for none).</summary>
    public string NameOf(DotMapObject house)
    {
        if (house == null || !homeIndex.TryGetValue(house, out int i)) return "";
        foreach (var w in walkers) if (w.home == i) return w.personName;
        return "";
    }
    /// <summary>The names of the people who live in these buildings (a village's), in house order.</summary>
    public List<string> NamesIn(IEnumerable<DotMapObject> houses)
    {
        var list = new List<string>();
        foreach (var h in houses) { string s = NameOf(h); if (s.Length > 0) list.Add(s); }
        return list;
    }

    void RemoveAll() { foreach (var w in walkers) Free(w); walkers.Clear(); usedNames.Clear(); if (away != null) System.Array.Clear(away, 0, away.Length); if (resident != null) System.Array.Clear(resident, 0, resident.Length); }
    void Free(Walker w) { usedNames.Remove(w.personName); if (w.go != null) { if (Application.isPlaying) Destroy(w.go); else DestroyImmediate(w.go); } }

    void AddWalkers(int n)
    {
        builtSize = size; builtShadows = shadows; builtLanterns = lanterns; builtLeak = leakThroughTrees;
        // free homes, in random order: one walker per house
        var taken = new bool[doors.Count]; foreach (var w in walkers) taken[w.home] = true;
        var free = new List<int>(); int baseN = doorsAtInit > 0 ? doorsAtInit : doors.Count; for (int i = 0; i < baseN && i < doors.Count; i++) if (!taken[i] && !IsClosedDoor(i)) free.Add(i);   // (no one moves into the house of the dead)
        for (int i = free.Count - 1; i > 0; i--) { int j = Random.Range(0, i + 1); int tmp = free[i]; free[i] = free[j]; free[j] = tmp; }
        float wsum = 0; foreach (float x in patternWeights) wsum += Mathf.Max(0, x);
        for (int k = 0; k < n && k < free.Count; k++)
        {
            var w = MakeWalker(walkers.Count);
            w.home = free[k]; w.pos = doors[w.home];
            float u = Random.value * wsum; int p = 0;
            for (; p < patternWeights.Length - 1; p++) { u -= Mathf.Max(0, patternWeights[p]); if (u < 0) break; }
            w.pattern = (Pattern)Mathf.Clamp(p, 0, (int)Pattern.Repairer);
            if (keeperDoors.Contains(w.home)) w.pattern = Pattern.Keeper;   // (the landmark's own: its owner)
            if (w.pattern == Pattern.Merchant && !HasMarket(w.home)) w.pattern = Pattern.Wanderer;   // no other village to trade with
            // some workers stay late (user choice): they keep at their work 1-4 light hours after sunset, then go home
            bool worker = w.pattern == Pattern.Commuter || w.pattern == Pattern.Fisher || w.pattern == Pattern.Woodcutter || w.pattern == Pattern.Miner || w.pattern == Pattern.Repairer;
            if (worker && Random.value < lateShare) { w.dusk = Random.Range(lateHours.x, lateHours.y); w.wasNight = Night(w); }
            w.work = workBuildings.Count > 0 ? workBuildings[NearPick(workBuildings, w.pos)] : works[NearPick(works, w.pos)];   // a work building (commuters work inside)
            if (w.pattern == Pattern.Miner)   // a mine too far from home (twice workRange): a woodcutter instead (or a wanderer)
            {
                bool near = RoadNearest(mines, w.pos, out float md) >= 0 && md <= 2f * workRange;   // (along the roads)
                if (!near) w.pattern = woodSpots.Count > 0 ? Pattern.Woodcutter : Pattern.Wanderer;
            }

            w.personName = NewName(); usedNames.Add(w.personName); w.go.name = "walker " + w.personName;
            w.state = State.Inside; w.timer = Random.Range(0f, 12f);   // they come out one by one
            w.go.SetActive(false);
            walkers.Add(w); PartsOf(w);
        }
        // every map has a repairer or two (one in 25 people at least): someone to mend what the monsters burn
        int rep = 0; foreach (var w in walkers) if (w.pattern == Pattern.Repairer) rep++;
        for (int k = walkers.Count - 1; k >= 0 && rep < walkers.Count / 25; k--) if (walkers[k].pattern == Pattern.Commuter || walkers[k].pattern == Pattern.Wanderer) { walkers[k].pattern = Pattern.Repairer; rep++; }
    }

    Walker MakeWalker(int index)
    {
        var go = new GameObject("walker_" + index.ToString("000")) { hideFlags = HideFlags.DontSave };
        go.transform.SetParent(transform, false);
        var w = new Walker { go = go, t = go.transform, sr = go.AddComponent<SpriteRenderer>(), anim = Random.value,
                             dusk = Random.Range(-duskBefore, duskAfter), dawn = Random.Range(0f, dawnSpread) };
        w.shirt = Random.Range(0, Shirts.Length); w.frames = Figure(w.shirt);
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
            if (SoftLights)
            {
                glowMat.SetFloat("_Flicker", lightFlicker); var phase = new Color(Random.value, 1, 1, 1); w.glow.color = phase;   // its own phase
                if (HaloMat(ref lanternHaloMat, "DotMap lantern glow", new Color(0.10f, 0.07f, 0.025f)) != null)
                {
                    var hgo = new GameObject("lantern glow") { hideFlags = HideFlags.DontSave }; hgo.transform.SetParent(lgo.transform, false);
                    hgo.transform.localPosition = new Vector3(0.5f, 0.5f, -0.001f);   // centred on the lantern pixel, over it
                    w.halo = hgo.AddComponent<SpriteRenderer>(); w.halo.sharedMaterial = lanternHaloMat; w.halo.sprite = HaloShape(9); w.halo.color = phase;
                }
            }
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
        w.sitting = false; w.repairing = false; w.hurrying = false;
        if (w.evacTo >= 0)   // its time to leave for the shelter (a raid seen): off for the night
        {
            int d = w.evacTo; w.evacTo = -1;
            if (d < doors.Count) { if (w.state == State.Inside) w.go.SetActive(true); w.inMine = false; w.visit = -1; Walk(w, Goal.Inn, doors[d]); return; }
        }
        if (w.hiding)   // a raid in the village: home, and stay in
        {
            if (!atHome) { Walk(w, Goal.Home, doors[w.home]); return; }
            GoIn(w, Random.Range(10f, 20f)); return;
        }
        if (w.lodging)   // a night at the inn: out again in the morning, the workers straight to work
        {
            if (restTime) { GoIn(w, Random.Range(20f, 40f)); w.lodging = true; return; }
            w.lodging = false; w.go.SetActive(true); w.state = State.Standing;
            // a worker after a night at the inn (user choice), one of two ways: home for a day off (rest and strolls, work
            // tomorrow), or straight to work and home that evening whatever it takes (no inn that night)
            if (IsWorker(w.pattern) && !w.doneToday)
            {
                if (Random.value < 0.5f) { w.doneToday = true; w.dayOff = true; }
                else { w.mustGoHome = true; GoToWork(w); if (w.state == State.Walking || w.inMine) return; }
            }
            Walk(w, Goal.Home, doors[w.home]); return;
        }
        // arrived at an inn (or the building it hides in) for the night: in, till morning. (This came after the night's
        // "not home: go home or to an inn" before, so at night one arriving at an inn was sent off again and again - user:
        // refugees kept going in and out of the inn at night)
        if (!atHome && w.goal == Goal.Inn && w.state == State.Walking) { GoIn(w, Random.Range(20f, 40f)); w.lodging = true; return; }
        if (restTime)
        {
            if (!atHome) { GoHomeOrInn(w); return; }
            GoIn(w, owl ? Random.Range(20f, 50f) : Random.Range(6f, 12f));   // night: look out again now and then (dawn)
            return;
        }
        if (w.state == State.Inside && w.visit >= 0) { w.visit = -1; w.go.SetActive(true); Walk(w, Goal.Home, doors[w.home]); return; }   // leaving the neighbour's
        if (!atHome && w.goal == Goal.Inn && w.state == State.Walking) { GoIn(w, Random.Range(20f, 40f)); w.lodging = true; return; }   // in at the inn for the night
        // a worker's break is over (a stroll, or a rest by the door): back to work, unless the day is over (also when the
        // stroll ended at its own door: it went in and set out to work a second time)
        if (w.onBreak && IsWorker(w.pattern) && (!atHome || w.state != State.Inside))
        {
            w.onBreak = false;
            if (ShiftOver(w)) { EndShift(w); return; }
            if (w.pattern == Pattern.Fisher || w.pattern == Pattern.Woodcutter) { if (!NearSpot(w) && !GiveSpot(w)) { EndShift(w); return; } Walk(w, Goal.Work, w.spot); return; }   // on to the next spot (none left out of a ruin: home)
            if (w.pattern == Pattern.Repairer && w.job != null && w.job.house != null && damages.Contains(w.job)) { Walk(w, Goal.Work, DoorOf(w.job.house)); return; }   // back to the house it mends
            Walk(w, Goal.Work, w.work); return;
        }
        if (!atHome)
        {
            if (w.goal == Goal.Work && IsWorker(w.pattern))
            {
                if (w.state == State.Walking) { ArriveAtWork(w); return; }   // at work for the day
                // a stay (a spot, a shop, a while inside) is over: on to the next while the day lasts, else home in time
                if (!ShiftOver(w)) { NextStop(w); return; }
                EndShift(w); return;
            }
            if (w.goal == Goal.Visit && w.state == State.Walking) { GoIn(w, Random.Range(6f, 15f), true); return; }
            Walk(w, Goal.Home, doors[w.home]); return;
        }
        if (w.fleeing && atHome) { w.fleeing = false; w.onBreak = false; w.mustGoHome = false; if (IsWorker(w.pattern)) w.doneToday = true; GoIn(w, Random.Range(40f, 80f)); return; }   // safe home: in for a good while, a worker's day over (it went back to work after the scare, into the dark where the monsters were)
        w.onBreak = false; w.mustGoHome = false;
        bool doneForDay = IsWorker(w.pattern) && w.doneToday && !w.dayOff;
        if (w.state == State.Walking) { GoIn(w, doneForDay ? Random.Range(60f, 120f) : w.home >= doorsAtInit ? Random.Range(90f, 200f) : RestTime(w.pattern)); return; }   // just came home (to a shelter: in for long, user: they kept going in and out)
        if (doneForDay) { GoIn(w, Random.Range(60f, 120f)); return; }   // the day's work is done: home till tomorrow
        if (w.home >= doorsAtInit && (w.stayIn || Random.value < 0.5f)) { GoIn(w, Random.Range(60f, 150f)); return; }   // a day indoors at the shelter (user choice: not all come out by day), and out only now and then on the others
        // a crowd already out: the stay-at-home kinds give up their walk first (they look out again later)
        if (Crowded(w.pattern)) { GoIn(w, RestTime(w.pattern) * 0.5f + Random.Range(5f, 15f)); return; }
        // rain or snow: most stay in and look out again later (commuters and miners work under a roof)
        bool wet = Wet();
        bool outdoorWork = (w.pattern == Pattern.Fisher || w.pattern == Pattern.Woodcutter || w.pattern == Pattern.Merchant) && !w.doneToday && !w.dayOff;   // (no fishing, chopping or trading in the rain: out to work once it is dry)
        if (wet && w.pattern != Pattern.Miner && w.pattern != Pattern.Commuter && (w.pattern == Pattern.Homebody || w.pattern == Pattern.Visitor || outdoorWork || Random.value >= wetGoOut)) { GoIn(w, RestTime(w.pattern) * 1.5f + Random.Range(5f, 15f)); return; }
        // at home and rested: out for the pattern's errand (the workers: to work for the day)
        if (!restTime && Repairing(w)) { RepairStep(w); return; }   // a stained house: mending it all day (no work)
        if (IsWorker(w.pattern) && !w.doneToday) { GoToWork(w); if (w.state == State.Walking || w.inMine) return; }   // (a day off: strolls instead)
        switch (w.pattern)
        {
            case Pattern.Visitor:   // a neighbour in the same village (the trips to other villages are the merchants')
                { int v = Neighbour(w.home); if (v >= 0) { w.visit = v; Walk(w, Goal.Visit, doors[v]); } else Stroll(w, 3); } break;
            case Pattern.Homebody: Stroll(w, Random.Range(1, 4)); break;
            case Pattern.Keeper: if (keeperDoors.Contains(w.home)) KeeperStep(w); else Stroll(w, Random.Range(1, 4)); break;   // (an owner whose place fell: no shop to mind at the shelter)
            default: Stroll(w, wet ? Random.Range(1, 4) : Random.Range(5, 13)); break;   // Wanderer, NightOwl at night (short in the rain); a worker with nowhere to work
        }
    }

    // ---- an owner (user choice): it lives in its inn, smithy, chapel or boathouse and works there all day - inside
    // (45 %), out before its door seeing to things, pacing a little (35 %), or a short walk round about (20 %) ----
    void KeeperStep(Walker w)
    {
        float u = Random.value;
        if (u < 0.45f) { GoIn(w, Random.Range(25f, 60f)); return; }
        if (u < 0.8f)
        {
            var spot = TradeSpot(doors[w.home]);
            if (!spot.HasValue) { GoIn(w, Random.Range(25f, 60f)); return; }
            w.pos = spot.Value; if (!w.go.activeSelf) w.go.SetActive(true); w.goal = Goal.Home;
            StartTrade(w); w.timer = Random.Range(15f, 40f); return;
        }
        Stroll(w, Random.Range(1, 3));
    }

    // ---- the workers' day (user choice): out once in the morning, at work all day, home at their dusk ----
    // Commuters go into a work building (an inn, smithy, chapel, boathouse, an old manor's building, or the castle by its
    // gate) and work inside; miners go into the mine; both come out now and then for a rest by the door or a short
    // stroll, then go back in. Fishers and woodcutters go from spot to spot; merchants trade at the shops of another
    // village, pacing as they sell, and move on to another shop there or to another village. Each leaves work early
    // enough to walk home by its own dusk (the walk's length on the roads); one caught out at nightfall too far from home
    // sleeps at the nearest inn and goes back to work from there in the morning.
    static bool IsWorker(Pattern p) { return p == Pattern.Commuter || p == Pattern.Fisher || p == Pattern.Woodcutter || p == Pattern.Miner || p == Pattern.Merchant || p == Pattern.Repairer; }
    readonly List<Vector2> workBuildings = new List<Vector2>();   // the doors commuters work behind
    readonly HashSet<int> keeperDoors = new HashSet<int>();         // the doors of the inns, smithies, chapels, boathouses: their owners' homes
    readonly List<Vector2> innDoors = new List<Vector2>();        // where someone far from home spends the night
    [Tooltip("밤에 집까지 이 시간(게임 시간)보다 멀면 가까운 여관에서 자요")] public float innHours = 1f;
    [Tooltip("퇴근할 때 해 지기 전 여유 (게임 시간)")] public float homeMargin = 0.25f;
    [Tooltip("출퇴근·광부가 일하다 잠깐 나와 쉬거나 산책할 확률 (안에서 30초마다)")] [Range(0, 1)] public float breakChance = 0.2f;
    [Tooltip("낚시꾼·나무꾼이 한 자리를 마치고 쉬거나 산책할 확률")] [Range(0, 1)] public float breakChanceOutdoor = 0.25f;

    void GoToWork(Walker w)
    {
        switch (w.pattern)
        {
            case Pattern.Repairer:   // the nearest house to mend nobody else works on; none: a commuter's day
                if (ClaimRepair(w)) return;
                goto case Pattern.Commuter;
            case Pattern.Commuter:
                if (workBuildings.Count == 0) { Stroll(w, 3); return; }
                if (InRuin(w.work))   // its workplace fell: another one still standing (none: a stroll)
                {
                    int k = NearPick(workBuildings, doors[w.home], i => InRuin(workBuildings[i]));
                    if (InRuin(workBuildings[k])) { Stroll(w, 3); return; }
                    w.work = workBuildings[k];
                }
                if ((w.work - doors[w.home]).sqrMagnitude < 4f && (w.pos - doors[w.home]).sqrMagnitude < 4f) { w.goal = Goal.Work; ArriveAtWork(w); return; }   // (it shelters where it works: straight in, no walk out to the road and back)
                Walk(w, Goal.Work, w.work); return;
            case Pattern.Miner:
                if (mines.Count == 0) { Stroll(w, Random.Range(3, 8)); return; }
                {
                    // the nearest mine along the roads not in a ruin (one in a fallen village's ground: it walked there, turned back at
                    // its door and set out again, six times a day); none: a stroll
                    var open = mines.FindAll(m => !InRuin(m));
                    if (open.Count == 0) { Stroll(w, Random.Range(3, 8)); return; }
                    int best = RoadNearest(open, doors[w.home], out _); w.work = open[best]; Walk(w, Goal.Work, w.work);
                } return;
            case Pattern.Fisher: case Pattern.Woodcutter:
                if ((w.pattern == Pattern.Fisher ? fishSpots : woodSpots).Count == 0) { Stroll(w, Random.Range(3, 8)); return; }
                if (!GiveSpot(w)) { Stroll(w, Random.Range(3, 8)); return; }   // (every spot in a ruin: a stroll, like a map with none)
                Walk(w, Goal.Work, w.spot); return;   // the first spot of the day
            case Pattern.Merchant:   // a village of its own choosing, near or far alike
                { int v = OtherVillage(VillageOf(w.home), 0); var m = v > 0 ? ShopIn(v, w.pos) : (Vector2?)null; if (m.HasValue) { w.market = v; Walk(w, Goal.Work, m.Value); } else Stroll(w, 3); } return;
        }
    }

    // arrived at work: into the building or the mine, start at the spot, or set up at the shop
    void ArriveAtWork(Walker w)
    {
        w.homeTrip = RouteLen(w.pos, doors[w.home]);
        if (w.pattern == Pattern.Repairer && w.job != null && damages.Contains(w.job)) { StartRepairJob(w); return; }   // (a repairer works in a ruin too)
        if (InRuin(w.pos) && w.pattern != Pattern.Fisher && w.pattern != Pattern.Woodcutter)   // (the place fell while it was on its way: no work in a ruin)
        {
            if (w.pattern == Pattern.Merchant) { w.market = 0; NextStop(w); return; }
            GoHomeOrInn(w); return;
        }
        switch (w.pattern)
        {
            case Pattern.Miner: case Pattern.Commuter: case Pattern.Repairer: GoIn(w, 30f); w.inMine = true; return;   // inside (checked against the day's end as it goes)
            case Pattern.Fisher: case Pattern.Woodcutter: StartWork(w); return;
            case Pattern.Merchant: StartTrade(w); return;
        }
    }

    // the next stay of the day: a nearby spot for fishers and woodcutters, another shop (or another village) for merchants;
    // commuters and miners stay inside a while longer, or come out for a break now and then
    void NextStop(Walker w)
    {
        switch (w.pattern)
        {
            case Pattern.Fisher: case Pattern.Woodcutter:
                if (Random.value < breakChanceOutdoor && !Wet()) { TakeBreak(w); return; }   // a rest or a short stroll between spots
                if (!NearSpot(w) && !GiveSpot(w)) { EndShift(w); return; }   // (none left out of a ruin: home)
                Walk(w, Goal.Work, w.spot); return;
            case Pattern.Merchant:
                {
                    int v = w.market;
                    if (v <= 0 || Random.value < 0.3f) { int o = OtherVillage(VillageOf(w.home), v); if (o > 0) v = o; }   // now and then on to another village
                    var m = v > 0 ? ShopIn(v, w.pos) : (Vector2?)null;
                    if (m.HasValue) { w.market = v; Walk(w, Goal.Work, m.Value); } else if (InRuin(w.pos)) GoHomeOrInn(w); else StartTrade(w);
                }
                return;
            case Pattern.Repairer:
                if (w.job != null && damages.Contains(w.job) && w.job.repairLeft > 0 && w.job.worker == w)
                {
                    if (Random.value < breakChance * 0.5f && !Wet()) { TakeBreak(w); return; }
                    StartRepairJob(w); return;   // on with it: pacing, or inside
                }
                if (ClaimRepair(w)) return;   // that one done: the next nearest
                if (InRuin(w.work)) { GoToWork(w); return; }   // none, and its old workplace lies in a ruin: a standing one for the rest of the day (it went home and out to work again)
                goto default;
            default:
                if (InRuin(w.work)) { GoHomeOrInn(w); return; }   // (its workplace fell meanwhile)
                if (Random.value < breakChance && !Wet()) { TakeBreak(w); return; }
                GoIn(w, 30f); w.inMine = true; return;
        }
    }
    // out of the building or the mine for a rest beside the door (sitting) or a short stroll, then back to work
    void TakeBreak(Walker w)
    {
        bool inside = w.pattern == Pattern.Commuter || w.pattern == Pattern.Miner || (w.pattern == Pattern.Repairer && w.inMine);   // (fishers and woodcutters rest where they worked)
        if (inside) { w.inMine = false; w.go.SetActive(true); w.pos = w.pattern == Pattern.Repairer && w.job != null && w.job.house != null ? DoorOf(w.job.house) : w.work; }
        HideTool(w); w.onBreak = true;
        var at = w.pos;
        if (Random.value < 0.5f)
        {
            // a few pixels away, on dry ground, sitting a while
            for (int t = 0; t < 6; t++)
            {
                var p = at + new Vector2(Random.Range(-4, 5), Random.Range(-4, 0));
                if (!wet(p) && !Covered(p) && DryLine(at, p) && RoadFrom(p)) { w.pos = p; break; }   // (and a road still reached from there: a woodcutter sat down across a bend of a stream, found no way on and was put home)
            }
            w.state = State.Standing; w.timer = Random.Range(10f, 25f); w.sitting = true; w.goal = Goal.Work;
            Place(w, w.pos, false, 0, true); return;
        }
        Stroll(w, Random.Range(1, 3));
    }

    // the day's work ends: out of the building or the mine, the tool away, home (or to an inn if night already fell)
    void EndShift(Walker w)
    {
        HideTool(w);
        if (w.inMine) { w.inMine = false; w.go.SetActive(true); w.state = State.Standing; }
        w.doneToday = true; w.onBreak = false;
        if (Night(w) && w.pattern != Pattern.NightOwl) { GoHomeOrInn(w); return; }
        Walk(w, Goal.Home, doors[w.home]);
    }

    // night caught someone out: home, unless home is more than innHours away and an inn is nearer
    void GoHomeOrInn(Walker w)
    {
        if (w.inMine) { w.inMine = false; w.go.SetActive(true); w.state = State.Standing; }
        HideTool(w); w.onBreak = false;
        if (w.mustGoHome || w.home >= doorsAtInit) { Walk(w, Goal.Home, doors[w.home]); return; }   // the day after a night at the inn: home whatever it takes; a refugee: to its shelter
        float home = RouteLen(w.pos, doors[w.home]);
        if (innDoors.Count > 0 && TripHours(home) > innHours)
        {
            var inns = innDoors.FindAll(d => !InRuin(d) && ShelterLoad(d) < innCapacity);   // (an inn in a ruin takes nobody in; a full one neither: user, inns hold so many)
            int best = RoadNearest(inns, w.pos, out float innLen);   // the nearest inn along the roads
            if (best >= 0 && innLen < home) { Walk(w, Goal.Inn, inns[best]); return; }
        }
        Walk(w, Goal.Home, doors[w.home]);
    }

    // game hours per real second (the clock flowing, or the real clock), and a walk's length in game hours
    float HoursPerSecond()
    {
        if (atmosphere == null) return 0;
        return atmosphere.timeFlows ? 24f / Mathf.Max(1f, atmosphere.dayLengthSeconds) : 1f / 3600f;
    }
    float TripHours(float length) { return length / Mathf.Max(0.1f, speed) / Pace() * HoursPerSecond(); }
    // light hours until this walker's own dusk (0 once it has passed)
    float HoursToDusk(Walker w)
    {
        if (atmosphere == null) return 99f;
        float dusk = followSun ? DotMapAtmosphere.ModelSunset + w.dusk : nightHours.x + w.dusk;
        return Night(w) ? 0f : Mathf.Repeat(dusk - atmosphere.SunHour, 24f);   // (by day the dusk is always ahead, however early the morning)
    }
    bool ShiftOver(Walker w)
    {
        if (Night(w)) return true;
        float left = HoursToDusk(w);
        if (w.pattern == Pattern.Repairer && w.job != null && w.job.ruin && atmosphere != null)   // mending in a fallen village: home by sunset, no late hours (its monsters come out after it)
        {
            float h = atmosphere.SunHour, set = followSun ? DotMapAtmosphere.ModelSunset : nightHours.x, rise = followSun ? DotMapAtmosphere.ModelSunrise : nightHours.y;
            left = Mathf.Min(left, set > rise ? (h >= rise && h < set ? set - h : 0f) : Mathf.Repeat(set - h, 24f));
        }
        return left <= TripHours(w.homeTrip) + homeMargin;
    }

    // the walking length from a to b on the roads (as Walk would go), for timing the way home
    float RouteLen(Vector2 a, Vector2 b)
    {
        float straight = Vector2.Distance(a, b) * 1.3f;
        if (edges.Count == 0) return straight;
        NearestDry(a, out int ea, out _, out Vector2 pa); NearestDry(b, out int eb, out _, out Vector2 pb);
        if (ea < 0 || eb < 0) return straight;
        float ends = Vector2.Distance(a, pa) + Vector2.Distance(pb, b);
        if (ea == eb) return ends + Vector2.Distance(pa, pb);
        float best = float.MaxValue;
        for (int i = 0; i < 2; i++)
        {
            int u = edges[ea][i]; var from = From(u); float du = Vector2.Distance(pa, nodes[u]);
            for (int j = 0; j < 2; j++) { int v = edges[eb][j]; if (from.dist[v] == float.MaxValue) continue; best = Mathf.Min(best, du + from.dist[v] + Vector2.Distance(nodes[v], pb)); }
        }
        return best == float.MaxValue ? straight : ends + best;
    }

    // a village other than `own` and `not` (0: none), each alike however far (user choice: merchants go far too)
    int OtherVillage(int own, int not)
    {
        var vs = new List<int>();
        foreach (int d in doorVillage) if (d > 0 && d != own && d != not && !vs.Contains(d)) vs.Add(d);
        foreach (int d in landmarkVillage) if (d > 0 && d != own && d != not && !vs.Contains(d)) vs.Add(d);
        var ruins = Ruins(); if (ruins != null) vs.RemoveAll(d => ruins.IsFallen(d));   // (no trade in a ruin)
        return vs.Count > 0 ? vs[Random.Range(0, vs.Count)] : 0;
    }
    // a shop in village v (its landmarks, else its house doors), not the one the merchant stands at
    Vector2? ShopIn(int v, Vector2 here)
    {
        var c = new List<Vector2>();
        for (int i = 0; i < landmarks.Count; i++) if (landmarkVillage[i] == v && (landmarks[i] - here).sqrMagnitude > 9f && !InRuin(landmarks[i])) c.Add(landmarks[i]);
        if (c.Count < 2) for (int i = 0; i < doors.Count; i++) if (VillageOf(i) == v && !IsClosedDoor(i) && !InRuin(doors[i]) && (doors[i] - here).sqrMagnitude > 9f) c.Add(doors[i]);
        // in random order, the first with open ground in front of it
        for (int i = c.Count - 1; i >= 0; i--) { int j = Random.Range(0, i + 1); var tmp = c[i]; c[i] = c[j]; c[j] = tmp; var t = TradeSpot(c[i]); if (t.HasValue) return t; }
        return null;
    }
    // a fisher's or woodcutter's next spot near the one it leaves (within 60 px, 80 along the roads, not the same), false: none
    bool NearSpot(Walker w)
    {
        var list = w.pattern == Pattern.Fisher ? fishSpots : woodSpots; var sides = w.pattern == Pattern.Fisher ? fishLeft : woodLeft;
        var c = new List<int>(); var taken = TakenSpots(w);
        for (int i = 0; i < list.Count; i++) { float d = (list[i] - w.pos).sqrMagnitude; if (d > 16f && d < 60f * 60f && !SpotTaken(taken, list[i]) && !InRuin(list[i]) && RouteLen(w.pos, list[i]) <= 80f) c.Add(i); }   // (and at most 80 px along the roads, nobody else's)
        if (c.Count == 0) return false;
        int k = c[Random.Range(0, c.Count)]; w.spot = list[k]; w.spotLeft = sides[k]; return true;
    }

    readonly List<Vector4> buildingBoxes = new List<Vector4>();   // x0, y0, x1, y1 (local)
    // inside a building's picture box (with a pixel round it): a figure there would stand over the building
    bool OnBuilding(Vector2 p)
    {
        foreach (var b in buildingBoxes) if (p.x >= b.x - 1 && p.x <= b.z + 1 && p.y >= b.y - 1 && p.y <= b.w + 1) return true;
        return false;
    }
    // where a merchant trades at a shop (user choice: not over the building): the open ground a few pixels in front of
    // its door, dry, clear of every building and of what is drawn in front, reached in a straight line over land
    Vector2? TradeSpot(Vector2 door)
    {
        for (int pass = 0; pass < 2; pass++)   // first clear of what is drawn in front too, then of the buildings only
            for (int dy = 2; dy <= 14; dy++)
                for (int k = 0; k <= 16; k++)
                {
                    int dx = (k & 1) == 0 ? k / 2 : -(k + 1) / 2;   // 0, -1, 1, -2, 2 ...
                    var p = door + new Vector2(dx, -dy);
                    if (!wet(p) && !OnBuilding(p) && (pass == 1 || !Covered(p)) && DryLine(door, p)) return p;
                }
        return null;   // no open ground before this door: another shop
    }
    // a merchant at a shop: paces a few pixels to and fro in front of it, selling, for `tradeSeconds`
    [Tooltip("상인이 가게 하나에서 장사하는 시간 (초, 최소~최대)")] public Vector2 tradeSeconds = new Vector2(40f, 80f);
    void StartTrade(Walker w)
    {
        w.state = State.Working; w.spot = w.pos; w.timer = Random.Range(tradeSeconds.x, tradeSeconds.y); w.anim = Random.value * 4f;
        w.homeTrip = RouteLen(w.pos, doors[w.home]);
        // how far it may pace each way along the street: up to 3 px where the ground is dry
        w.castK = 0; for (int k = 1; k <= 3; k++) { Vector2 r = w.spot + new Vector2(k, 0), l = w.spot - new Vector2(k, 0); if (wet(r) || wet(l) || OnBuilding(r) || OnBuilding(l)) break; w.castK = k; }
        PlaceWork(w);
    }

    // ---- how many are out at once: a big map has a walker in every house (892 on 4x), but a street needs fewer.
    // Over `maxOutside` x the pattern's share, that pattern stays in: homebodies already at 50 %, visitors at 70 %,
    // commuters at 85 %, wanderers and night owls only at the full number. So the crowd thins the natural way. ----
    [Tooltip("한꺼번에 밖에 나와 있는 사람 수의 상한 (0 = 제한 없음). 넘으면 집돌이부터 집에 머물러요")] public int maxOutside = 120;
    static readonly float[] CrowdShare = { 1f, 0.85f, 0.7f, 0.5f, 1f, 0.85f, 0.85f, 0.85f, 0.85f, 0.85f, 0.7f };   // Wanderer, Commuter, Visitor, Homebody, NightOwl, Fisher, Woodcutter, Miner, Merchant, Repairer, Keeper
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
        w.state = State.Inside; w.timer = seconds; if (!visiting) w.visit = -1; HideTool(w); w.fleeing = false;   // (indoors it is safe: no running on the next time out)
        if (visiting && w.visit >= 0) w.pos = doors[w.visit];
        w.go.SetActive(false);
    }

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
            routeIdx.Clear(); for (int n = bv; n != bu && n >= 0; n = prev[n]) routeIdx.Add(n);   // nodes after bu, last first
            // (by the nodes' own indices: looking each one up by its place scanned every node twice per step, about 0.5 s on a
            // 2x map when a fight's 190 fighters set off home in one tick)
            for (int k = routeIdx.Count - 1, from = bu; k >= 0; from = routeIdx[k], k--) { w.route.Add(nodes[routeIdx[k]]); w.bridge.Add(EdgeBridge(from, routeIdx[k])); }
            Add(w, pb, (byte)(edges[eb][2] == 1 ? 1 : 0));
        }
        Add(w, to, 0);
        if (danger.Count > 0 && CrossesDanger(w.route, w.route[0], to) && AvoidDanger(w, goal, to)) return;   // (round a fight or a ruin at night: DotMapWalkers.Danger)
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
        if (e < 0)   // no road it can reach over land: it stays in (standing out of sight it counted as out, its house dark)
        {
            bool roofed = w.pattern == Pattern.Commuter || w.pattern == Pattern.Miner || w.pattern == Pattern.Repairer;
            if (w.onBreak && roofed && (w.pos - doors[w.home]).sqrMagnitude > 1f) { w.onBreak = false; w.goal = Goal.Work; GoIn(w, 30f); w.inMine = true; return; }   // (a break at a work building no road reaches: back inside it, not home and out to work again)
            if (w.onBreak && (w.pos - doors[w.home]).sqrMagnitude > 1f) { w.state = State.Standing; w.timer = Random.Range(10f, 25f); w.sitting = true; w.goal = Goal.Work; Place(w, w.pos, false, 0, true); return; }   // (a fisher's or woodcutter's break at a spot no road reaches: a rest where it is - it was put at its door, in, and out to work again)
            w.pos = doors[w.home]; GoIn(w, RestTime(w.pattern)); return;
        }
        Add(w, pa, 0);
        int at = edges[e][Random.value < 0.5f ? 0 : 1], came = e;
        Add(w, nodes[at], (byte)(edges[e][2] == 1 ? 1 : 0));
        for (int h = 0; h < hops; h++)
        {
            var ways = adj[at]; int next = came;
            if (ways.Count > 1)
            {
                // never into the ruin while there is another way (the people keep away from it)
                int safe = 0; foreach (int e2 in ways) if (e2 != came && !InRuin(nodes[Other(e2, at)])) safe++;
                do next = ways[Random.Range(0, ways.Count)]; while (next == came || (safe > 0 && InRuin(nodes[Other(next, at)])));
            }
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
    readonly List<int> routeIdx = new List<int>();
    byte EdgeBridge(int na, int nb) { foreach (int e in adj[na]) if (Other(e, na) == nb) return (byte)(edges[e][2] == 1 ? 1 : 0); return 0; }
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
    // (objPos: each object's place, as objs; runs on a worker thread: no Unity calls)
    void BuildSpots(List<DotMapObject> objs, Vector2[] objPos, List<DotMapLayers.Entry> fixedTrees)
    {
        fishSpots.Clear(); fishLeft.Clear(); woodSpots.Clear(); woodLeft.Clear(); coverGrid.Clear(); coverFoot.Clear();
        if (edges.Count == 0) return;
        for (int i = 0; i < objs.Count; i++) { var o = objs[i]; var lp = objPos[i]; AddCover(lp.x, lp.y, lp.x + o.boxSize.x, lp.y + o.boxSize.y, o.foot.y); }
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
            var p = new Vector2(shore[i].x, shore[i].y); if (InRuin(p) || Covered(p) || !Reachable(p)) continue;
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
            if (wet(p) || InRuin(p) || Covered(p) || !Reachable(p)) continue;
            woodSpots.Add(p); woodLeft.Add(!fromLeft);   // standing left of the trunk it faces right
        }
    }
    // false: every spot is in a ruin (it takes none: no work in a ruin)
    bool GiveSpot(Walker w)
    {
        var list = w.pattern == Pattern.Fisher ? fishSpots : woodSpots; var sides = w.pattern == Pattern.Fisher ? fishLeft : woodLeft;
        if (list.Count == 0) return false;
        var taken = TakenSpots(w);
        int pick = NearPick(list, doors[w.home], i => SpotTaken(taken, list[i]) || InRuin(list[i]));   // a spot of its own choosing, not far from home, nobody else's, not in a ruin
        if (InRuin(list[pick])) pick = NearPick(list, doors[w.home], i => InRuin(list[i]));   // (all the others taken: one somebody works at, but never in a ruin)
        if (InRuin(list[pick])) return false;
        w.spot = list[pick]; w.spotLeft = sides[pick]; return true;
    }
    // work at a fair distance (user choice: far errands left no time to work, next door was too near): one of the places
    // between `workMin` and `workRange` map px of the door, at random; with fewer than 3 there, one of the 3 nearest
    // beyond workMin (or of all, when nothing is that far)
    [Tooltip("일꾼이 일하러 가는 곳의 최대 거리 (맵 픽셀, 이 안에 3곳이 안 되면 가장 가까운 3곳 중)")] public float workRange = 250f;
    [Tooltip("일꾼이 일하러 가는 곳의 최소 거리 (맵 픽셀): 집 바로 옆에서는 일하지 않아요")] public float workMin = 40f;
    readonly List<int> nearIdx = new List<int>();
    // distances along the roads (user choice), from a house to every place of a list, worked out once per house and list
    readonly Dictionary<(List<Vector2>, Vector2), float[]> roadDist = new Dictionary<(List<Vector2>, Vector2), float[]>();
    // the work distances worked out ahead, one house a tick (the first morning used to work them all out at once)
    int warmAt;
    void WarmRoads()
    {
        if (walkers.Count == 0) return;
        for (int k = 0; k < walkers.Count; k++)
        {
            var w = walkers[warmAt = (warmAt + 1) % walkers.Count];
            var list = w.pattern == Pattern.Commuter || w.pattern == Pattern.Repairer ? workBuildings : w.pattern == Pattern.Fisher ? fishSpots : w.pattern == Pattern.Woodcutter ? woodSpots : null;
            if (list == null || list.Count == 0 || w.home < 0 || w.home >= doors.Count) continue;
            if (roadDist.ContainsKey((list, doors[w.home]))) continue;
            RoadDistances(list, doors[w.home]); return;
        }
    }
    float[] RoadDistances(List<Vector2> places, Vector2 home)
    {
        if (roadDist.TryGetValue((places, home), out var d) && d.Length == places.Count) return d;
        d = new float[places.Count];
        bool was = baseCosts; baseCosts = true;   // (work distances: the ordinary roads, whatever the night holds)
        for (int i = 0; i < places.Count; i++) d[i] = RouteLen(home, places[i]);
        baseCosts = was;
        roadDist[(places, home)] = d; return d;
    }
    // the spots other fishers or woodcutters work at or are on their way to (user choice: two never share a spot)
    List<Vector2> TakenSpots(Walker self)
    {
        var l = new List<Vector2>();
        foreach (var o in walkers)
            if (o != self && (o.pattern == Pattern.Fisher || o.pattern == Pattern.Woodcutter) && o.goal == Goal.Work && !o.onBreak && (o.state == State.Working || o.state == State.Walking)) l.Add(o.spot);
        return l;
    }
    static bool SpotTaken(List<Vector2> taken, Vector2 p) { foreach (var t in taken) if ((t - p).sqrMagnitude < 4f * 4f) return true; return false; }

    int NearPick(List<Vector2> places, Vector2 home, System.Func<int, bool> skip = null)
    {
        var d = RoadDistances(places, home);
        nearIdx.Clear();
        for (int i = 0; i < places.Count; i++) if (d[i] <= workRange && d[i] >= workMin && (skip == null || !skip(i))) nearIdx.Add(i);
        if (nearIdx.Count < 3)
        {
            nearIdx.Clear();
            bool anyFar = false; for (int i = 0; i < places.Count; i++) if (d[i] >= workMin) anyFar = true;
            for (int i = 0; i < places.Count; i++)
            {
                if (anyFar && d[i] < workMin) continue;
                if (skip != null && skip(i)) continue;
                nearIdx.Add(i);
                for (int k = nearIdx.Count - 1; k > 0 && d[nearIdx[k]] < d[nearIdx[k - 1]]; k--) { int t = nearIdx[k]; nearIdx[k] = nearIdx[k - 1]; nearIdx[k - 1] = t; }
                if (nearIdx.Count > 3) nearIdx.RemoveAt(3);
            }
        }
        if (nearIdx.Count == 0 && skip != null)   // (the far ones all skipped: the nearest not skipped, however near)
            for (int i = 0; i < places.Count; i++)
            {
                if (skip(i)) continue;
                nearIdx.Add(i);
                for (int k = nearIdx.Count - 1; k > 0 && d[nearIdx[k]] < d[nearIdx[k - 1]]; k--) { int t = nearIdx[k]; nearIdx[k] = nearIdx[k - 1]; nearIdx[k - 1] = t; }
                if (nearIdx.Count > 3) nearIdx.RemoveAt(3);
            }
        if (nearIdx.Count == 0) return Random.Range(0, places.Count);   // every one skipped (all taken): any
        return nearIdx[Random.Range(0, nearIdx.Count)];
    }
    // the nearest place of a list along the roads (-1: none)
    int RoadNearest(List<Vector2> places, Vector2 from, out float dist)
    {
        int best = -1; dist = float.MaxValue;
        for (int i = 0; i < places.Count; i++) { float d = RouteLen(from, places[i]); if (d < dist) { dist = d; best = i; } }
        return best;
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
        if (w.pattern == Pattern.Merchant || w.pattern == Pattern.Keeper || w.repairing)   // pacing to and fro in front of the shop, selling (user choice); an owner before its door
        {
            int k = w.castK;
            if (k <= 0) { Place(w, w.spot, false, 0); return; }
            float span = 2f * k, t = w.anim * 1.2f;
            float off = Mathf.Round(Mathf.PingPong(t, span) - k);
            w.left = (((int)(t / span)) & 1) == 1;
            Place(w, w.spot + new Vector2(off, 0), true, 0); return;
        }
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
        if (w.state == State.Fighting) return;   // the raid moves it (FightTick)
        // a worker at work leaves in time to be home by its dusk (the walk home timed on the roads)
        if (w.goal == Goal.Work && !w.onBreak && IsWorker(w.pattern) && (w.state == State.Working || (w.state == State.Inside && w.inMine)) && ShiftOver(w)) EndShift(w);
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
                if (w.state != State.Walking) { if (w.state == State.Standing) Place(w, w.pos, false, 0, w.sitting); return; }
                break;
        }
        // walking along the route
        w.segDist += speed * dt * (w.fleeing || w.hurrying ? 1.7f : 1f);   // (running from a monster; home at a run after a fight at night)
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
        // running away (user choice: not in one heap): each in a lane of its own beside the way, where it is dry
        var drawAt = w.pos;
        if (w.fleeing && w.lane != 0 && w.bridge[w.seg] == 0)
        {
            var dir = (b - a); float dl = dir.magnitude;
            if (dl > 0.01f) { var off = new Vector2(-dir.y, dir.x) / dl * w.lane; if (!wet(w.pos + off)) drawAt = w.pos + off; }
        }
        Place(w, drawAt, true, hump);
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
            w.lantern.sortingOrder = order; w.glow.sortingOrder = order; if (w.halo != null) w.halo.sortingOrder = order;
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
