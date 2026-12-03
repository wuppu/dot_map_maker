using System.Collections.Generic;
using UnityEngine;

// Keeping out of harm's way (user choice). Where danger is: a village being fought over (or where the monsters linger
// after the fight, till they fade at sunrise), and at night every ruin (its monsters roam it). A walk never goes through
// a danger it neither starts nor ends in, in this order:
//   1. the roads: an edge with an end in danger costs `dangerCost` times its length, so the route goes round by road;
//   2. if every road still leads through it, round it over land through the woods (`Detour`: A* on a 4 px grid over dry
//      land, clear of the danger by `dangerMargin`, never over water or the castle's ground);
//   3. if not even that, into the nearest safe building to sit out the night (`HideNear`, like a night at an inn: out
//      again in the morning, when the monsters have faded);
//   4. else (nothing safe in reach) it goes the way it would have.
// One already inside a danger it is not bound for just leaves by the route (fleeing runs at 1.7x as before).
public partial class DotMapWalkers
{
    [Tooltip("위험한 곳(전투 중인 마을, 밤의 폐허)을 지나는 길의 비용 배수")] public float dangerCost = 20f;
    [Tooltip("숲으로 돌아갈 때 위험한 곳에서 떨어지는 거리 (맵 픽셀)")] public float dangerMargin = 12f;

    readonly List<Vector3> danger = new List<Vector3>();   // x, y, radius
    int detoursThisTick;   // (a few A* a tick at most: no frame drop when many need one at once)
    long dangerKey;

    // where the danger is now; the cached routes go when it changes
    void UpdateDanger()
    {
        detoursThisTick = 0; dangerSearches = 0;
        // those to turn off a new danger, a few a tick
        for (int k = 0; k < 4 && rerouteQ.Count > 0; k++) Reroute(rerouteQ.Dequeue());
        danger.Clear();
        foreach (var b in bands)
            if (b.target != null && (b.phase == RaidPhase.Fight || b.phase == RaidPhase.Retreat))
            {
                var z = new Vector3(b.target.centre.x, b.target.centre.y, Mathf.Max(25f, b.target.radius + 25f));
                if (!danger.Exists(a => (a - z).sqrMagnitude < 1f)) danger.Add(z);
            }
        if (NightNow()) foreach (var a in ruinAreas) if (!danger.Exists(d => (d - a).sqrMagnitude < 1f)) danger.Add(a);
        long key = danger.Count;
        foreach (var z in danger) key = key * 1000003L + Mathf.RoundToInt(z.x) * 7919 + Mathf.RoundToInt(z.y) * 104729 + Mathf.RoundToInt(z.z);
        if (key == dangerKey) return;
        dangerKey = key; pathCacheDanger.Clear();   // (the ordinary routes and the work distances stay)
        // a new danger: whoever is on the way through it now turns off (a few a tick: UpdateDanger)
        rerouteQ.Clear();
        if (danger.Count == 0) return;
        foreach (var w in walkers) if (w.state == State.Walking && !w.fighting) rerouteQ.Enqueue(w);
    }
    readonly Queue<Walker> rerouteQ = new Queue<Walker>();
    readonly List<Vector2> restWay = new List<Vector2>();
    // the rest of its way checked from where it is; through a danger now: a new way
    void Reroute(Walker w)
    {
        if (!walkers.Contains(w) || w.state != State.Walking || w.fighting || w.route.Count < 2 || w.seg >= w.route.Count - 1) return;
        var dest = w.route[w.route.Count - 1];
        restWay.Clear(); restWay.Add(w.pos); for (int k = w.seg + 1; k < w.route.Count; k++) restWay.Add(w.route[k]);
        if (!CrossesDanger(restWay, w.pos, dest)) return;
        if (w.goal == Goal.Stroll) Walk(w, Goal.Home, doors[w.home]); else Walk(w, w.goal, dest);
    }
    bool InZone(Vector3 z, Vector2 p, float extra = 0f) { float r = z.z + extra; return (p - new Vector2(z.x, z.y)).sqrMagnitude < r * r; }
    bool InDanger(Vector2 p) { foreach (var z in danger) if (InZone(z, p)) return true; return false; }

