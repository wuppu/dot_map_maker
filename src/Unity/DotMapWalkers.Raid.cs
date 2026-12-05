using System.Collections.Generic;
using UnityEngine;

// Raids (user choice): every night (`raidChance` a night, or StartRaid: the settings' ATTACK button) the
// monsters band together at their ruin and march on a village near it (one of the three nearest still standing; the
// castle only when no village is left), straight through the woods over dry land, never near the castle otherwise.
// There the fighters (commuters, woodcutters, miners) come out to meet them and the others run home and hide. One on one,
// 3 hits each: a fighter hits 40 % of the time a second, a monster 50 %. A dead person never comes back; a dead monster
// rises again the next day at its own ruin. A monster with nobody to fight sets the buildings on fire: the fire burns
// till morning and leaves a dark stain. All fighters dead: the village falls (DotMapRuins turns it to ruin over the
// days), its survivors go to live at the castle, an old manor or an inn, and its dead rise as monsters there. The
// monsters dead or the night over: they linger in the village they fought (a village they took they burn down first)
// and fade out at sunrise, to come out of their own ruin again the next night. Survivors repair their stained houses over
// `repairDays` (in and out, pacing round the house, short strolls); repairers mend the rest (DotMapWalkers.Repair).
public partial class DotMapWalkers
{
    [Tooltip("밤마다 폐허마다 몬스터가 마을을 공격할 확률 (기본 10%; 설정 ATTACK ON이면 100%)")] [Range(0, 1)] public float raidChance = 0.1f;
    [Tooltip("사람이 한 번 공격할 때 맞힐 확률")] [Range(0, 1)] public float fighterHit = 0.4f;
    [Tooltip("몬스터가 한 번 공격할 때 맞힐 확률")] [Range(0, 1)] public float monsterHit = 0.5f;
    [Tooltip("사람과 몬스터의 체력")] public int startHp = 3;
    const float FullDark = 21f, DarkUntil = 4.5f;   // the sky fully dark (DotMapAtmosphere.Stops: night from 21:00 to 4:30, light hours)
    [Tooltip("마지막 결전: 성이 몬스터를 알아채는 거리 (성 둘레에서 맵 픽셀, 마을은 40)")] public float castleSight = 120f;
    [Tooltip("습격 때 피난처로 가는 길이 이 시간(게임 시간)보다 길면 피난 가지 않고 집에 숨어요")] public float evacHours = 0.5f;
    [Tooltip("살아남은 사람이 얼룩진 집을 다 고치는 데 걸리는 게임 일수")] public float repairDays = 2f;

    enum RaidPhase { None, March, Fight, Retreat }
    // a ruin's band on a raid (user choice: each ruin's monsters go on their own, against villages near their ruin)
    class Band { public Vector3 area; public DotMapVillage target; public RaidPhase phase; public float clock, dawnClock; public bool atNight, anyFell; public readonly List<Monster> members = new List<Monster>(); }
    readonly List<Band> bands = new List<Band>();
    bool rolledTonight;
    // a village fell tonight: the castle's last stand waits for the next night (user choice: its survivors get to the castle,
    // instead of finding it at war and staying on in their ruined houses)
    bool fellTonight;
    public bool RaidActive => bands.Count > 0;
    /// <summary>What the raids are doing, for a status line ("" with none).</summary>
    public string RaidStatus
    {
        get
        {
            foreach (var b in bands) if (b.target != null) return (b.phase == RaidPhase.Fight ? "FIGHT AT " : b.phase == RaidPhase.Retreat ? "RETREAT FROM " : "MARCH ON ") + b.target.placeName + (bands.Count > 1 ? "  +" + (bands.Count - 1) : "");
            return "";
        }
    }

    // who fights (user choice: more of them): every worker, and one in three of the others (fixed per person, by name)
    static bool IsFighter(Walker w)
    {
        if (IsWorker(w.pattern)) return true;
        int h = 0; foreach (char c in w.personName) h = h * 31 + c;
        return (h & 0x7fffffff) % 3 == 0;
    }

    // ---- the dead, the closed houses, the people who had to move ----
    class Dead { public string name; public int door, village, pattern; public bool risen; }   // risen: walks its ruin as a monster
    readonly List<Dead> deadList = new List<Dead>();
    int doorsAtInit, lost;
    bool[] closed = new bool[0];
    bool IsClosedDoor(int i) { return i >= 0 && i < closed.Length && closed[i]; }
    /// <summary>A house whose people are dead or gone (dark for good).</summary>
    public bool IsClosed(DotMapObject house) { return house != null && homeIndex.TryGetValue(house, out int i) && IsClosedDoor(i); }
    void EnsureDoorArrays()
    {
        if (closed.Length < doors.Count) System.Array.Resize(ref closed, doors.Count);
        if (away == null || away.Length < doors.Count) away = new bool[doors.Count];
        if (resident == null || resident.Length < doors.Count) resident = new bool[doors.Count];
    }
    int AddDoor(Vector2 p, int village) { doors.Add(p); doorVillage.Add(village); EnsureDoorArrays(); return doors.Count - 1; }

    // the places and the ruins component, found once (user: less work; the places never change after the map is built,
    // and a search of the whole map's objects each time was the costly part)
    DotMapVillage[] placesCache; DotMapRuins ruinsCache;
    DotMapVillage[] Places() { if (placesCache == null) placesCache = GetComponentsInChildren<DotMapVillage>(true); return placesCache; }
    DotMapRuins Ruins() { if (ruinsCache == null) ruinsCache = GetComponent<DotMapRuins>(); return ruinsCache; }
    bool CastleFallen() { var r = Ruins(); return r != null && r.IsFallen(-1); }
    bool Standing(DotMapVillage v) { var r = Ruins(); return v != null && !v.ruined && (r == null || !r.IsFallen(v.kind == DotMapVillage.Kind.Castle ? -1 : v.number)); }
    // a village's people: every walker whose home is one of its doors
    int VillageNumberOf(DotMapVillage v) { return v.kind == DotMapVillage.Kind.Castle ? -1 : v.number; }
    // a door from which no road is reached over land (its people stay in)
    bool NoRoad(int door) { if (door < 0 || door >= doors.Count) return true; NearestDry(doors[door], out int e, out _, out _); return e < 0; }
    // a place's people: whoever has a house of it, and those sheltering there (in a shelter that is one of its own buildings:
    // a neighbour village's inn or the castle gate inside its reach is not, or a fall there moved their refugees and closed their door)
    bool LivesIn(Walker w, DotMapVillage v)
    {
        if (v == null) return false;
        if (VillageOf(w.home) == VillageNumberOf(v)) return true;
        if (w.home < doorsAtInit || w.home >= doors.Count) return false;
        return ShelterPlace(doors[w.home]) == v;
    }
    // the place a shelter's door belongs to: the one with the building whose foot it stands by (found once per door)
    readonly Dictionary<long, DotMapVillage> shelterPlace = new Dictionary<long, DotMapVillage>();
    DotMapVillage ShelterPlace(Vector2 door)
    {
        long key = Mathf.RoundToInt(door.x) * 100000L + Mathf.RoundToInt(door.y);
        if (shelterPlace.TryGetValue(key, out var place)) return place;
        place = null; float bd = 3.5f * 3.5f;   // (an inn's or a keep's door is 1 px before its foot, the castle gate's 3)
        foreach (var pl in Places()) foreach (var b in pl.buildings) { if (b == null) continue; float d = (b.foot - door).sqrMagnitude; if (d < bd) { bd = d; place = pl; } }
        shelterPlace[key] = place; return place;
    }

    // ---- start: each ruin's own monsters, a band of their own (user choice), against a village near their ruin ----
    /// <summary>Send every ruin's band on a raid now (the settings' ATTACK button). False when none can go.</summary>
    public bool StartRaid()
    {
        if (!monsters) return false;
        bool any = false;
        foreach (var g in MonsterGroups()) if (StartBand(g)) any = true;
        return any;
    }
    // the monsters by the ruin they roam (the ones not on a raid and alive)
    List<List<Monster>> MonsterGroups()
    {
        var groups = new List<List<Monster>>(); var keys = new List<Vector3>();
        foreach (var m in monsterList)
        {
            if (m.state == MState.Dead || m.state == MState.Raid) continue;
            int k = keys.FindIndex(a => (a - m.area).sqrMagnitude < 1f);
            if (k < 0) { keys.Add(m.area); groups.Add(new List<Monster>()); k = keys.Count - 1; }
            groups[k].Add(m);
        }
        return groups;
    }
    bool StartBand(List<Monster> group)
    {
        if (group.Count == 0) return false;
        var home = new Vector2(group[0].area.x, group[0].area.y);
        // the target: one of the three standing villages nearest its own ruin; the castle only when none is left
        var vs = new List<DotMapVillage>(); DotMapVillage castle = null;
        foreach (var p in Places())
        {
            if (!Standing(p)) continue;
            if (p.kind == DotMapVillage.Kind.Castle) castle = p;
            else if (p.kind == DotMapVillage.Kind.Village && p.HouseCount > 0) vs.Add(p);
        }
        vs.Sort((a, b) => (a.centre - home).sqrMagnitude.CompareTo((b.centre - home).sqrMagnitude));
        // at night only those it can reach with two hours left before sunrise (the walk over land about 1.3 times the
        // straight way, an hour's start); the button's raid by day goes anyway
        var target = vs.Count > 0 ? vs[Random.Range(0, Mathf.Min(3, vs.Count))] : castle;
        if (target == null || (target == castle && fellTonight)) return false;
        var band = new Band { area = group[0].area, target = target, phase = RaidPhase.March, atNight = NightNow() };
        // each on its own (user choice): its own start (within the first game hour), pace and way, to its own spot in the village
        foreach (var m in group)
        {
            if (m.path == null) m.path = new List<Vector2>();
            m.path.Clear();   // (its way is worked out when it sets out: not all of the band's in one frame)
            m.state = MState.Raid; m.band = band; m.hp = startHp; m.foe = null; m.bld = null; m.timer = 0; m.burn = 0; m.arrived = false;
            m.step = 0; m.delay = Random.Range(0f, 1f); m.pace = Random.Range(0.8f, 1.15f); m.linger = false; m.wandering = false; m.fadeT = 0; m.hasSpot = false; m.atSpot = false; m.hop.Clear(); m.noReach.Clear(); m.stuckT = 0; m.sr.enabled = true; ShowGlow(m, true);
            // (one inside comes out of its ruin when its own start comes; one already out roaming it stays in sight and sets out
            // from where it stands: it was hidden and came out at its home spot, a jump of up to the ruin's size)
            band.members.Add(m);
        }
        if (band.members.Count == 0) return false;
        bands.Add(band);
        if (target.kind == DotMapVillage.Kind.Castle) BeginFight(band);   // (the last stand: all out at once, user choice)
        return true;
    }
    bool NightNow() { if (atmosphere == null) return false; float h = atmosphere.SunHour; return h >= DotMapAtmosphere.ModelSunset || h < DotMapAtmosphere.ModelSunrise; }

