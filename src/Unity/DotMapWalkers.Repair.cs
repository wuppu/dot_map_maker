using System.Collections.Generic;
using UnityEngine;

// Repairers and the way back (user choice): some people are repairers. Each morning a repairer takes the nearest house
// along the roads that needs mending and nobody else works on (one person a house): a fire-stained house whose people
// are dead or gone, a building of a fallen village; a stained house its own people live in they mend themselves. With
// none to take it works like a commuter. Mending goes on only while the repairer is at the house (pacing before it or
// inside), by daylight. A fallen village's building, once mended, looks whole again at once; when every building of a
// fallen village is mended the ruin draws back (DotMapRuins.Restore), its dead come back to life in their houses and its
// survivors leave their shelters for home. The generator's own ruin (the base ruin) is never mended.
// Shelters take a fixed number of people (inns `innCapacity`, old manors `manorCapacity`, the castle everyone); the
// people sheltering at one go out by day only some days (`shelterStay`).
public partial class DotMapWalkers
{
    [Tooltip("무너진 마을의 건물 하나를 수리공이 고치는 데 걸리는 시간 (낮 게임 시간)")] public float ruinRepairHours = 13f;
    [Tooltip("여관에 머물 수 있는 사람 수 (피난민과 묵는 사람)")] public int innCapacity = 8;
    [Tooltip("영주 집에 머물 수 있는 사람 수")] public int manorCapacity = 12;
    [Tooltip("피난처에 사는 사람이 하루 종일 안에 머무는 확률 (날마다 새로)")] [Range(0, 1)] public float shelterStay = 0.6f;

    // every object's group as the map was made (a fallen village's buildings turn "ruin"; mended, they get it back)
    readonly Dictionary<DotMapObject, string> group0 = new Dictionary<DotMapObject, string>();
    string GroupOf0(DotMapObject b) { return b != null && group0.TryGetValue(b, out var g) ? g : (b != null ? b.group : ""); }
    // the generator's own ruin: never mended, its monsters rise again
    bool IsBasePlace(DotMapVillage p) { if (p == null || !p.ruined) return false; var r = Ruins(); return r == null || !r.IsFallen(VillageNumberOf(p)) && !r.IsRestoring(VillageNumberOf(p)); }
    bool IsBaseMonster(Monster m) { return ruinDoors.Count > 0 && Mathf.Abs(m.area.x - ruinCentre.x) < 1f && Mathf.Abs(m.area.y - ruinCentre.y) < 1f && Mathf.Abs(m.area.z - ruinRadius) < 1f; }
    static Vector3 AreaOf(DotMapVillage p) { return new Vector3(p.centre.x, p.centre.y, Mathf.Max(25f, p.radius + 15f)); }
    DotMapVillage PlaceOf(DotMapObject b) { foreach (var p in Places()) if (p.buildings.Contains(b)) return p; return null; }
    static Vector2 DoorOf(DotMapObject b) { return b.foot + new Vector2(0, -1); }

    // a mended building of a fallen village shows whole (the Atmosphere shader leaves a building whose vertex colour says
    // "mended" as it is: blue 0.6 instead of 0.8; only on sprites with that material, whose colour is never shown)
    static void SetMended(DotMapObject b, bool on)
    {
        var sr = b != null ? b.GetComponent<SpriteRenderer>() : null; if (sr == null) return;
        var c = sr.color; if (Mathf.Abs(c.b - 0.8f) > 0.05f && Mathf.Abs(c.b - 0.6f) > 0.05f) return;   // (a plain sprite: white, leave it)
        c.b = on ? 0.6f : 0.8f; sr.color = c;
    }