    // after Walk made its road route: does it pass a danger that is neither where it starts nor where it is going?
    bool CrossesDanger(List<Vector2> route, Vector2 from, Vector2 to)
    {
        if (danger.Count == 0 || route.Count < 2) return false;
        foreach (var z in danger)
        {
            if (InZone(z, from) || InZone(z, to)) continue;
            for (int i = 1; i < route.Count; i++)
            {
                Vector2 a = route[i - 1], b = route[i]; int n = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / 2f));
                for (int k = 0; k <= n; k++) if (InZone(z, Vector2.Lerp(a, b, k / (float)n))) return true;
            }
        }
        return false;
    }
    // the way round it: 2. through the woods, 3. a safe building for the night; false: nothing better than the road
    bool AvoidDanger(Walker w, Goal goal, Vector2 to)
    {
        var from = w.route.Count > 0 ? w.route[0] : w.pos;
        var path = new List<Vector2>();
        if (detoursThisTick < 2 && ++detoursThisTick > 0 && Detour(from, to, path))
        {
            w.goal = goal; w.route.Clear(); w.bridge.Clear(); w.route.Add(from);
            foreach (var q in path) Add(w, q, 0);
            Add(w, to, 0); Begin(w); return true;
        }
        return HideNear(w, from);
    }
    // round the danger over dry land: A* on the monsters' 4 px grid (DotMapWalkers.Raid: water and the dry steps worked
    // out once per map; its arrays reused), never on the castle's ground, clear of the danger by dangerMargin
    int[] dzMark; int dzGen;
    bool Detour(Vector2 from, Vector2 to, List<Vector2> path)
    {
        path.Clear();
        EnsureLandGrid();
        int gw = lgW, gh = lgH, n = gw * gh;
        if (dzMark == null || dzMark.Length != n) { dzMark = new int[n]; dzGen = 0; }
        dzGen++;
        // the cells to keep off: the dangers it neither starts nor ends in (with the margin), and the castle's ground
        foreach (var z in danger)
        {
            if (InZone(z, from) || InZone(z, to)) continue;
            float r = z.z + dangerMargin;
            int x0 = Mathf.Max(0, Mathf.FloorToInt((z.x - r + mapW / 2f) / LS)), x1 = Mathf.Min(gw - 1, Mathf.CeilToInt((z.x + r + mapW / 2f) / LS));
            int y0 = Mathf.Max(0, Mathf.FloorToInt((z.y - r + mapH / 2f) / LS)), y1 = Mathf.Min(gh - 1, Mathf.CeilToInt((z.y + r + mapH / 2f) / LS));
            for (int gy = y0; gy <= y1; gy++) for (int gx = x0; gx <= x1; gx++) if (InZone(z, LP(gx, gy), dangerMargin)) dzMark[gy * gw + gx] = dzGen;
        }
        foreach (var c in castleRects)
        {
            int x0 = Mathf.Max(0, Mathf.FloorToInt((c.x + mapW / 2f) / LS)), x1 = Mathf.Min(gw - 1, Mathf.CeilToInt((c.z + mapW / 2f) / LS));
            int y0 = Mathf.Max(0, Mathf.FloorToInt((c.y + mapH / 2f) / LS)), y1 = Mathf.Min(gh - 1, Mathf.CeilToInt((c.w + mapH / 2f) / LS));
            for (int gy = y0; gy <= y1; gy++) for (int gx = x0; gx <= x1; gx++) dzMark[gy * gw + gx] = dzGen;
        }
        System.Func<int, bool> Free = i => !lgWet[i] && dzMark[i] != dzGen;
        int sx = Mathf.Clamp(Mathf.FloorToInt((from.x + mapW / 2f) / LS), 1, gw - 2), sy = Mathf.Clamp(Mathf.FloorToInt((from.y + mapH / 2f) / LS), 1, gh - 2);
        int tx = Mathf.Clamp(Mathf.FloorToInt((to.x + mapW / 2f) / LS), 1, gw - 2), ty = Mathf.Clamp(Mathf.FloorToInt((to.y + mapH / 2f) / LS), 1, gh - 2);
        int s0 = sy * gw + sx, goal = ty * gw + tx;
        if (!Free(goal) || !Free(s0)) return false;
        lgGen++;
        lgSeen[s0] = lgGen; lgG[s0] = 0; lgPrev[s0] = -1;
        var hf = new List<float>(); var hi = new List<int>();
        void Push(float f, int i)
        {
            hf.Add(f); hi.Add(i); int c = hf.Count - 1;
            while (c > 0) { int q = (c - 1) / 2; if (hf[q] <= hf[c]) break; float tf = hf[q]; hf[q] = hf[c]; hf[c] = tf; int ti = hi[q]; hi[q] = hi[c]; hi[c] = ti; c = q; }
        }
        int PopMin()
        {
            int top = hi[0]; int last = hf.Count - 1; hf[0] = hf[last]; hi[0] = hi[last]; hf.RemoveAt(last); hi.RemoveAt(last);
            int c = 0;
            while (true) { int l = c * 2 + 1, r = l + 1, m = c; if (l < hf.Count && hf[l] < hf[m]) m = l; if (r < hf.Count && hf[r] < hf[m]) m = r; if (m == c) break; float tf = hf[m]; hf[m] = hf[c]; hf[c] = tf; int ti = hi[m]; hi[m] = hi[c]; hi[c] = ti; c = m; }
            return top;
        }
        Push(0, s0);
        int settled = 0; bool found = false;
        while (hf.Count > 0 && settled < 30000)
        {
            int cur = PopMin(); if (lgDone[cur] == lgGen) continue; lgDone[cur] = lgGen; settled++;
            if (cur == goal) { found = true; break; }
            int cx = cur % gw, cy = cur / gw; byte bits = lgDir[cur];
            for (int k = 0; k < 8; k++)
            {
                if ((bits & (1 << k)) == 0) continue;
                int nx = cx + LDX[k], ny = cy + LDY[k], ni = ny * gw + nx;
                if (lgDone[ni] == lgGen || !Free(ni)) continue;
                if (k >= 4 && (!Free(cy * gw + nx) || !Free(ny * gw + cx))) continue;
                float ng = lgG[cur] + (k < 4 ? 1f : 1.414f);
                if (lgSeen[ni] != lgGen || ng < lgG[ni]) { lgSeen[ni] = lgGen; lgG[ni] = ng; lgPrev[ni] = cur; Push(ng + Mathf.Sqrt((nx - tx) * (nx - tx) + (ny - ty) * (ny - ty)), ni); }
            }
        }
        if (!found) return false;
        var rev = new List<Vector2>(); for (int c = goal; c >= 0 && c != s0; c = lgPrev[c]) rev.Add(LP(c % gw, c / gw));
        rev.Reverse();
        // the first and last steps from and to the real points must be dry too
        if (rev.Count > 0 && (!DryLine(from, rev[0]) || !DryLine(rev[rev.Count - 1], to))) return false;
        path.AddRange(rev);
        return true;
    }
    // into the nearest building out of danger reached in a straight line over land, for the night (a lodging)
    bool HideNear(Walker w, Vector2 from)
    {
        // the 8 nearest doors within 120 px by straight distance first, then the line checks on those only
        var near = new List<(float d, int i)>();
        for (int i = 0; i < doorsAtInit && i < doors.Count; i++)
        {
            float d = (doors[i] - from).sqrMagnitude; if (d >= 120f * 120f || IsClosedDoor(i)) continue;
            if (near.Count < 8) near.Add((d, i));
            else { int far = 0; for (int k = 1; k < near.Count; k++) if (near[k].d > near[far].d) far = k; if (d < near[far].d) near[far] = (d, i); }
        }
        near.Sort((a, b) => a.d != b.d ? a.d.CompareTo(b.d) : a.i.CompareTo(b.i));
        int best = -1;
        foreach (var c in near)
        {
            int i = c.i; if (InRuin(doors[i]) || InDanger(doors[i]) || !DryLine(from, doors[i])) continue;
            if (i != w.home && ShelterLoad(doors[i]) >= GuestCap(i)) continue;   // (full: an inn holds innCapacity, a house a couple of guests)
            bool crosses = false; int n = Mathf.Max(1, Mathf.CeilToInt(Mathf.Sqrt(c.d) / 2f));
            foreach (var z in danger) { if (InZone(z, from)) continue; for (int k = 0; k <= n && !crosses; k++) if (InZone(z, Vector2.Lerp(from, doors[i], k / (float)n))) crosses = true; }
            if (crosses) continue;
            best = i; break;
        }
        if (best < 0) return false;
        if (best == w.home) { w.goal = Goal.Home; w.route.Clear(); w.bridge.Clear(); w.route.Add(from); Add(w, doors[best], 0); Begin(w); return true; }
        w.goal = Goal.Inn; w.route.Clear(); w.bridge.Clear(); w.route.Add(from); Add(w, doors[best], 0); Begin(w);   // (in there till morning)
        return true;
    }
}