    // over dry land on a 4 px grid (8 ways, A* with a heap), never near the castle unless it is the target, going round
    // the villages it is not after (user choice: not straight through them; a cell in one costs 10 times, so it goes round
    // where it can), then pulled straight where the line is clear, so it walks in long natural lines; false: no way
    // the ground the monsters cross, worked out once per map (user: no frame drop when a band sets out): per 4 px cell
    // water (or the map's edge), the castle's 50 px margin, and which of the 8 steps to a neighbour stay dry (no corner
    // of the water cut, no stream narrower than a cell crossed); the search reuses its arrays (a stamp per search)
    const float LS = 4f;
    int lgW, lgH, lgGen; bool[] lgWet, lgCastle; byte[] lgDir; float[] lgG; int[] lgPrev, lgSeen, lgDone;
    static readonly int[] LDX = { 1, -1, 0, 0, 1, 1, -1, -1 }, LDY = { 0, 0, 1, -1, 1, -1, 1, -1 };
    Vector2 LP(int gx, int gy) { return new Vector2(gx * LS - mapW / 2f + LS / 2, gy * LS - mapH / 2f + LS / 2); }
    // (worked out on a worker thread from Init, user: no stop when a new map comes in; about 0.5 s on a 4x map; it reads
    // only the water map and the castle's rectangles, which nothing changes after Init, and the first use waits for it)
    System.Threading.Tasks.Task lgJob;
    void StartLandGrid()
    {
        JoinLandGrid(); lgWet = null;
        int gw = Mathf.CeilToInt(mapW / LS), gh = Mathf.CeilToInt(mapH / LS);
        lgJob = System.Threading.Tasks.Task.Run(() => BuildLandGrid(gw, gh));
    }
    void JoinLandGrid()
    {
        if (lgJob == null) return;
        var j = lgJob; lgJob = null;
        try { j.Wait(); } catch (System.Exception ex) { Debug.LogWarning("DotMapWalkers: land grid: " + ex); lgWet = null; }
    }
    void EnsureLandGrid()
    {
        JoinLandGrid();
        int gw = Mathf.CeilToInt(mapW / LS), gh = Mathf.CeilToInt(mapH / LS);
        if (lgWet != null && lgW == gw && lgH == gh) return;
        BuildLandGrid(gw, gh);
    }
    void BuildLandGrid(int gw, int gh)
    {
        int n = gw * gh;
        lgW = gw; lgH = gh;
        lgWet = new bool[n]; lgCastle = new bool[n]; lgDir = new byte[n]; lgG = new float[n]; lgPrev = new int[n]; lgSeen = new int[n]; lgDone = new int[n]; lgGen = 0;
        for (int gy = 0; gy < gh; gy++) for (int gx = 0; gx < gw; gx++)
        {
            int i = gy * gw + gx; var p = LP(gx, gy);
            lgWet[i] = gx < 1 || gy < 1 || gx >= gw - 1 || gy >= gh - 1 || (wetMap != null && WetOnly(p));
            foreach (var c in castleRects) if (p.x > c.x - 50 && p.x < c.z + 50 && p.y > c.y - 50 && p.y < c.w + 50) lgCastle[i] = true;
        }
        for (int gy = 1; gy < gh - 1; gy++) for (int gx = 1; gx < gw - 1; gx++)
        {
            int i = gy * gw + gx; if (lgWet[i]) continue;
            byte bits = 0; var pa = LP(gx, gy);
            for (int k = 0; k < 8; k++)
            {
                int nx = gx + LDX[k], ny = gy + LDY[k], ni = ny * gw + nx; if (lgWet[ni]) continue;
                if (k >= 4 && (lgWet[gy * gw + nx] || lgWet[ny * gw + gx])) continue;   // (no cutting a corner of the water)
                bool dry = true; var pb = LP(nx, ny);
                if (wetMap != null && WetCrossed(pa, pb)) dry = false;   // (nor a stream narrower than a cell: every pixel between)
                if (dry) bits |= (byte)(1 << k);
            }
            lgDir[i] = bits;
        }
    }
    // over dry land on a 4 px grid (8 ways, A* with a heap), never near the castle unless it is the target, going round
    // the villages it is not after (user choice: not straight through them; a cell in one costs 10 times, so it goes round
    // where it can), then pulled straight where the line is clear, so it walks in long natural lines; false: no way
    bool LandPath(Vector2 from, Vector2 to, bool toCastle, List<Vector2> path, DotMapVillage target = null)
    {
        path.Clear();
        EnsureLandGrid();
        int gw = lgW, gh = lgH;
        var avoid = new List<Vector3>();
        foreach (var pl in Places())
        {
            if (pl == target || pl.kind == DotMapVillage.Kind.Mine || pl.kind == DotMapVillage.Kind.Castle || !Standing(pl)) continue;
            var z = new Vector3(pl.centre.x, pl.centre.y, Mathf.Max(20f, pl.radius + 20f));
            if (InZone(z, from) || InZone(z, to)) continue;
            avoid.Add(z);
        }
        bool walls = toCastle && castleRects.Count > 0 && !CastleFallen();   // (to the castle: round its walls, not over them)
        System.Func<int, bool> Free = i => !lgWet[i] && (toCastle ? !(walls && InCastleBlock(LP(i % gw, i / gw))) : !lgCastle[i]);
        System.Func<Vector2, bool> InAvoid = p => { foreach (var z in avoid) if (InZone(z, p)) return true; return false; };
        // the cells of the villages it goes round, marked once (not a check of every village at every step)
        if (dzMark == null || dzMark.Length != gw * gh) { dzMark = new int[gw * gh]; dzGen = 0; }
        dzGen++; int avoidGen = dzGen;
        foreach (var z in avoid)
        {
            int x0 = Mathf.Max(0, Mathf.FloorToInt((z.x - z.z + mapW / 2f) / LS)), x1 = Mathf.Min(gw - 1, Mathf.CeilToInt((z.x + z.z + mapW / 2f) / LS));
            int y0 = Mathf.Max(0, Mathf.FloorToInt((z.y - z.z + mapH / 2f) / LS)), y1 = Mathf.Min(gh - 1, Mathf.CeilToInt((z.y + z.z + mapH / 2f) / LS));
            for (int gy = y0; gy <= y1; gy++) for (int gx = x0; gx <= x1; gx++) if (InZone(z, LP(gx, gy))) dzMark[gy * gw + gx] = avoidGen;
        }
        int sx = Mathf.Clamp(Mathf.FloorToInt((from.x + mapW / 2f) / LS), 1, gw - 2), sy = Mathf.Clamp(Mathf.FloorToInt((from.y + mapH / 2f) / LS), 1, gh - 2);
        int tx = Mathf.Clamp(Mathf.FloorToInt((to.x + mapW / 2f) / LS), 1, gw - 2), ty = Mathf.Clamp(Mathf.FloorToInt((to.y + mapH / 2f) / LS), 1, gh - 2);
        if (!Free(ty * gw + tx)) { bool found = false; for (int r = 1; r < 12 && !found; r++) for (int dy = -r; dy <= r && !found; dy++) for (int dx = -r; dx <= r; dx++) { int x = tx + dx, y = ty + dy; if (x < 1 || y < 1 || x >= gw - 1 || y >= gh - 1) continue; if (Free(y * gw + x)) { tx = x; ty = y; found = true; break; } } if (!found) return false; }
        lgGen++;
        int s0 = sy * gw + sx, goal = ty * gw + tx;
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
            while (true) { int l = c * 2 + 1, rr = l + 1, m = c; if (l < hf.Count && hf[l] < hf[m]) m = l; if (rr < hf.Count && hf[rr] < hf[m]) m = rr; if (m == c) break; float tf = hf[m]; hf[m] = hf[c]; hf[c] = tf; int ti = hi[m]; hi[m] = hi[c]; hi[c] = ti; c = m; }
            return top;
        }
        Push(0, s0);
        int settled = 0; bool reached = false;
        while (hf.Count > 0 && settled < 60000)
        {
            int cur = PopMin(); if (lgDone[cur] == lgGen) continue; lgDone[cur] = lgGen; settled++;
            if (cur == goal) { reached = true; break; }
            int cx = cur % gw, cy = cur / gw; byte bits = cur == s0 ? (byte)255 : lgDir[cur];
            for (int k = 0; k < 8; k++)
            {
                if ((bits & (1 << k)) == 0) continue;
                int nx = cx + LDX[k], ny = cy + LDY[k]; if (nx < 1 || ny < 1 || nx >= gw - 1 || ny >= gh - 1) continue;
                int ni = ny * gw + nx; if (lgDone[ni] == lgGen || !Free(ni)) continue;
                if (cur == s0 && k >= 4 && (!Free(cy * gw + nx) || !Free(ny * gw + cx))) continue;
                if (!toCastle && k >= 4 && (lgCastle[cy * gw + nx] || lgCastle[ny * gw + cx])) continue;
                float ng = lgG[cur] + (k < 4 ? 1f : 1.414f) * (dzMark[ni] == avoidGen ? 10f : 1f);
                if (lgSeen[ni] != lgGen || ng < lgG[ni]) { lgSeen[ni] = lgGen; lgG[ni] = ng; lgPrev[ni] = cur; Push(ng + Mathf.Sqrt((nx - tx) * (nx - tx) + (ny - ty) * (ny - ty)), ni); }
            }
        }
        if (!reached && goal != s0) return false;
        var rev = new List<Vector2>(); for (int c = goal; c >= 0; c = c == s0 ? -1 : lgPrev[c]) rev.Add(LP(c % gw, c / gw));
        rev.Reverse(); rev[0] = from;
        // pulled straight (user choice: no zigzag along the grid): on from each point as far as the line stays clear (dry,
        // clear of the castle, no deeper into a village it goes round than the grid way went)
        System.Func<Vector2, bool> Blocked = p =>
        {
            if (wetMap != null && WetOnly(p)) return true;
            if (!toCastle) foreach (var c in castleRects) if (p.x > c.x - 50 && p.x < c.z + 50 && p.y > c.y - 50 && p.y < c.w + 50) return true;
            return walls && InCastleBlock(p);
        };
        System.Func<Vector2, Vector2, bool> Clear = (a, b) =>
        {
            if (wetMap != null && WetCrossed(a, b)) return false;   // (every pixel it passes through: a sample a pixel cut the shore's corners)
            int m = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b)));
            for (int k = 1; k < m; k++) { var q = Vector2.Lerp(a, b, k / (float)m); if (Blocked(q) || (avoid.Count > 0 && InAvoid(q) && !InAvoid(a) && !InAvoid(b))) return false; }
            return true;
        };
        path.Add(rev[0]);
        for (int i = 0; i < rev.Count - 1;)
        {
            // as far on as the line stays clear: doubling the reach, then halving back (a few checks, not one per point)
            int j = i + 1, step = 1;
            while (j + step < rev.Count && Clear(rev[i], rev[j + step])) { j += step; step *= 2; }
            for (step /= 2; step >= 1; step /= 2) if (j + step < rev.Count && Clear(rev[i], rev[j + step])) j += step;
            path.Add(rev[j]); i = j;
        }
        return true;
    }
    // water only (the castle's ground is not water: a band may cross it when the castle is the target)
    bool WetOnly(Vector2 p)
    {
        int mx = Mathf.FloorToInt(p.x + mapW / 2f), my = Mathf.FloorToInt(mapH / 2f - p.y);
        if (mx < 0 || my < 0 || mx >= mapW || my >= mapH) return true;
        return wetMap[my * mapW + mx];
    }

    // ---- each tick (game-paced dt) ----
    void RaidTick(float dt)
    {
        HomeQTick(dt);
        if (bands.Count == 0) { BuryMonsters(); return; }
        float hours = dt * HoursPerSecond() / Mathf.Max(0.01f, Pace());
        bandsTick.Clear(); bandsTick.AddRange(bands); fightTargets.Clear(); foreach (var b in bandsTick) BandTick(b, dt, hours);
        BuryMonsters();
    }
    void BandTick(Band b, float dt, float hours)
    {
        b.clock += hours;
        bool dawn = b.atNight && !NightNow();
        float sp = monsterSpeed * 1.2f * dt;
        // the fight decided (user choice): each lingers in the village, wandering about, and fades out at sunrise where it
        // is (each a little after the other); the next night it comes out of its own ruin again
        bool anyLeft = false;
        foreach (var m in b.members)
        {
            if (m.state != MState.Raid) continue;
            anyLeft = true;
            if (!m.linger) continue;
            if (m.delay > 0 || !m.go.activeSelf) { BackToRuin(m); continue; }   // never set out
            if (!NightNow() || m.fadeDelay < 0)   // (sunrise; or the band routed: at once)
            {
                m.fadeDelay -= hours;
                if (m.fadeDelay <= 0)
                {
                    m.fadeT += dt / Mathf.Max(0.01f, Pace());   // (real seconds: a fast clock doesn't hurry the fading)
                    bool show = Random.value > Mathf.Pow(Mathf.Clamp01(m.fadeT / 1.5f), 0.7f);   // flickering out, more off than on
                    m.sr.enabled = show; ShowGlow(m, show);
                    if (m.fadeT >= 1.5f) { HomeAgain(m); continue; }
                }
            }
            if (!m.arrived) { if (FollowPath(m, sp * m.pace, false)) m.arrived = true; PlaceMonster(m, true); continue; }   // (still on its way: it comes anyway)
            Linger(m, b.target, dt);
        }
        if (!anyLeft) { bands.Remove(b); return; }
        if (b.phase == RaidPhase.Retreat) return;
        var arrived = arrivedTmp; arrived.Clear(); int alive = 0, waiting = 0;
        foreach (var m in b.members)
        {
            if (m.state != MState.Raid || m.linger) continue;
            alive++;
            if (m.delay > 0)
            {
                if (dawn) { BackToRuin(m); continue; }   // (sunrise and it never set out: it stays home - no march by day)
                m.delay -= hours; waiting++;
                if (m.delay <= 0)   // out of its ruin, on its way (worked out now, one at a time)
                {
                    var aim = b.target.centre + Random.insideUnitCircle * Mathf.Max(6f, b.target.radius * 0.5f);
                    bool toC = b.target.kind == DotMapVillage.Kind.Castle;
                    var from = m.go.activeSelf ? m.pos : m.home;   // (one out in its ruin sets out from where it stands)
                    if (!LandPath(from, aim, toC, m.path, b.target) && !LandPath(from, b.target.centre, toC, m.path, b.target)) { BackToRuin(m); continue; }   // (no way there: it stays home)
                    m.pos = from; m.step = 0; m.go.SetActive(true);
                }
                else if (m.go.activeSelf) PlaceMonster(m, false);   // (out in its ruin: it waits there for its start)
                continue;
            }
            // near the village (its reach + 40 px): the people there see it coming; it leaves its way to fight and burn
            float reach = FightReach(b.target);   // (the castle, the last stand: its watch sees them far off, user choice)
            if (!m.arrived && (m.pos - b.target.centre).sqrMagnitude < reach * reach) m.arrived = true;
            if (dawn && !m.arrived) { StartLinger(m); m.fadeDelay = -1f; continue; }   // (sunrise and still on its way: it gives up and fades out)
            if (!m.arrived)
            {
                if (FollowPath(m, sp * m.pace, false)) m.arrived = true;
                PlaceMonster(m, true);
                if (!m.arrived) continue;
            }
            if (b.phase == RaidPhase.March) BeginFight(b);
            if (!bands.Contains(b) || b.phase != RaidPhase.Fight) return;
            arrived.Add(m);
        }
        if (alive == 0) { EndBand(b); return; }
        if (b.phase == RaidPhase.Fight)
        {
            // the last stand: the castle's people go out to meet them on their way too
            List<Monster> foes = null;
            if (b.target.kind == DotMapVillage.Kind.Castle) { foes = new List<Monster>(); foreach (var m in b.members) if (m.state == MState.Raid && !m.linger && m.delay <= 0 && m.go.activeSelf) foes.Add(m); }
            FightTick(b, arrived, dt, foes);
            if (!bands.Contains(b) || b.phase != RaidPhase.Fight) return;
            int left = 0; foreach (var m in b.members) if (m.state == MState.Raid) left++;
            if (left == 0) { EndBand(b); return; }
        }
        // sunrise: every monster goes (user choice), those on their way and those fighting alike
        if (dawn || b.clock > 14f) EndBand(b);   // (sunrise: they go, user choice - a fight going on ends there too)
    }
    // along its own way, forward or back; true at the end
    bool FollowPath(Monster m, float dist, bool back)
    {
        if (m.path == null || m.path.Count == 0) return true;
        float left = dist;
        while (left > 0)
        {
            int next = back ? m.step - 1 : m.step + 1;
            if (next < 0 || next >= m.path.Count) return true;
            var d = m.path[next] - m.pos; float l = d.magnitude;
            if (l <= left) { m.pos = m.path[next]; m.step = next; left -= l; }
            else { m.pos += d / l * left; left = 0; }
            if (Mathf.Abs(d.x) > 0.01f) m.left = d.x < 0;
        }
        m.anim += dist / 2f;
        return back ? m.step <= 0 : m.step >= m.path.Count - 1;
    }
    void HomeAgain(Monster m)
    {
        m.state = MState.Hidden; m.pos = m.home; m.band = null; m.timer = Random.Range(0f, 4f); m.go.SetActive(false);
        m.linger = false; m.arrived = false; m.sr.enabled = true; ShowGlow(m, true);
    }
    // a raider that never set out goes back to its ruin: one inside stays in, one out in it roams it again (hiding it there
    // showed it again at its home spot a moment later)
    void BackToRuin(Monster m)
    {
        if (!m.go.activeSelf) { HomeAgain(m); return; }
        m.state = MState.Pausing; m.band = null; m.linger = false; m.arrived = false; m.timer = Random.Range(0.5f, 2f); m.sr.enabled = true; ShowGlow(m, true);
    }
    void StartLinger(Monster m) { m.linger = true; m.foe = null; m.bld = null; m.fadeDelay = Random.Range(0f, 0.15f);   // (at sunrise, one a little after the other: within some 10 game minutes)
        m.fadeT = 0; m.timer = Random.Range(0f, 2f); m.wandering = false; }
    // about the village it fought in: on dry open ground within its reach, pausing now and then; never toward the castle
    void Linger(Monster m, DotMapVillage v, float dt)
    {
        if (v == null) { PlaceMonster(m, false); return; }
        if (!m.wandering)
        {
            m.timer -= dt; PlaceMonster(m, false); if (m.timer > 0) return;
            bool castleDown = CastleFallen(), keepOff = v.kind != DotMapVillage.Kind.Castle && !castleDown;
            bool castle = v.kind == DotMapVillage.Kind.Castle;
            for (int k = 0; k < 24 && !m.wandering; k++)
            {
                // the village first (the castle: round its walls, its own circle is all its ground); none (it stopped across
                // the water from it: it stood there all night) round where it is, then under the trees too (deep in the
                // woods after the castle's last stand none was open: it stood still all night)
                var r = Random.insideUnitCircle * (k < 12 ? (castle ? 60f : Mathf.Max(8f, v.radius * 0.8f)) : k < 18 ? 14f : 24f);
                var c = k < 12 ? v.centre : m.pos;
                var q = new Vector2(Mathf.Round(c.x + r.x), Mathf.Round(c.y + r.y));
                if ((q - m.pos).sqrMagnitude < 9f || (k < 18 && Covered(q))) continue;
                if (castle && k < 12 && !castleDown && CastleGap(q) < 12f) continue;   // (not up against the walls it could not take)
                if (castleDown ? (wetMap != null && WetOnly(q)) || !DryLineM(m.pos, q) : wet(q) || !DryLine(m.pos, q)) continue;   // (the castle fallen: its ground is theirs too - lingering there they found no spot all night)
                if (keepOff && !LineOffCastle(m.pos, q, 30f)) continue;   // (the way there too: MoveMonster stops a step toward the castle, and it tried the same again and again)
                m.target = q; m.wandering = true;
            }
            if (!m.wandering) { m.timer = Random.Range(1f, 3f); return; }
        }
        var was = m.pos; MoveMonster(m, m.target, monsterSpeed * 0.8f * dt);
        if ((m.pos - m.target).sqrMagnitude < 0.25f || m.pos == was) { m.wandering = false; m.timer = Random.Range(2f, 7f); }
        PlaceMonster(m, m.wandering);
    }

    // a straight line that keeps `gap` px from the castle's walls all the way (from where it is: no nearer than now)
    bool LineOffCastle(Vector2 a, Vector2 b, float gap)
    {
        int n = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / 2f));
        for (int k = 1; k <= n; k++) { float g = CastleGap(Vector2.Lerp(a, b, k / (float)n)); if (g < gap && g < CastleGap(a)) return false; }
        return true;
    }
    // the castle's own ground (its walls + 2 px), kept free of monsters while it stands, even when it is the target (they
    // walked through it on the way to the far side)
    bool InCastleBlock(Vector2 p) { return castleRects.Count > 0 && p.x > castleBox.x - 2f && p.x < castleBox.z + 2f && p.y > castleBox.y - 2f && p.y < castleBox.w + 2f; }
    bool OnCastleWall(Vector2 p) { return InCastleBlock(p) && !CastleFallen(); }
    bool LineOverCastle(Vector2 a, Vector2 b)
    {
        if (castleRects.Count == 0) return false;
        // (only a line whose box touches the walls is walked: this runs for every monster every tick)
        bool near = false; float lx = Mathf.Min(a.x, b.x) - 2, hx = Mathf.Max(a.x, b.x) + 2, ly = Mathf.Min(a.y, b.y) - 2, hy = Mathf.Max(a.y, b.y) + 2;
        near = hx >= castleBox.x && lx <= castleBox.z && hy >= castleBox.y && ly <= castleBox.w;
        if (!near || CastleFallen()) return false;
        int n = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b)));
        for (int k = 1; k <= n; k++) if (InCastleBlock(Vector2.Lerp(a, b, k / (float)n))) return true;
        return false;
    }
    // a step that would go into the water (or cut a corner of it) turned aside (45, then 90 degrees either way) along the shore; none dry: stay
    Vector2 Around(Vector2 from, Vector2 dir, float len)
    {
        float[] turns = { 0.785f, -0.785f, 1.571f, -1.571f };
        foreach (float a in turns)
        {
            float c = Mathf.Cos(a), s = Mathf.Sin(a); var d = new Vector2(dir.x * c - dir.y * s, dir.x * s + dir.y * c);
            var to = from + d * len; if (!wet(to) && !WetCrossed(from, to)) return to;
        }
        return from;
    }
    // where a monster stands to set a building alight: before its door, or the nearest dry ground by its foot
    Vector2 BurnSpot(DotMapObject b)
    {
        var d = b.foot + new Vector2(0, -2);
        if ((wetMap == null || !WetOnly(d)) && !OnCastleWall(d)) return d;
        for (int r = 1; r <= 14; r++) for (int k = 0; k < 16; k++)
        {
            var q = b.foot + new Vector2(Mathf.Round(Mathf.Cos(k * 0.3927f) * r), Mathf.Round(Mathf.Sin(k * 0.3927f) * r));
            if ((wetMap == null || !WetOnly(q)) && !OnCastleWall(q)) return q;   // (and off the castle's ground while it stands)
        }
        return d;
    }
    // a straight line over land (water only: a monster may cross the castle's ground where it is allowed)
    bool DryLineM(Vector2 a, Vector2 b)
    {
        return !WetCrossed(a, b);   // (every pixel it passes through)
    }
    // toward a place in the village: straight where the line is dry, else round the water by a way over land (made once
    // per aim); false when there is no way, or it has come no nearer for 3 s (stuck): the caller gives up on that aim
    bool MoveTo(Monster m, Vector2 aim, float step, Band b)
    {
        if (DryLineM(m.pos, aim) && !LineOverCastle(m.pos, aim)) { m.hop.Clear(); MoveMonster(m, aim, step); }
        else
        {
            if (m.hop.Count == 0 || (m.hopGoal - aim).sqrMagnitude > 16f)
            {
                m.hopGoal = aim;
                bool toCastle = b != null && b.target != null && b.target.kind == DotMapVillage.Kind.Castle;
                if (!LandPath(m.pos, aim, toCastle, m.hop, b != null ? b.target : null) || m.hop.Count < 2) { m.hop.Clear(); return false; }
                m.hop.RemoveAt(0);
            }
            while (m.hop.Count > 0 && (m.hop[0] - m.pos).sqrMagnitude < 0.25f) m.hop.RemoveAt(0);
            if (m.hop.Count > 0) MoveMonster(m, m.hop[0], step); else MoveMonster(m, aim, step);
        }
        // stuck: no nearer its next point for 3 s (user: they gathered on a shore across from a house no way leads to,
        // stepping round the water to and fro; moving, they never counted as stuck)
        var next = m.hop.Count > 0 ? m.hop[0] : aim; float dn = (m.pos - next).magnitude;
        if ((next - m.stuckAim).sqrMagnitude > 0.01f || dn < m.stuckBest - 0.3f || dn < 0.5f) { m.stuckAim = next; m.stuckBest = dn; m.stuckT = 0; return true; }
        m.stuckT += step / Mathf.Max(0.01f, monsterSpeed);
        if (m.stuckT > 3f) { m.stuckT = 0; m.stuckBest = float.MaxValue; m.hop.Clear(); return false; }
        return true;
    }
    // how far a point is from the castle's walls (0 inside)
    float CastleGap(Vector2 p)
    {
        float best = float.MaxValue;
        foreach (var c in castleRects) { float dx = Mathf.Max(0, Mathf.Max(c.x - p.x, p.x - c.z)), dy = Mathf.Max(0, Mathf.Max(c.y - p.y, p.y - c.w)); best = Mathf.Min(best, Mathf.Max(dx, dy)); }
        return best;
    }
    void MoveMonster(Monster m, Vector2 aim, float step)
    {
        var d = aim - m.pos; float l = d.magnitude;
        if (l < 0.01f) return;
        var to = l <= step ? aim : m.pos + d / l * step;
        if (wetMap != null && (WetOnly(to) || WetCrossed(m.pos, to))) { to = Around(m.pos, d / l, Mathf.Min(step, l)); if (to == m.pos) return; }   // never into the water: round it if it can
        if (OnCastleWall(to) && !OnCastleWall(m.pos)) { to = Around(m.pos, d / l, Mathf.Min(step, l)); if (to == m.pos || OnCastleWall(to)) return; }   // nor onto the castle's ground while it stands
        if (m.band != null && m.band.target != null && m.band.target.kind != DotMapVillage.Kind.Castle && !CastleFallen())
        { float dn = CastleGap(to); if (dn < 30f && dn < CastleGap(m.pos)) return; }   // never toward the castle (user choice: not near it unless it is the target)
        m.pos = to; if (Mathf.Abs(d.x) > 0.01f) m.left = d.x < 0; m.anim += step / 2f;
    }

    // how far round a place its people see the monsters coming (its reach + 40 px; the castle's last stand + castleSight)
    float FightReach(DotMapVillage t) { return Mathf.Max(20f, t.radius + (t.kind == DotMapVillage.Kind.Castle ? castleSight : 40f)); }
    // a place's fighters keep to it (they ran after a monster 140 px out into the woods, and the castle's after those on their
    // way all over the map, and walked home from there for an hour or two in the small hours): they go only for monsters
    // within its reach, or one right on them; the castle's last stand meets them on their way within its watch's sight
    bool InFightReach(Band b, Walker w, Monster m)
    {
        if ((m.pos - w.pos).sqrMagnitude < 9f) return true;
        float r = FightReach(b.target); return (m.pos - b.target.centre).sqrMagnitude < r * r;
    }
    // the first of the band is there: the village's fighters come out, the others run home and hide (once per village)
    void BeginFight(Band b)
    {
        b.phase = RaidPhase.Fight; b.clock = 0;
        int v = VillageNumberOf(b.target);
        foreach (var o in bands) if (o != b && o.target == b.target && o.phase == RaidPhase.Fight) return;   // already alerted by another band
        int fighters = 0;
        // those who do not fight leave for a shelter the moment the monsters are seen (user choice), each at its own moment:
        // the shelters ranked once by their way from the village, each taking so many
        var evac = new List<(float len, Vector2 door, int cap)>(); int[] evacLoad = null;
        if (b.target.kind != DotMapVillage.Kind.Castle)
        {
            // (only a shelter within evacHours' walk: one went for an inn 1.5 h away and was still on the road in the small hours)
            foreach (var rf in Refuges(b.target)) { float len = RouteLen(b.target.centre, rf.door); if (TripHours(len) <= evacHours) evac.Add((len, rf.door, rf.cap)); }
            evac.Sort((x, y) => x.len.CompareTo(y.len));
            evacLoad = new int[evac.Count]; for (int k = 0; k < evac.Count; k++) evacLoad[k] = ShelterLoad(evac[k].door);
        }
        foreach (var w in walkers)
        {
            if (!LivesIn(w, b.target)) continue;
            bool lastStand = b.target.kind == DotMapVillage.Kind.Castle;   // the castle, the last place left: everyone there fights (user choice)
            bool near = lastStand || (w.pos - b.target.centre).sqrMagnitude < 200f * 200f || w.state == State.Inside;
            if (!near || (w.lodging && !lastStand)) continue;
            if (!w.inMine && NoRoad(w.home)) continue;   // (a house no road reaches over land: they stay in; out of its door they stood in the water)
            if ((lastStand || IsFighter(w)) && (!w.inMine || lastStand))
            {
                HideTool(w); w.fighting = true; w.hp = startHp; w.atk = Random.value; w.onBreak = false; w.lodging = false;
                w.fleeing = false; w.lane = 0;   // (one running from a monster before: it stayed "fleeing" through the fight and the walk home, 3 h and more)
                // not all at once (user choice): each comes out at its own moment (real seconds) - out of the house after 0.5-4 s, out of the
                // mine (the castle's last stand: the miners come too, user choice) after 0.3-2 s, one already out after 0-1 s
                if (w.inMine) { w.inMine = false; w.pos = w.work; w.go.SetActive(true); w.outIn = Random.Range(0.3f, 2f) * Pace(); }
                else if (w.state == State.Inside) { w.pos = doors[w.home]; w.visit = -1; w.outIn = Random.Range(0.5f, 4f) * Pace(); }   // (stays in till then)
                else w.outIn = Random.Range(0f, 1f) * Pace();   // (real seconds: a fast clock doesn't rush them out together)
                w.state = State.Fighting; fighters++;
            }
            else if (!lastStand && !IsFighter(w))
            {
                int pick = -1; if (evacLoad != null) for (int k = 0; k < evac.Count; k++) if (evacLoad[k] < evac[k].cap) { pick = k; break; }
                if (pick >= 0 && w.home < doorsAtInit)
                {
                    // off to the shelter for the night (a night's lodging there: home in the morning if the village holds)
                    evacLoad[pick]++; w.evacTo = RefugeDoor(evac[pick].door); w.onBreak = false; w.repairing = false; HideTool(w);
                    float wait = Random.Range(0.3f, 6f) * Pace();   // (each at its own moment, real seconds; one indoors stays in till then)
                    if (w.state == State.Inside) { w.timer = wait; if (w.inMine) { w.inMine = false; } }
                    else { w.state = State.Standing; w.timer = wait * 0.4f; }
                }
                else
                {
                    w.hiding = true;   // (nowhere with room to go: home, and stay in)
                    if (w.state != State.Inside) { HideTool(w); w.state = State.Standing; w.timer = Random.Range(0.3f, 3f) * Pace(); }   // (a moment to take it in, each its own; then Decide sends them home)
                }
            }
        }
        if (fighters == 0) Defeat(b);   // nobody to fight for it: the village falls as the band arrives
    }

    void FightTick(Band b, List<Monster> band, float dt, List<Monster> foesOfPeople = null)
    {
        var people = foesOfPeople ?? band;   // (whom the fighters go for: the last stand also those still on their way)
        // several bands at one place (each ruin raids on its own, so two or more can come the same night; at the castle's
        // last stand every one left): its fighters move and strike once a tick, against all of them, not once per band
        // (they stepped and struck once for each band, and each band's tick sought foes for all of them: 9 bands at the
        // castle took 100-140 ms a tick on a 2x map)
        bool lead = fightTargets.Add(b.target), several = false;
        foreach (var o in bands) if (o != b && o.target == b.target && o.phase == RaidPhase.Fight) several = true;
        if (several)
        {
            bool castle = b.target.kind == DotMapVillage.Kind.Castle;
            people = peopleTmp; people.Clear();
            foreach (var o in bands)
                if (o.target == b.target && o.phase == RaidPhase.Fight)
                    foreach (var m in o.members) if (m.state == MState.Raid && !m.linger && m.delay <= 0 && (castle ? m.go.activeSelf : m.arrived)) people.Add(m);
        }
        var fighters = fightersTmp; fighters.Clear(); foreach (var w in walkers) if (w.fighting && LivesIn(w, b.target)) fighters.Add(w);
        var killed = killedTmp; killed.Clear();
        float sp = speed * 1.3f * dt, msp = monsterSpeed * 1.3f * dt;
        // the people: the monster that took them, else the nearest; a blow a second when close
        if (lead) foreach (var w in fighters)
        {
            if (w.outIn > 0)   // not out yet (or still taking it in)
            {
                w.outIn -= dt;
                if (w.outIn > 0) { if (w.go.activeSelf) Place(w, w.pos, false, 0); continue; }
                if (!w.go.activeSelf) { w.pos = doors[w.home]; w.go.SetActive(true); }   // out of its door now
            }
            Monster foe = null; float best = float.MaxValue;
            foreach (var m in people) if (m.state == MState.Raid && !m.linger && m.foe == w && InFightReach(b, w, m)) { foe = m; break; }
            // else a monster nobody fights yet (they spread over the band instead of all on one), else the nearest
            if (foe == null) foe = NearestDryFoe(b, w, people, true);
            if (foe == null) foe = NearestDryFoe(b, w, people, false);   // (across dry ground only: never stuck at the water)
            if (foe == null) foreach (var m in band) { if (m.state != MState.Raid || m.linger || !InFightReach(b, w, m)) continue; float d = (m.pos - w.pos).sqrMagnitude; if (d < best) { best = d; foe = m; } }
            if (foe == null) { Place(w, w.pos, false, 0); continue; }
            var d2 = foe.pos - w.pos; float l = d2.magnitude;
            if (l > 2f)
            {
                // on the way to its monster, a little apart from the other fighters (user choice: not in one heap)
                Vector2 side = Vector2.zero; foreach (var o in fighters) if (o != w && (o.pos - w.pos).sqrMagnitude < 9f) side += (w.pos - o.pos);
                var dir = d2 / l; if (side != Vector2.zero) dir = (dir + side.normalized * 0.6f).normalized;
                var to = w.pos + dir * Mathf.Min(sp, l - 1.5f); if (wet(to)) to = Around(w.pos, dir, Mathf.Min(sp, l - 1.5f)); w.pos = to; if (Mathf.Abs(d2.x) > 0.01f) w.left = d2.x < 0; w.anim += sp; Place(w, w.pos, true, 0); continue;
            }
            w.atk -= dt; Place(w, w.pos, false, 0);
            if (w.atk > 0) continue;
            w.atk = 1f;
            if (Random.value < fighterHit) { foe.hp--; Flash(foe.pos); if (foe.hp <= 0) MonsterDies(foe); }
        }
        // the monsters, one on one (user choice): each takes the nearest fighter within 40 px no other monster has taken,
        // keeping its own foe while that one lives; the others set the buildings on fire
        var taken = takenTmp; taken.Clear();
        foreach (var o in bands) foreach (var m in o.members) if (m.state == MState.Raid && m.foe != null && m.foe.fighting && (m.foe.pos - m.pos).sqrMagnitude < 40f * 40f && taken.Add(m.foe)) { } else if (o == b) m.foe = null;
        foreach (var m in band)
        {
            if (m.state != MState.Raid || m.linger) continue;
            Walker foe = m.foe; float best = 40f * 40f;
            if (foe == null)
            {
                foreach (var w in fighters) { if (killed.Contains(w) || taken.Contains(w) || w.outIn > 0 || !DryLineM(m.pos, w.pos)) continue; float d = (w.pos - m.pos).sqrMagnitude; if (d < best) { best = d; foe = w; } }
                if (foe != null) { taken.Add(foe); m.foe = foe; }
            }
            if (foe != null && !killed.Contains(foe))
            {
                var d2 = foe.pos - m.pos;
                if (d2.magnitude > 2f) { MoveMonster(m, foe.pos, msp); PlaceMonster(m, true); continue; }
                m.timer -= dt; PlaceMonster(m, false); if (m.timer > 0) continue;
                m.timer = 1f;
                if (Random.value < monsterHit) { foe.hp--; Flash(foe.pos); if (foe.hp <= 0 && !killed.Contains(foe)) killed.Add(foe); }
                continue;
            }
            // the fight spread over the village (user choice): each first makes for a place of its own in it
            if (!m.atSpot)
            {
                if (!m.hasSpot) { m.spot = SpotFor(b, m); m.hasSpot = true; }
                if (!MoveTo(m, m.spot, msp, b) || (m.pos - m.spot).sqrMagnitude < 2.25f) m.atSpot = true;   // (there, or no way there: it starts where it is)
                PlaceMonster(m, true); continue;
            }
            if (m.bld == null || Damaged(m.bld)) m.bld = NextBuilding(b.target, m.pos, m);
            if (m.bld == null) { if (b.target.ruined) StartLinger(m); else PlaceMonster(m, false); continue; }   // (all on fire, or out of its reach: the village taken, it lingers)
            var door = BurnSpot(m.bld);   // (dry ground by it: a boathouse's door is out on its jetty)
            if ((door - m.pos).sqrMagnitude > 9f)   // (within 3 px: another nearby can't push it off its door for good)
            {
                if (!MoveTo(m, door, msp, b)) { m.noReach.Add(m.bld); m.bld = null; }   // (no way to it over land: another one)
                m.burn = 0; PlaceMonster(m, true); continue;
            }
            m.burn += dt; PlaceMonster(m, false);
            if (m.burn >= 4f) { SetFire(m.bld); m.bld = null; m.burn = 0; }
        }
        foreach (var w in killed) Kill(w);
        if (lead) Spread(fighters, several ? people : band);
        int alive = 0; foreach (var w in walkers) if (w.fighting && LivesIn(w, b.target)) alive++;
        if (alive == 0) Defeat(b);
        // nothing left either side can reach (the last buildings and their fighters over the water from every monster):
        // the fight is over, the village held; the monsters linger till sunrise (it stood all night before)
        else if (!b.target.ruined && b.phase == RaidPhase.Fight && Stalemate(b, fighters)) EndBand(b);
        // the village taken (user choice): they burn every building of it; once none is left unburnt, the band lingers
        if (b.target.ruined && bands.Contains(b) && b.phase == RaidPhase.Fight)
        {
            bool busy = false; foreach (var m in b.members) if (m.state == MState.Raid && !m.linger && m.arrived && m.delay <= 0) busy = true;
            if (!busy) EndBand(b);   // (each lingers once nothing it can reach is left unburnt)
        }
        // the people won (user choice: only once one side is wholly beaten): every monster of the band is dead, those still on
        // their way or not yet out of their ruin too (they come on and are fought); the village goes home. (Won when the ones
        // that came were dead, those on their way flickered out and came out of their ruin again the same night: a "teleport")
        if (!b.target.ruined && bands.Contains(b) && b.phase == RaidPhase.Fight && alive > 0)
        {
            bool any = !b.anyFell; foreach (var m in b.members) if (m.state == MState.Raid && !m.linger) any = true;
            if (!any) EndBand(b);
        }
    }
    // the nearest monster across dry ground (free only: one nobody fights yet), as a scan for the smallest distance with a
    // dry line would find it (ties: the earlier in the list), testing the lines nearest first and stopping at the first dry
    readonly List<KeyValuePair<float, int>> foeCand = new List<KeyValuePair<float, int>>();
    Monster NearestDryFoe(Band b, Walker w, List<Monster> people, bool freeOnly)
    {
        foeCand.Clear();
        for (int i = 0; i < people.Count; i++)
        {
            var m = people[i]; if (m.state != MState.Raid || m.linger || (freeOnly && m.foe != null) || !InFightReach(b, w, m)) continue;
            foeCand.Add(new KeyValuePair<float, int>((m.pos - w.pos).sqrMagnitude, i));
        }
        foeCand.Sort((x, y) => x.Key != y.Key ? x.Key.CompareTo(y.Key) : x.Value.CompareTo(y.Value));
        foreach (var c in foeCand) if (DryLine(w.pos, people[c.Value].pos)) return people[c.Value];
        return null;
    }
    // every monster of the band there and idle (no foe, no building it can reach), none still to come, and no fighter out
    // with a straight dry way to one of them
    bool Stalemate(Band b, List<Walker> fighters)
    {
        int there = 0;
        foreach (var m in b.members)
        {
            if (m.state != MState.Raid || m.linger) continue;
            if (!m.arrived || m.delay > 0 || !m.atSpot || m.foe != null || m.bld != null) return false;
            there++;
        }
        if (there == 0) return false;
        foreach (var w in fighters)
        {
            if (w.outIn > 0) return false;   // (still coming out)
            foreach (var m in b.members) if (m.state == MState.Raid && !m.linger && InFightReach(b, w, m) && DryLine(w.pos, m.pos)) return false;   // (one out of the village's reach: its fighters don't go)
        }
        return true;
    }
    // (the per-tick lists, kept and reused: no garbage for the collector to sweep every frame of a raid)
    readonly List<Band> bandsTick = new List<Band>(); readonly List<Monster> arrivedTmp = new List<Monster>();
    readonly List<Walker> fightersTmp = new List<Walker>(), killedTmp = new List<Walker>(); readonly HashSet<Walker> takenTmp = new HashSet<Walker>();
    readonly List<Monster> peopleTmp = new List<Monster>(); readonly HashSet<DotMapVillage> fightTargets = new HashSet<DotMapVillage>();
    readonly List<Vector2> spreadPos = new List<Vector2>(); readonly List<object> spreadWho = new List<object>();
    // the fight spreads out (user choice: not one heap): anyone closer than 3 px to someone who is not its foe steps
    // half a pixel away from them, never into the water
    void Spread(List<Walker> fighters, List<Monster> band)
    {
        var pos = spreadPos; pos.Clear(); var who = spreadWho; who.Clear();
        foreach (var w in fighters) if (w.fighting && w.outIn <= 0) { pos.Add(w.pos); who.Add(w); }
        foreach (var m in band) if (m.state == MState.Raid && !m.linger && m.arrived) { pos.Add(m.pos); who.Add(m); }   // (one still on its way keeps to its way: pushed 1-2 px off a long straight leg along a shore, the rest of the leg ran over the water)
        for (int i = 0; i < pos.Count; i++)
        {
            Vector2 push = Vector2.zero;
            for (int j = 0; j < pos.Count; j++)
            {
                if (i == j) continue;
                var a = who[i] as Monster; var bw = who[j] as Walker; var am = who[j] as Monster; var aw = who[i] as Walker;
                if ((a != null && bw != null && a.foe == bw) || (am != null && aw != null && am.foe == aw)) continue;   // a duel stays close
                var d = pos[i] - pos[j]; float l = d.magnitude;
                if (l < 3f) push += l > 0.01f ? d / l : new Vector2(i < j ? 1 : -1, 0);
            }
            if (push == Vector2.zero) continue;
            var to = pos[i] + push.normalized * 0.5f;
            if (wet(to)) continue;
            if (who[i] is Monster mm && mm.band != null && mm.band.target != null && mm.band.target.kind != DotMapVillage.Kind.Castle && !CastleFallen() && CastleGap(to) < 30f && CastleGap(to) < CastleGap(mm.pos)) continue;   // (nor pushed toward the castle)
            if (who[i] is Walker w2) w2.pos = to; else ((Monster)who[i]).pos = to;
        }
    }

    // a monster's own place in the village: the band shares the ring round its middle out evenly (each its own angle,
    // a little jitter, half to nine tenths of the way out), on dry ground, never toward the castle unless it is the target
    Vector2 SpotFor(Band b, Monster m)
    {
        var v = b.target; int n = Mathf.Max(1, b.members.Count), i = Mathf.Max(0, b.members.IndexOf(m));
        float baseA = (Mathf.Abs(v.centre.x * 0.37f + v.centre.y * 0.11f)) % 6.283f;   // (the same start for the whole band)
        for (int k = 0; k < 12; k++)
        {
            float a = baseA + i * 6.283f / n + Random.Range(-0.35f, 0.35f);
            float r = Mathf.Max(8f, v.radius * Random.Range(0.5f, 0.9f));
            var q = new Vector2(Mathf.Round(v.centre.x + Mathf.Cos(a) * r), Mathf.Round(v.centre.y + Mathf.Sin(a) * r));
            if (wet(q) && (wetMap == null || WetOnly(q))) continue;
            if (OnCastleWall(q)) continue;   // (the castle's last stand: round it, not on its walls)
            if (v.kind != DotMapVillage.Kind.Castle && !CastleFallen() && CastleGap(q) < 30f) continue;
            return q;
        }
        return m.pos;
    }
    // the nearest building not yet alight that no other monster is making for (user: they bunched up at one house,
    // pushing each other off its door); only when every one left is taken, a taken one
    DotMapObject NextBuilding(DotMapVillage v, Vector2 from, Monster who = null)
    {
        var b0 = NextBuilding(v, from, who, true);
        return b0 != null ? b0 : NextBuilding(v, from, who, false);
    }
    bool Claimed(DotMapObject b, Monster who)
    {
        foreach (var o in bands) foreach (var m in o.members) if (m != who && m.state == MState.Raid && !m.linger && m.bld == b) return true;
        return false;
    }
    DotMapObject NextBuilding(DotMapVillage v, Vector2 from, Monster who, bool unclaimed)
    {
        DotMapObject best = null; float bd = float.MaxValue;
        foreach (var b in v.buildings) { if (b == null || Damaged(b) || b.group == "mine" || (who != null && who.noReach.Contains(b)) || (unclaimed && who != null && Claimed(b, who))) continue; float d = (b.foot - from).sqrMagnitude; if (d < bd) { bd = d; best = b; } }
        return best;
    }

    void Kill(Walker w)
    {
        if (!walkers.Contains(w)) return;   // (dead already)
        w.fighting = false; w.hp = 0; ReleaseJob(w);
        foreach (var o in bands) foreach (var m in o.members) if (m.foe == w) m.foe = null;
        int own = w.origHome >= 0 ? w.origHome : w.home;   // (a refugee: its own house, not the shelter)
        deadList.Add(new Dead { name = w.personName, door = own, village = VillageOf(own), pattern = (int)w.pattern });
        EnsureDoorArrays(); if (own < doorsAtInit) { closed[own] = true; MarkDeadHouse(own); } lost++;
        Flash(w.pos);
        Free(w); walkers.Remove(w);
    }
    // a monster that dies is gone for good (user choice): its ruin has one fewer; the base ruin's (the generator's own
    // ruin) rise again the next day in their ruin (user choice)
    void MonsterDies(Monster m)
    {
        m.state = MState.Dead; m.foe = null; m.bld = null; m.linger = false; m.go.SetActive(false); m.sr.enabled = true; ShowGlow(m, true);
        Flash(m.pos); if (!IsBaseMonster(m)) deadMonsters.Add(m);
        if (m.band != null) m.band.anyFell = true;
    }
    readonly List<Monster> deadMonsters = new List<Monster>();
    // after each tick: the dead monsters leave every list (and their objects go)
    void BuryMonsters()
    {
        if (deadMonsters.Count == 0) return;
        foreach (var m in deadMonsters) { monsterList.Remove(m); foreach (var o in bands) o.members.Remove(m); if (m.go != null) Destroy(m.go); }
        deadMonsters.Clear();
    }

    // the fighters of a fight that is over set off home a few a tick, at a run (user choice: after the castle's last stand a
    // hundred walked home 40 min in the small hours), over land where the road way is much longer (round a lake or the
    // ruins); all in one tick took 75-85 ms on a 2x map with 135-170 out (the routes)
    readonly List<Walker> homeQ = new List<Walker>(); float homeQReach; readonly List<Vector2> homeQPath = new List<Vector2>();
    void HomeQTick(float dt)
    {
        if (homeQ.Count == 0) { homeQReach = 0; return; }
        int n = 0, fields = 0, i = 0, most = Mathf.Clamp(Mathf.CeilToInt(12f * dt / 0.2f), 12, 40);   // (a fast clock: more a tick, or the last stood a quarter of an hour)
        for (; i < homeQ.Count && n < most; i++)
        {
            var w = homeQ[i];
            if (w.fighting || w.state != State.Standing || w.go == null || !w.go.activeSelf || !walkers.Contains(w)) continue;   // (it moved on meanwhile, or died)
            n++;
            var door = doors[w.home]; var from = w.pos;
            Walk(w, Goal.Home, door); w.hurrying = true;
            float road = 0; for (int k = 1; k < w.route.Count; k++) road += Vector2.Distance(w.route[k - 1], w.route[k]);
            if (w.state == State.Walking && road > 1.5f * Vector2.Distance(from, door) + 30f)
            {
                if ((!hfOk || (hfTo - door).sqrMagnitude > 0.01f) && fields < 1) { HomeField(door, Mathf.Min(homeQReach, 250f)); fields++; }   // (one new field a tick)
                if (hfOk && (hfTo - door).sqrMagnitude <= 0.01f && FieldPath(from, homeQPath, out float land) && land < road * 0.8f)
                {
                    w.route.Clear(); w.bridge.Clear(); w.route.Add(from);
                    foreach (var q in homeQPath) Add(w, q, 0);
                    Begin(w);
                }
            }
        }
        homeQ.RemoveRange(0, i);
    }
    // the night is over, or one side is gone: the band goes home, each the way it came; the people come out of hiding
    void EndBand(Band b)
    {
        if (b.phase == RaidPhase.Retreat) return;
        bool otherThere = false; foreach (var o in bands) if (o != b && o.target == b.target && o.phase == RaidPhase.Fight) otherThere = true;
        if (!otherThere && b.target != null)
        {
            int vn = VillageNumberOf(b.target);
            hfOk = false;   // (the land field afresh: the dangers have changed)
            foreach (var w in walkers) if (w.fighting && w.go.activeSelf) homeQReach = Mathf.Max(homeQReach, Vector2.Distance(w.pos, doors[w.home]));
            foreach (var w in walkers)
            {
                if (!LivesIn(w, b.target) && !w.fighting) continue;
                if (w.fighting)   // (the fight over: home first; one that never came out stays in)
                {
                    w.fighting = false; w.timer = 0; w.onBreak = false; w.sitting = false; if (IsWorker(w.pattern) && !w.wasNight) w.doneToday = true;   // (the fight ends a late worker's day: one on a break went home from it and out to work again; once its own night has come the day is over anyway, and the flag would keep it home tomorrow)
                    if (!w.go.activeSelf) { w.outIn = 0; GoIn(w, Random.Range(10f, 30f)); }
                    else { w.outIn = 0; w.state = State.Standing; w.timer = 20f; w.hurrying = true; Place(w, w.pos, false, 0); homeQ.Add(w); }   // (home a few a tick: HomeQTick)
                }
                w.hiding = false; w.evacTo = -1;   // (one not yet gone for the shelter stays home: it is over)
            }
            // the mending can start: survivors their own stained houses, repairers the rest (daylight hours: a day has about 13)
            foreach (var dmg in damages) if (dmg.repairLeft <= 0 && dmg.house != null) dmg.repairLeft = dmg.repairTotal = RepairHours(dmg);
        }
        b.phase = RaidPhase.Retreat;
        foreach (var m in b.members) if (m.state == MState.Raid && !m.linger) StartLinger(m);
        if (b.target != null && b.target.kind == DotMapVillage.Kind.Castle && !b.target.ruined && !otherThere)
            foreach (var d in new List<Damage>(damages)) if (d.house != null && b.target.buildings.Contains(d.house)) Mended(d);   // (the castle held: as it was again, user choice)
    }

    // all its fighters dead: the village falls. Its ruin spreads from the next morning, its dead rise as monsters then
    void Defeat(Band b)
    {
        var v = b.target; if (v == null) { EndBand(b); return; }
        if (v.ruined) return;   // (already fallen: the band burns on)
        int vn = VillageNumberOf(v);
        v.ruined = true;
        if (v.kind != DotMapVillage.Kind.Castle) fellTonight = true;
        foreach (var o in v.buildings) if (o != null && o.kind == "building" && o.group != "mine") { o.group = "ruin"; SetMended(o, false); }
        var r = Ruins(); if (r != null) r.Fall(v);
        // every building of it waits for a repairer now (its stain, if it has one, stays till then)
        foreach (var o in v.buildings)
        {
            if (o == null || o.kind != "building" || GroupOf0(o) == "mine") continue;
            var dmg = DamageOf(o); if (dmg == null) { dmg = new Damage { house = o }; damages.Add(dmg); }
            dmg.ruin = true; dmg.place = v; dmg.repairLeft = dmg.repairTotal = RepairHours(dmg);
        }
        // the land around it is a ruin now: the people keep away
        ruinAreas.Add(new Vector3(v.centre.x, v.centre.y, Mathf.Max(25f, v.radius + 15f))); standDirty = true;
        ClearPaths();
        // its survivors move: to the castle, an old manor or an inn, whichever is nearest along the roads
        var refuges = Refuges(v);
        // the shelters by their way from the village (worked out once, not per person: no frame drop as a village falls),
        // nearest first; each takes so many (an inn, an old manor; the castle everyone)
        var byWay = new List<(float len, Vector2 door, int cap)>();
        foreach (var rf in refuges) byWay.Add((RouteLen(v.centre, rf.door), rf.door, rf.cap));
        byWay.Sort((x, y) => x.len.CompareTo(y.len));
        var load = new int[byWay.Count]; for (int k = 0; k < byWay.Count; k++) load[k] = ShelterLoad(byWay[k].door);
        foreach (var w in new List<Walker>(walkers))
        {
            if (!LivesIn(w, v)) continue;   // (its people, and those who had sheltered there)
            // already at (or on the way to, or about to leave for) a shelter for the night: that one is its home now
            Vector2? gone = w.evacTo >= 0 ? doors[w.evacTo] : w.lodging ? w.pos : (w.goal == Goal.Inn && w.state == State.Walking && w.route.Count > 0 ? w.route[w.route.Count - 1] : (Vector2?)null);
            int pick = -1;
            if (gone.HasValue) for (int k = 0; k < byWay.Count; k++) if ((byWay[k].door - gone.Value).sqrMagnitude < 9f) { pick = k; break; }
            if (pick >= 0)
            {
                if (w.origHome < 0 && w.home < doorsAtInit) w.origHome = w.home;
                if (w.home < doorsAtInit) closed[w.home] = true;   // (a shelter's door is nobody's house: never closed)
                ReleaseJob(w);
                w.home = RefugeDoor(byWay[pick].door); w.evacTo = -1; w.hiding = false; w.stayIn = Random.value < shelterStay;
                if (w.lodging) { w.lodging = false; }   // (inside there: it lives there now)
                else if (w.state != State.Walking) { w.goal = Goal.Home; if (w.state != State.Inside) w.state = State.Standing; }
                else w.goal = Goal.Home;   // (on its way there: home it is)
                continue;
            }
            w.evacTo = -1;
            for (int k = 0; k < byWay.Count; k++) if (load[k] < byWay[k].cap) { pick = k; break; }
            if (pick < 0) continue;   // (nowhere left to go, or every shelter full: stays on in its house)
            load[pick]++;
            if (w.origHome < 0 && w.home < doorsAtInit) w.origHome = w.home;   // (its own house, for the day the village comes back)
            if (w.home < doorsAtInit) closed[w.home] = true;
            int door = RefugeDoor(byWay[pick].door);
            ReleaseJob(w);
            w.home = door; w.fighting = false; w.hiding = false; w.lodging = false; w.inMine = false; w.stayIn = Random.value < shelterStay;
            // each sets off at its own moment (user choice: not all at once; real seconds): one indoors stays in till then
            float wait = Random.Range(0.5f, 8f) * Pace();
            w.goal = Goal.Home; w.visit = -1;
            if (w.state == State.Inside) w.timer = wait;
            else { w.state = State.Standing; w.timer = wait * 0.4f; }
        }
        // anyone else at work inside one of its buildings (a commuter from elsewhere) comes out and goes home
        foreach (var w in walkers)
        {
            if (w.inMine && InRuin(w.work))
            {
                w.inMine = false; w.onBreak = false; w.go.SetActive(true); w.pos = w.work; w.state = State.Standing; w.timer = 0;
                GoHomeOrInn(w);
            }
            else if (w.state == State.Working && !w.repairing && InRuin(w.pos)) { HideTool(w); w.state = State.Standing; w.timer = 0; GoHomeOrInn(w); }   // (a merchant, a fisher, a woodcutter at work there)
            // a guest from elsewhere for the night at one of its inns, or on the way there: off home or to another inn
            else if (w.lodging && !w.fighting && InRuin(w.pos)) { w.lodging = false; w.visit = -1; w.go.SetActive(true); w.state = State.Standing; w.timer = 0; GoHomeOrInn(w); }
            else if (w.goal == Goal.Inn && w.state == State.Walking && !w.fighting && w.route.Count > 0 && InRuin(w.route[w.route.Count - 1])) GoHomeOrInn(w);
            else if (w.evacTo >= 0 && w.evacTo < doors.Count && InRuin(doors[w.evacTo])) { w.evacTo = -1; w.hiding = true; }   // (about to leave another village raided tonight for a shelter here: home, and stay in)
        }
        // the band does not leave yet (user choice): it sets the rest of the village on fire, then goes (FightTick)
    }
    // the next dusk: the dead of the villages that fell rise as monsters in their ruins (user choice)
    void RiseFallenDead()
    {
        var r = Ruins(); if (r == null || !deadList.Exists(d => !d.risen)) return;
        foreach (var p in Places())
        {
            if (!p.ruined) continue;
            int vn = VillageNumberOf(p); if (!r.IsFallen(vn) || r.HoursSince(vn) < 6f) continue;   // (not the night it fell)
            var area = new Vector3(p.centre.x, p.centre.y, Mathf.Max(25f, p.radius + 15f));
            foreach (var d in deadList) if (d.village == vn && !d.risen && d.door >= 0 && d.door < doors.Count) { SpawnMonster(AwayFromCastle(doors[d.door], area), area); d.risen = true; }
        }
    }
    // a risen monster whose house stood by the castle's walls dwells a little further off (never within 30 px while the castle stands)
    Vector2 AwayFromCastle(Vector2 p, Vector3 area)
    {
        if (CastleFallen() || CastleGap(p) >= 30f) return p;
        Vector2 best = p; float bestGap = CastleGap(p);
        for (int rr = 4; rr <= 60; rr += 4) for (int k = 0; k < 16; k++)
        {
            var q = p + new Vector2(Mathf.Round(Mathf.Cos(k * 0.3927f) * rr), Mathf.Round(Mathf.Sin(k * 0.3927f) * rr));
            if (wet(q) || (q - new Vector2(area.x, area.y)).sqrMagnitude > area.z * area.z * 1.5f) continue;
            float g = CastleGap(q); if (g > bestGap) { bestGap = g; best = q; if (g >= 30f) return best; }
        }
        return best;
    }
    readonly Dictionary<long, int> refugeDoors = new Dictionary<long, int>();
    int RefugeDoor(Vector2 p)
    {
        long key = Mathf.RoundToInt(p.x) * 100000L + Mathf.RoundToInt(p.y);
        if (refugeDoors.TryGetValue(key, out int d)) return d;
        d = AddDoor(p, -3); refugeDoors[key] = d; return d;   // (village -3: a shelter, nobody's own)
    }
    // the castle (by its gate), the old manors, the inns of villages still standing
    List<(Vector2 door, int cap)> Refuges(DotMapVillage fallenOne)
    {
        var l = new List<(Vector2, int)>();
        foreach (var p in Places())
        {
            if (p == fallenOne || !Standing(p)) continue;
            if (p.kind == DotMapVillage.Kind.Castle) { foreach (var b in p.buildings) if (b != null && b.spriteName != null && b.spriteName.StartsWith("buildings/castle_front", System.StringComparison.Ordinal)) l.Add((b.foot + new Vector2(0, -3), ShelterCap(p, b))); continue; }
            foreach (var b in p.buildings)
            {
                if (b == null || b.group != "special") continue;
                string k = DotMapVillage.BuildingKind(b);
                if (k == "INN" || (k == "MANOR" && b.spriteName != null && b.spriteName.Contains("central_keep"))) l.Add((b.foot + new Vector2(0, -1), ShelterCap(p, b)));
            }
        }
        return l;
    }

    // ---- fire and stains ----
    // a building to mend: a fire's stain, or (ruin) a fallen village's building; repairLeft 0: not before the raid is over
    class Damage { public DotMapObject house; public GameObject stain, fire; public float repairLeft, repairTotal; public bool ruin; public Walker worker; public MaterialPropertyBlock block; public DotMapVillage place; }   // place: a fallen village's building's village
    readonly List<Damage> damages = new List<Damage>();
    Material stainMat, fireGlowMat, flameGlowMat; Sprite[] flameFrames; Sprite flameGlowShape;
    bool Damaged(DotMapObject b) { foreach (var d in damages) if (d.house == b && d.fire != null) return true; return false; }
    /// <summary>The building is on fire now (DotMapLights keeps its windows lit, in the fire's colour).</summary>
    public bool IsBurning(DotMapObject b) { return b != null && Damaged(b); }

    // The fire map (soft lights, a test; user: a burning house looks on fire inside): per map pixel, red = a burning
    // building's box (its windows and doors shine in the fire's colours, flickering), green = that box + BurnReach (its
    // window light on the ground takes the fire's colour and flickers), blue = the building's own flicker phase. Drawn
    // again whenever the set of fires changes; DotMap/Atmosphere reads it as _DM_Burn (_DM_BurnOn 0: no fire anywhere).
    const int BurnReach = 12;
    Texture2D burnTex; Color32[] burnPx; int burnSig = -1;
    void UpdateBurnMap()
    {
        int sig = 17, n = 0;
        foreach (var d in damages) if (d.fire != null && d.house != null) { sig = sig * 31 + d.house.order + 1; n++; }
        if (sig == burnSig) return;
        burnSig = sig;
        if (n == 0) { Shader.SetGlobalFloat("_DM_BurnOn", 0); return; }
        int W = atmosphere != null ? (int)atmosphere.mapSize.x : 0, H = atmosphere != null ? (int)atmosphere.mapSize.y : 0;
        if (W <= 0 || H <= 0) return;
        if (burnTex == null || burnTex.width != W || burnTex.height != H)
        {
            burnTex = new Texture2D(W, H, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "DotMap fire map", hideFlags = HideFlags.DontSave };
            made.Add(burnTex); burnPx = new Color32[W * H];
        }
        System.Array.Clear(burnPx, 0, burnPx.Length);
        foreach (var d in damages)
        {
            if (d.fire == null || d.house == null) continue;
            var p = transform.InverseTransformPoint(d.house.transform.position); var box = d.house.boxSize;
            int bx = Mathf.RoundToInt(p.x + W / 2f), by = Mathf.RoundToInt(H / 2f - p.y - box.y);   // the box's top-left map pixel (as DotMapLights.Box)
            byte ph = (byte)((d.house.order * 73) & 255);
            for (int y = Mathf.Max(0, by - BurnReach); y < Mathf.Min(H, by + box.y + BurnReach); y++)
                for (int x = Mathf.Max(0, bx - BurnReach); x < Mathf.Min(W, bx + box.x + BurnReach); x++)
                {
                    int k = (H - 1 - y) * W + x; bool inBox = x >= bx && x < bx + box.x && y >= by && y < by + box.y;   // (row 0 = the bottom, like the light map)
                    if (inBox) burnPx[k] = new Color32(255, 255, ph, 255);
                    else if (burnPx[k].g == 0) burnPx[k] = new Color32(0, 255, ph, 255);
                }
        }
        burnTex.SetPixels32(burnPx); burnTex.Apply(false);
        Shader.SetGlobalTexture("_DM_Burn", burnTex); Shader.SetGlobalFloat("_DM_BurnOn", 1);
    }
    Damage DamageOf(DotMapObject b) { foreach (var d in damages) if (d.house == b) return d; return null; }

    void SetFire(DotMapObject b)
    {
        var d = DamageOf(b);
        if (d == null) { d = new Damage { house = b }; damages.Add(d); }
        if (!d.ruin) d.repairLeft = 0;   // (mended after the raid; a fallen village's building keeps its count)
        AddStain(d, 1f);
        if (d.fire == null) d.fire = MakeFire(b);
    }
    void AddStain(Damage d, float amount)
    {
        var sr = d.house.GetComponent<SpriteRenderer>(); if (sr == null) return;
        if (d.stain == null)
        {
            if (stainMat == null && ShaderMat(ref stainMat, "DotMap/Stain") == null) return;
            var g = new GameObject("stain") { hideFlags = HideFlags.DontSave }; g.transform.SetParent(d.house.transform, false);
            g.transform.localPosition = new Vector3(0, 0, -2e-6f);   // just over the building
            var r = g.AddComponent<SpriteRenderer>(); r.sprite = sr.sprite; r.sharedMaterial = stainMat; r.sortingOrder = sr.sortingOrder;
            d.stain = g; d.block = new MaterialPropertyBlock();
        }
        d.block.SetFloat("_Amount", Mathf.Clamp01(amount)); d.block.SetFloat("_Seed", (d.house.order % 97) * 1.37f);
        d.stain.GetComponent<SpriteRenderer>().SetPropertyBlock(d.block);
    }
    GameObject MakeFire(DotMapObject b)
    {
        var sr = b.GetComponent<SpriteRenderer>(); if (sr == null) return null;
        if (flameFrames == null)
        {
            var cols = new[] { new Color32(255, 214, 92, 255), new Color32(235, 132, 48, 255), new Color32(176, 64, 38, 255) };
            flameFrames = new[] { PixelSprite(new[] { ".h.", "hbh", "bll", ".l." }, cols), PixelSprite(new[] { "h..", ".hb", "lbl", ".l." }, cols), PixelSprite(new[] { "..h", "bh.", "lbl", ".l." }, cols) };
        }
        var g = new GameObject("fire") { hideFlags = HideFlags.DontSave }; g.transform.SetParent(b.transform, false);
        g.transform.localPosition = new Vector3(0, 0, -3e-6f);
        var box = b.boxSize; int n = Mathf.Clamp(box.x / 6, 2, 5);
        for (int k = 0; k < n; k++)
        {
            var f = new GameObject("flame") { hideFlags = HideFlags.DontSave }; f.transform.SetParent(g.transform, false);
            f.transform.localPosition = new Vector3(Random.Range(1, Mathf.Max(2, box.x - 3)), Random.Range(box.y / 2, Mathf.Max(box.y / 2 + 1, box.y - 3)), 0);
            var r = f.AddComponent<SpriteRenderer>(); r.sprite = flameFrames[k % 3]; r.sortingOrder = sr.sortingOrder;
            // soft lights: the flame shines, a glow added round it (and over it), flickering (DamageTick)
            if (SoftLights && FlameGlowMat() != null)
            {
                var h = new GameObject("flame glow") { hideFlags = HideFlags.DontSave }; h.transform.SetParent(f.transform, false);
                h.transform.localPosition = new Vector3(0, 0, -1e-6f);   // over the flame
                var hr = h.AddComponent<SpriteRenderer>(); hr.sharedMaterial = flameGlowMat; hr.sprite = FlameGlowShape(); hr.sortingOrder = sr.sortingOrder;
            }
        }
        if (fireGlowMat == null && ShaderMat(ref fireGlowMat, "DotMap/Glow") != null) fireGlowMat.SetColor("_Warm", new Color(2.4f, 1.15f, 0.3f));   // (user choice: a bright fire)
        if (fireGlowMat != null)
        {
            // the fire lights its own walls and the ground round it: a pool the house's size in whole map pixels (a
            // stretched 9x5 pool had bands 1.6-2.2 px wide off the pixel grid), 4 px out at the sides, 3 below the foot,
            // drawn over the building and its stain, under the flames (behind the building, it only showed as a ring
            // round a dark house); objects in front still cover it
            int gw = box.x + 8, gh = box.y + 4;
            bool soft = SoftLights;   // soft lights (a test): the same middle, 1.6 x as wide and 1.8 x as tall, fading smoothly
            int sw = soft ? Mathf.RoundToInt(gw * 1.6f) : gw, sh = soft ? Mathf.RoundToInt(gh * 1.8f) : gh;
            var gl = new GameObject("fire light") { hideFlags = HideFlags.DontSave }; gl.transform.SetParent(g.transform, false);
            gl.transform.localPosition = new Vector3(-4 + (gw - sw) * 0.5f, -3 + (gh - sh) * 0.5f, 0.5e-6f);   // (fire at -3e-6, stain -2e-6: in between)
            var r = gl.AddComponent<SpriteRenderer>(); r.sharedMaterial = fireGlowMat; r.sprite = FireGlowShape(sw, sh, soft); r.sortingOrder = sr.sortingOrder;
        }
        return g;
    }
    // a stepped oval pool of w x h map pixels, the lantern's bands (GlowShape), one per size
    readonly Dictionary<int, Sprite> fireGlowShapes = new Dictionary<int, Sprite>();
    // the flames' own light: added on top (Blend One One), so it shows on the darkest night ground and brightens the flame
    Material FlameGlowMat()
    {
        if (flameGlowMat == null && ShaderMat(ref flameGlowMat, "DotMap/Glow") != null)
        {
            flameGlowMat.name = "DotMap flame glow"; flameGlowMat.SetColor("_Warm", new Color(0.55f, 0.26f, 0.05f));
            flameGlowMat.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.One); flameGlowMat.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.One);
        }
        return flameGlowMat;
    }
    // a smooth 13 x 13 disc centred on a 3 x 4 flame's middle (pivot), 4 texels a map pixel
    Sprite FlameGlowShape()
    {
        if (flameGlowShape != null) return flameGlowShape;
        const int S = 13, Q = 4; var tex = new Texture2D(S * Q, S * Q, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
        var px = new Color32[S * Q * S * Q];
        for (int y = 0; y < S * Q; y++) for (int x = 0; x < S * Q; x++)
        {
            float dx = (x + 0.5f) / (S * Q / 2f) - 1, dy = (y + 0.5f) / (S * Q / 2f) - 1, t = Mathf.Clamp01(1 - Mathf.Sqrt(dx * dx + dy * dy));
            px[y * S * Q + x] = new Color32((byte)Mathf.RoundToInt(t * t * 255), 0, 0, 255);   // brightest in the middle, a long faint tail
        }
        tex.SetPixels32(px); tex.Apply(false);
        flameGlowShape = Sprite.Create(tex, new Rect(0, 0, S * Q, S * Q), new Vector2((S / 2f - 1.5f) / S, (S / 2f - 2f) / S), Q, 0, SpriteMeshType.FullRect); flameGlowShape.hideFlags = HideFlags.DontSave;
        made.Add(tex); made.Add(flameGlowShape); return flameGlowShape;
    }
    // soft: a smooth pool (smoothstep of 1 - distance), read bilinearly, never cut by the alpha test (alpha 255 everywhere)
    Sprite FireGlowShape(int w, int h, bool soft = false)
    {
        int key = (w * 1000 + h) * 2 + (soft ? 1 : 0);
        if (fireGlowShapes.TryGetValue(key, out var s) && s != null) return s;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = soft ? FilterMode.Bilinear : FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
        var px = new Color32[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            float dx = (x + 0.5f - w / 2f) / (w / 2f), dy = (y + 0.5f - h / 2f) / (h / 2f), d = Mathf.Sqrt(dx * dx + dy * dy);
            if (soft) { float t = Mathf.Clamp01(1 - d); px[y * w + x] = new Color32((byte)Mathf.RoundToInt(t * t * (3 - 2 * t) * 255), 0, 0, 255); continue; }
            byte band = d < 0.45f ? (byte)255 : d < 0.75f ? (byte)150 : d < 1.0f ? (byte)75 : (byte)0;
            px[y * w + x] = new Color32(band, 0, 0, band > 0 ? (byte)255 : (byte)0);
        }
        tex.SetPixels32(px); tex.Apply(false);
        s = Sprite.Create(tex, new Rect(0, 0, w, h), Vector2.zero, 1f, 0, SpriteMeshType.FullRect); s.hideFlags = HideFlags.DontSave;
        made.Add(tex); made.Add(s); fireGlowShapes[key] = s; return s;
    }
    // flames flicker; fires die out in the morning; repairs wear the stains away (by daylight game hours)
    void DamageTick(float dtReal)
    {
        UpdateBurnMap();
        if (damages.Count == 0) return;
        bool day = atmosphere != null && atmosphere.SunHour >= DotMapAtmosphere.ModelSunrise && atmosphere.SunHour < DotMapAtmosphere.ModelSunset;
        float hours = dtReal * HoursPerSecond();
        RefreshLiveHomes();
        for (int i = damages.Count - 1; i >= 0; i--)
        {
            var d = damages[i];
            if (d.house == null) { damages.RemoveAt(i); continue; }
            if (d.fire != null)
            {
                // out by day, house by house (user: a village that held kept burning while another raid was still on):
                // unless its own village is still being fought over
                if (day && !UnderAttack(d.house)) { Destroy(d.fire); d.fire = null; if (d.ruin && d.stain != null) { Destroy(d.stain); d.stain = null; } }   // (a fallen village's: a ruin by morning, no burn stain on it)
                else foreach (Transform f in d.fire.transform)
                {
                    var r = f.GetComponent<SpriteRenderer>(); if (r == null) continue;
                    float n = Mathf.PerlinNoise(Time.time * 3.1f, d.house.order * 0.37f + f.GetSiblingIndex() * 1.7f);   // each its own flicker
                    if (r.sharedMaterial == fireGlowMat) { r.color = new Color(1, 1, 1, 0.78f + 0.22f * n); continue; }   // the pool breathes a little
                    if (flameFrames != null) r.sprite = flameFrames[(int)(Time.time * 6 + f.GetSiblingIndex()) % 3];
                    if (f.childCount > 0) { var hr = f.GetChild(0).GetComponent<SpriteRenderer>(); if (hr != null) hr.color = new Color(1, 1, 1, 0.55f + 0.45f * n); }
                }
            }
            // a building burnt in an earlier raid its village held (no fire now, its stain waiting to be mended) whose village
            // fell since: a ruin like the rest once it grows light, no burn stain on it (it was never set alight again)
            if (d.fire == null && d.ruin && d.stain != null && RuinBegun(d)) { Destroy(d.stain); d.stain = null; }
            if (d.worker != null && (d.worker.go == null || d.worker.job != d)) d.worker = null;   // (its repairer died or moved on)
            if (d.repairLeft <= 0 || !day) continue;   // (the raid not over yet; mending by daylight)
            // its own people mend a stained house (all day long); a repairer the rest, while it is there at work
            if (d.ruin && !RuinBegun(d)) continue;   // (a fallen village's houses are mended only once they are ruins: none changes under its repairer's hands)
            if (SelfMended(d) || (d.worker != null && AtJob(d.worker, d))) d.repairLeft -= hours;
            if (d.repairLeft <= 0) { Mended(d); continue; }
            if (d.stain != null) AddStain(d, d.repairLeft / Mathf.Max(1f, d.repairTotal));
        }
    }
    // a band is fighting at this building's village right now (its fire burns on)
    bool UnderAttack(DotMapObject house)
    {
        foreach (var b in bands) if (b.target != null && b.phase == RaidPhase.Fight && b.target.buildings.Contains(house)) return true;
        return false;
    }
    // a walker whose house is being mended (it stays home from work and keeps at it)
    bool Repairing(Walker w)
    {
        if (w.home >= doorsAtInit) return false;
        foreach (var d in damages) if (!d.ruin && d.repairLeft > 0 && d.house != null && homeIndex.TryGetValue(d.house, out int hi) && hi == w.home) return true;
        return false;
    }
    // the day's mending: in and out, pacing round the house, a short stroll
    void RepairStep(Walker w)
    {
        float u = Random.value;
        if (u < 0.4f) { GoIn(w, Random.Range(10f, 25f)); return; }
        if (u < 0.75f)
        {
            var spot = TradeSpot(doors[w.home]);
            if (!spot.HasValue) { GoIn(w, Random.Range(10f, 25f)); return; }   // (no open ground before the door: the work goes on inside, never over the house)
            w.spot = spot.Value; w.timer = Random.Range(15f, 35f); w.anim = Random.value * 4f;
            ResumeRepair(w); return;
        }
        Stroll(w, Random.Range(1, 3));
    }
    // pacing before its door at w.spot (also after a reload)
    void ResumeRepair(Walker w)
    {
        {
            w.state = State.Working; w.repairing = true;
            w.castK = 0; for (int k = 1; k <= 3; k++) { Vector2 r = w.spot + new Vector2(k, 0), l = w.spot - new Vector2(k, 0); if (wet(r) || wet(l) || OnBuilding(r) || OnBuilding(l)) break; w.castK = k; }
            if (!w.go.activeSelf) w.go.SetActive(true);
            PlaceWork(w);
        }
    }

    // a hit: one white pixel for a moment
    readonly List<(GameObject g, float until)> flashes = new List<(GameObject, float)>();
    void Flash(Vector2 p)
    {
        var g = new GameObject("hit") { hideFlags = HideFlags.DontSave }; g.transform.SetParent(transform, false);
        g.transform.localPosition = new Vector3(Mathf.Round(p.x), Mathf.Round(p.y) + 2, -0.05f);
        var r = g.AddComponent<SpriteRenderer>(); r.sprite = ShadowShape(1); r.sortingOrder = SortingFor(p.y) + 1;
        flashes.Add((g, Time.time + 0.15f));
    }
    void FlashTick() { for (int i = flashes.Count - 1; i >= 0; i--) if (Time.time >= flashes[i].until) { if (flashes[i].g != null) Destroy(flashes[i].g); flashes.RemoveAt(i); } }

    // a night begins: each band raids (raidChance, every night by default)
    // once it is fully dark (user choice) each band that goes tonight picks its own hour on its own, anywhere before
    // `lastRaid` (light hours), so a fight has the night to be fought out (user choice: each ruin for itself; the bands
    // used to go one after another, the farthest first, 0.7-1.5 h apart, and with many ruins the near ones never came
    // before lastRaid)
    [Tooltip("이 시각(빛의 시간) 뒤에는 습격을 새로 시작하지 않아요")] public float lastRaid = 2f;
    class Pending { public Vector3 area; public float hours; }
    readonly List<Pending> pending = new List<Pending>();
    void RaidNightCheck(float hours)
    {
        if (atmosphere == null || monsterList.Count == 0) return;
        float h = atmosphere.SunHour; bool night = h >= FullDark || h < DarkUntil;   // (user choice: only once it is fully dark - the night stop of the sky, 21:00 to 4:30 light hours)
        if (!night) { rolledTonight = false; fellTonight = false; pending.Clear(); return; }
        bool late = h >= lastRaid && h < FullDark;
        if (!rolledTonight)
        {
            rolledTonight = true;
            if (!late)
            {
                float window = Mathf.Max(0.5f, Mathf.Repeat(lastRaid - h, 24f) - 0.25f);   // (the time left before lastRaid)
                foreach (var g in MonsterGroups()) if (g.Count > 0 && Random.value < raidChance) pending.Add(new Pending { area = g[0].area, hours = Random.Range(0f, window) });
            }
        }
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            pending[i].hours -= hours;
            if (pending[i].hours > 0) continue;
            var area = pending[i].area; pending.RemoveAt(i);
            if (late) continue;   // (too late tonight)
            foreach (var g in MonsterGroups()) if (g.Count > 0 && (g[0].area - area).sqrMagnitude < 1f) { StartBand(g); break; }
        }
    }

    void RemoveRaidThings()
    {
        foreach (var d in damages) { if (d.stain != null) Destroy(d.stain); if (d.fire != null) Destroy(d.fire); }
        damages.Clear();
        foreach (var f in flashes) if (f.g != null) Destroy(f.g);
        flashes.Clear(); bands.Clear(); pending.Clear(); fellTonight = false; homeQ.Clear(); homeQReach = 0;
    }
    static void Destroy(GameObject g) { if (g == null) return; if (Application.isPlaying) Object.Destroy(g); else Object.DestroyImmediate(g); }

    // ---- the raids going on, kept too (user: everything as it was when the app closed) ----
    // "bands <rolled tonight> <dusk seen> <count>", then "band <target> <phase> <clock> <at night> <area x y r>" each;
    // a monster's line adds its band, its way, its foe (the walker's place in the list), its building, its lingering
    void SaveBands(System.Text.StringBuilder sb)
    {
        sb.Append("bands ").Append(rolledTonight ? 1 : 0).Append(' ').Append(wasMonsterNight ? 1 : 0).Append(' ').Append(bands.Count).Append(' ').Append(Lights() != null ? Lights().NightNumber : -1).Append(' ').Append(pending.Count);
        foreach (var pd in pending) sb.Append(' ').Append(Num(pd.area.x)).Append(' ').Append(Num(pd.area.y)).Append(' ').Append(Num(pd.area.z)).Append(' ').Append(Num(pd.hours));
        sb.Append(' ').Append(fellTonight ? 1 : 0);
        sb.Append('\n');
        foreach (var b in bands)
            sb.Append("band ").Append(b.target == null ? -999 : VillageNumberOf(b.target)).Append(' ').Append((int)b.phase).Append(' ').Append(Num(b.clock)).Append(' ').Append(b.atNight ? 1 : 0).Append(' ')
              .Append(Num(b.area.x)).Append(' ').Append(Num(b.area.y)).Append(' ').Append(Num(b.area.z)).Append(' ').Append(Num(b.dawnClock)).Append(' ').Append(b.anyFell ? 1 : 0).Append('\n');
    }
    DotMapLights Lights() { return GetComponent<DotMapLights>(); }
    void LoadBands(List<string[]> rows)
    {
        bands.Clear();
        var places = Places();
        foreach (var f in rows)
        {
            if (f[0] == "bands")
            {
                if (f.Length > 2) { rolledTonight = f[1] == "1"; wasMonsterNight = f[2] == "1"; }
                if (f.Length > 4 && Lights() != null && int.Parse(f[4]) >= 0) Lights().NightNumber = int.Parse(f[4]);
                pending.Clear();
                fellTonight = false;
                if (f.Length > 5) { int pc = int.Parse(f[5]); for (int k = 0; k < pc && 9 + 4 * k < f.Length; k++) pending.Add(new Pending { area = new Vector3(Flt(f[6 + 4 * k]), Flt(f[7 + 4 * k]), Flt(f[8 + 4 * k])), hours = Flt(f[9 + 4 * k]) }); if (f.Length > 6 + 4 * pc) fellTonight = f[6 + 4 * pc] == "1"; }
                continue;
            }
            if (f.Length < 8) continue;
            int id = int.Parse(f[1]); DotMapVillage t = null;
            foreach (var p in places) if ((id < 0 && id != -999 && p.kind == DotMapVillage.Kind.Castle) || (id > 0 && p.kind == DotMapVillage.Kind.Village && p.number == id)) t = p;
            bands.Add(new Band { target = t, phase = (RaidPhase)Mathf.Clamp(int.Parse(f[2]), 0, 3), clock = Flt(f[3]), atNight = f[4] == "1", area = new Vector3(Flt(f[5]), Flt(f[6]), Flt(f[7])), dawnClock = f.Length > 8 ? Flt(f[8]) : 0f, anyFell = f.Length > 9 && f[9] == "1" });
        }
    }
    void SaveMonsterRaid(System.Text.StringBuilder sb, Monster m)
    {
        if (m.state != MState.Raid || m.band == null || !bands.Contains(m.band)) return;
        sb.Append(' ').Append(bands.IndexOf(m.band)).Append(' ').Append(m.step).Append(' ').Append(Num(m.delay)).Append(' ').Append(Num(m.pace)).Append(' ')
          .Append(m.arrived ? 1 : 0).Append(' ').Append(m.linger ? 1 : 0).Append(' ').Append(m.wandering ? 1 : 0).Append(' ').Append(Num(m.fadeDelay)).Append(' ').Append(Num(m.fadeT)).Append(' ')
          .Append(m.foe != null ? walkers.IndexOf(m.foe) : -1).Append(' ').Append(m.bld != null ? m.bld.order : -1).Append(' ').Append(Num(m.burn)).Append(' ')
          .Append(m.path != null ? m.path.Count : 0);
        if (m.path != null) foreach (var q in m.path) sb.Append(' ').Append(Num(q.x)).Append(' ').Append(Num(q.y));
        sb.Append(' ').Append((m.hasSpot ? 1 : 0) | (m.atSpot ? 2 : 0)).Append(' ').Append(Num(m.spot.x)).Append(' ').Append(Num(m.spot.y));
    }
    bool LoadMonsterRaid(Monster m, string[] f)
    {
        if (f.Length < 30) return false;
        int bi = int.Parse(f[17]); if (bi < 0 || bi >= bands.Count) return false;
        m.band = bands[bi]; bands[bi].members.Add(m);
        m.step = int.Parse(f[18]); m.delay = Flt(f[19]); m.pace = Flt(f[20]); m.arrived = f[21] == "1"; m.linger = f[22] == "1"; m.wandering = f[23] == "1";
        m.fadeDelay = Flt(f[24]); m.fadeT = Flt(f[25]); m.foeSaved = int.Parse(f[26]);
        int bo = int.Parse(f[27]); m.bld = null; if (bo >= 0) foreach (var o in GetComponentsInChildren<DotMapObject>(true)) if (o.order == bo) { m.bld = o; break; }
        m.burn = Flt(f[28]);
        int n = int.Parse(f[29]); if (m.path == null) m.path = new List<Vector2>(); m.path.Clear();
        for (int k = 0; k < n && 31 + 2 * k < f.Length; k++) m.path.Add(new Vector2(Flt(f[30 + 2 * k]), Flt(f[31 + 2 * k])));
        int at = 30 + 2 * n; m.hasSpot = false; m.atSpot = false;
        if (f.Length > at + 2) { int sf = int.Parse(f[at]); m.hasSpot = (sf & 1) != 0; m.atSpot = (sf & 2) != 0; m.spot = new Vector2(Flt(f[at + 1]), Flt(f[at + 2])); }
        if (m.fadeT > 0) { bool show = Random.value > Mathf.Pow(Mathf.Clamp01(m.fadeT / 1.5f), 0.7f); m.sr.enabled = show; ShowGlow(m, show); }
        return true;
    }
    // after the walkers are back: each monster's foe
    void LinkRaid(List<Walker> bySaved)
    {
        foreach (var m in monsterList)
        {
            if (m.state != MState.Raid) { m.foeSaved = -1; continue; }
            m.foe = m.foeSaved >= 0 && m.foeSaved < bySaved.Count ? bySaved[m.foeSaved] : null;
            if (m.foe != null && !m.foe.fighting) m.foe = null;
            m.foeSaved = -1;
        }
        bands.RemoveAll(b => b.members.Count == 0);
    }

    // ---- kept with the people (SaveState / LoadState) ----
    void SaveWorld(System.Text.StringBuilder sb)
    {
        var ruins = Ruins();
        sb.Append("world ").Append(lost).Append(' ').Append(ruins != null ? ruins.SaveState() : "").Append(" |");
        for (int i = 0; i < closed.Length; i++) if (closed[i]) sb.Append(i).Append(',');
        sb.Append('|');
        for (int i = doorsAtInit; i < doors.Count; i++) sb.Append(Num(doors[i].x)).Append(':').Append(Num(doors[i].y)).Append(':').Append(doorVillage[i]).Append(',');
        sb.Append('|');
        foreach (var d in deadList) sb.Append(d.door).Append(':').Append(d.village).Append(':').Append(d.name).Append(':').Append(d.pattern).Append(':').Append(d.risen ? 1 : 0).Append(',');
        sb.Append('|');
        foreach (var d in damages) if (d.house != null) sb.Append(d.house.order).Append(':').Append(Num(d.repairLeft)).Append(':').Append(Num(d.repairTotal)).Append(':').Append(d.ruin ? 1 : 0).Append(':').Append(d.stain != null ? 1 : 0).Append(':').Append(d.fire != null ? 1 : 0).Append(',');
        sb.Append('\n');
    }
    void LoadWorld(string line)
    {
        // world <lost> <ruins state> |closed|extra doors|dead|damages
        var parts = line.Split('|'); if (parts.Length < 5) return;
        var head = parts[0].Trim().Split(new[] { ' ' }, 3); if (head.Length < 2) return;
        // what an earlier load or story left here goes first (loading twice gives the same world, not doubled shelters and stains)
        if (doors.Count > doorsAtInit) { doors.RemoveRange(doorsAtInit, doors.Count - doorsAtInit); doorVillage.RemoveRange(doorsAtInit, doorVillage.Count - doorsAtInit); }
        refugeDoors.Clear(); System.Array.Clear(closed, 0, closed.Length);
        foreach (var dm in damages) { if (dm.stain != null) Destroy(dm.stain); if (dm.fire != null) Destroy(dm.fire); }
        damages.Clear();
        foreach (var p in Places()) if (!IsBasePlace(p)) { p.ruined = false; foreach (var b in p.buildings) if (b != null) { b.group = GroupOf0(b); SetMended(b, false); } }
        ruinAreas.Clear(); standDirty = true; if (ruinDoors.Count > 0) ruinAreas.Add(new Vector3(ruinCentre.x, ruinCentre.y, ruinRadius));
        lost = int.Parse(head[1]);
        var places = Places();
        var ruins = Ruins();
        if (ruins != null)   // (none fallen: still cleared of what an earlier load left)
        {
            ruins.LoadState(head.Length > 2 ? head[2] : "", places);
            foreach (var f in ruins.FallenVillages)
                if (ruins.IsFallen(f.village))
                foreach (var p in places)
                    if ((f.village < 0 && p.kind == DotMapVillage.Kind.Castle) || (f.village > 0 && p.kind == DotMapVillage.Kind.Village && p.number == f.village))
                    {
                        p.ruined = true;
                        foreach (var b in p.buildings) if (b != null && b.kind == "building" && b.group != "mine") b.group = "ruin";
                        var ra = new Vector3(p.centre.x, p.centre.y, Mathf.Max(25f, p.radius + 15f));
                        if (!ruinAreas.Exists(a => (a - ra).sqrMagnitude < 0.01f)) { ruinAreas.Add(ra); standDirty = true; }
                    }
            ClearPaths();
        }
        foreach (var s in parts[2].Split(',')) { var f = s.Split(':'); if (f.Length < 3) continue; int d = AddDoor(new Vector2(Flt(f[0]), Flt(f[1])), int.Parse(f[2])); refugeDoors[Mathf.RoundToInt(doors[d].x) * 100000L + Mathf.RoundToInt(doors[d].y)] = d; }
        EnsureDoorArrays();
        foreach (var s in parts[1].Split(',')) if (int.TryParse(s, out int i) && i >= 0 && i < closed.Length) closed[i] = true;
        deadList.Clear();
        foreach (var s in parts[3].Split(',')) { var f = s.Split(':'); if (f.Length < 3) continue; deadList.Add(new Dead { door = int.Parse(f[0]), village = int.Parse(f[1]), name = f[2], pattern = f.Length > 3 ? int.Parse(f[3]) : 0, risen = f.Length > 4 && f[4] == "1" }); }
        var byOrder = new Dictionary<int, DotMapObject>(); foreach (var o in GetComponentsInChildren<DotMapObject>(true)) byOrder[o.order] = o;
        foreach (var s in parts[4].Split(','))
        {
            var f = s.Split(':'); if (f.Length < 4 || !byOrder.TryGetValue(int.Parse(f[0]), out var b)) continue;
            var d = new Damage { house = b, repairLeft = Flt(f[1]), repairTotal = Flt(f[2]), ruin = f[3] == "1" };
            damages.Add(d);
            if (f.Length <= 4 || f[4] == "1") AddStain(d, d.repairTotal <= 0 ? 1f : Mathf.Clamp01(d.repairLeft / d.repairTotal));   // (stained; older saves: always)
            if (f.Length > 5 && f[5] == "1") d.fire = MakeFire(b);   // (still burning)
        }
        // a fallen village's buildings already mended show whole (those with no damage left)
        foreach (var p in places)
        {
            if (ruins != null && ruins.IsRestoring(VillageNumberOf(p))) { foreach (var b in p.buildings) SetMended(b, true); continue; }   // (coming back: whole)
            if (!p.ruined || ruins == null || !ruins.IsFallen(VillageNumberOf(p))) continue;
            foreach (var b in p.buildings) if (b != null && b.kind == "building" && GroupOf0(b) != "mine" && DamageOf(b) == null) { b.group = GroupOf0(b); SetMended(b, true); }
        }
    }
}