    // how long a building takes to mend (user choice: not all alike): the usual hours (a stain: `repairDays` days of
    // daylight, a fallen village's building: `ruinRepairHours`) times its size (its box against an ordinary house,
    // 0.6..1.8: a cottage goes quicker than an inn or the castle) times a chance of its own (0.75..1.25)
    float RepairHours(Damage d)
    {
        float hours = d.ruin ? ruinRepairHours : repairDays * 13f;
        float size = 1f;
        if (d.house != null) size = Mathf.Clamp(Mathf.Sqrt(d.house.boxSize.x * d.house.boxSize.y / 132f), 0.6f, 1.8f);   // (an ordinary house: 132 px, the median on the maps)
        return hours * size * Random.Range(0.75f, 1.25f);
    }
    // ---- who mends what ----
    // a house its own living people mend themselves (DamageTick, by daylight); the rest wait for a repairer
    bool SelfMended(Damage d)
    {
        if (d.ruin || d.house == null || !homeIndex.TryGetValue(d.house, out int hi) || IsClosedDoor(hi)) return false;
        return liveHomes.Contains(hi);
    }
    readonly HashSet<int> liveHomes = new HashSet<int>();   // the doors someone lives behind (refreshed before use)
    void RefreshLiveHomes() { liveHomes.Clear(); foreach (var w in walkers) liveHomes.Add(w.home); }
    bool AtJob(Walker w, Damage d)
    {
        if (w == null || w.job != d || d.house == null) return false;
        if ((w.pos - DoorOf(d.house)).sqrMagnitude > 20f * 20f) return false;
        return (w.state == State.Working && w.repairing) || (w.state == State.Inside && w.inMine);
    }
    // the morning: the repairer's house for the day (its own from before if still unmended), else the nearest free one
    bool ClaimRepair(Walker w)
    {
        if (w.job != null && (!damages.Contains(w.job) || w.job.repairLeft <= 0 || w.job.house == null)) { if (w.job.worker == w) w.job.worker = null; w.job = null; }
        if (w.job == null)
        {
            RefreshLiveHomes();
            var cand = new List<Damage>(); var at = new List<Vector2>();
            foreach (var d in damages)
            {
                if (d.house == null || d.repairLeft <= 0 || (d.worker != null && d.worker != w && d.worker.go != null) || SelfMended(d) || (d.ruin && !RuinBegun(d))) continue;
                cand.Add(d); at.Add(DoorOf(d.house));
            }
            if (cand.Count == 0) return false;
            int best = RoadNearest(at, doors[w.home], out _); if (best < 0) return false;
            w.job = cand[best]; w.job.worker = w;
        }
        Walk(w, Goal.Work, DoorOf(w.job.house));
        return w.state == State.Walking;
    }
    // at the house: pacing before it (where there is open ground) or at work inside, by turns
    void StartRepairJob(Walker w)
    {
        var door = DoorOf(w.job.house);
        Vector2? spot = Random.value < 0.6f && !Wet() ? TradeSpot(door) : null;   // (rain or snow: inside)
        if (!spot.HasValue) { w.pos = door; GoIn(w, Random.Range(20f, 40f)); w.inMine = true; return; }   // (inside: out of sight, its own home empty)
        w.spot = spot.Value; w.timer = Random.Range(20f, 40f); w.anim = Random.value * 4f;
        if (!w.go.activeSelf) w.go.SetActive(true);
        ResumeRepair(w);
    }
    // a fallen village's building is a ruin once it has grown light after the fall (DotMapRuins.Started)
    bool RuinBegun(Damage d)
    {
        var r = Ruins(); if (r == null) return true;
        if (d.place == null && d.house != null) d.place = PlaceOf(d.house);
        return d.place == null || r.Started(VillageNumberOf(d.place)) || r.IsRestoring(VillageNumberOf(d.place));
    }
    void ReleaseJob(Walker w) { if (w.job != null && w.job.worker == w) w.job.worker = null; w.job = null; }

    // one building mended
    void Mended(Damage d)
    {
        if (d.stain != null) Destroy(d.stain);
        if (d.fire != null) Destroy(d.fire);
        if (d.worker != null) { if (d.worker.job == d) d.worker.job = null; d.worker = null; }
        if (d.ruin && d.house != null)
        {
            d.house.group = GroupOf0(d.house); SetMended(d.house, true);
            var p = PlaceOf(d.house);
            damages.Remove(d);
            if (p != null) CheckRestore(p);
            return;
        }
        damages.Remove(d);
        var q = d.house != null ? PlaceOf(d.house) : null;
        if (q != null) CheckRestore(q);   // (the last stain of a village that held: its dead come back)
    }
    // every building of a fallen village mended: it comes back
    // (a village that held: once it is all mended, its dead come back too, user choice)
    void CheckRestore(DotMapVillage p)
    {
        var r = Ruins(); if (p == null || r == null || IsBasePlace(p)) return;
        foreach (var d in damages) if (d.house != null && p.buildings.Contains(d.house)) return;
        if (r.IsFallen(VillageNumberOf(p))) { RestorePlace(p); return; }
        if (!r.IsRestoring(VillageNumberOf(p))) ReviveDead(p);
    }
    // its dead live again, each in its own house with its name and job
    void ReviveDead(DotMapVillage p)
    {
        int vn = VillageNumberOf(p);
        EnsureDoorArrays();
        foreach (var dd in deadList.FindAll(x => x.village == vn && !x.risen))
        {
            if (dd.door < 0 || dd.door >= doorsAtInit) continue;
            closed[dd.door] = false; lost = Mathf.Max(0, lost - 1);
            bool taken = false; foreach (var w in walkers) if (w.home == dd.door) taken = true;
            if (!taken) Revive(dd);
        }
        deadList.RemoveAll(x => x.village == vn && !x.risen);
    }
    // the house a door belongs to (null: a shelter)
    DotMapObject HouseOf(int door) { foreach (var kv in homeIndex) if (kv.Value == door) return kv.Key; return null; }
    // a dead person's house is a house to mend too (a repairer's, after the raid): when its village is all mended, they come back
    void MarkDeadHouse(int door)
    {
        var h = HouseOf(door); if (h == null) return;
        if (DamageOf(h) == null) damages.Add(new Damage { house = h });   // (repairLeft 0: from the raid's end; no stain unless it burned)
    }
    void RestorePlace(DotMapVillage p)
    {
        int vn = VillageNumberOf(p);
        p.ruined = false;
        foreach (var b in p.buildings) if (b != null) { b.group = GroupOf0(b); SetMended(b, true); }   // (whole while the land comes back; Defeat clears it)
        var r = Ruins(); if (r != null) r.Restore(vn);   // the ruin draws back over the day
        var area = AreaOf(p);
        ruinAreas.RemoveAll(a => (a - area).sqrMagnitude < 1f); standDirty = true;
        ClearPaths();
        // the monsters that rose from its dead are its people again
        foreach (var m in monsterList)
            if (!IsBaseMonster(m) && (m.area - area).sqrMagnitude < 1f && m.state != MState.Dead) { m.state = MState.Dead; m.foe = null; m.go.SetActive(false); deadMonsters.Add(m); }
        BuryMonsters();
        // its dead come back to life, each in its own house
        EnsureDoorArrays();
        foreach (var dd in deadList.FindAll(x => x.village == vn))
        {
            if (dd.door < 0 || dd.door >= doorsAtInit) continue;
            closed[dd.door] = false; lost = Mathf.Max(0, lost - 1);
            bool taken = false; foreach (var w in walkers) if (w.home == dd.door) taken = true;
            if (!taken) Revive(dd);
        }
        deadList.RemoveAll(x => x.village == vn);
        // its survivors leave their shelters for home
        foreach (var w in walkers)
        {
            if (w.origHome < 0 || w.origHome >= doorsAtInit || VillageOf(w.origHome) != vn) continue;
            closed[w.origHome] = false; w.home = w.origHome; w.origHome = -1; w.stayIn = false;
            if (w.fighting) continue;
            if (w.state == State.Inside) { w.go.SetActive(true); w.inMine = false; w.visit = -1; }
            if (w.state == State.Inside || w.state == State.Standing) { w.state = State.Standing; w.timer = 0; Walk(w, Goal.Home, doors[w.home]); }
        }
    }
    void Revive(Dead dd)
    {
        var w = MakeWalker(walkers.Count);
        w.home = dd.door; w.pos = doors[w.home];
        w.pattern = (Pattern)Mathf.Clamp(dd.pattern, 0, (int)Pattern.Repairer);
        w.work = workBuildings.Count > 0 ? workBuildings[NearPick(workBuildings, w.pos)] : works[NearPick(works, w.pos)];
        w.personName = !string.IsNullOrEmpty(dd.name) && !usedNames.Contains(dd.name) ? dd.name : NewName(); usedNames.Add(w.personName); w.go.name = "walker " + w.personName;
        w.state = State.Inside; w.timer = Random.Range(0f, 12f); w.go.SetActive(false);
        walkers.Add(w); PartsOf(w);
    }

    // ---- shelters ----
    int ShelterCap(DotMapVillage p, DotMapObject b)
    {
        if (p.kind == DotMapVillage.Kind.Castle) return int.MaxValue;   // the castle takes everyone (user choice)
        return DotMapVillage.BuildingKind(b) == "INN" ? innCapacity : manorCapacity;
    }
    // how many guests a building takes for the night (user: inns and hiding places hold so many): an inn innCapacity, any
    // other house or landmark a couple besides its own people
    [Tooltip("하룻밤 숨어 지낼 손님을 받는 집의 정원 (여관 제외)")] public int houseGuests = 2;
    int GuestCap(int door)
    {
        var h = HouseOf(door);
        return h != null && DotMapVillage.BuildingKind(h) == "INN" ? innCapacity : houseGuests;
    }
    // how many live at (or are on their way to sleep at) the shelter by this door
    int ShelterLoad(Vector2 door)
    {
        int n = 0;
        foreach (var w in walkers)
        {
            if (w.home >= doorsAtInit && (doors[w.home] - door).sqrMagnitude < 9f) { n++; continue; }
            if (w.evacTo >= 0 && w.evacTo < doors.Count && (doors[w.evacTo] - door).sqrMagnitude < 9f) { n++; continue; }   // (still at home, about to leave for it: two villages raided in one night filled one inn twice over)
            if ((w.lodging || (w.goal == Goal.Inn && w.state == State.Walking)) && w.route.Count > 0 && (w.route[w.route.Count - 1] - door).sqrMagnitude < 9f) n++;
        }
        return n;
    }
}
