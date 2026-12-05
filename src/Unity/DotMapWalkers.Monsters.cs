using System.Collections.Generic;
using UnityEngine;

// Monsters of the ruined village (user choice): one per ruined building (layer group ruin), the people's own size,
// purple or white (in turn), drawn in their own colours (a plain sprite: they glow in the dark) with a faint pool of
// their colour on the ground around them (DotMap/Glow, at night). By day they hide in the ruins; each comes out at its own
// hour after sunset (0-1 light hours) and drifts about the ruin on dry land, never leaving it, until it goes back to its
// own ruin before sunrise (0-1 hours early). The people keep away: no work spots or crossings to work at in the ruin,
// and roads through it cost `ruinAvoid` times their length, so their walks go round it where they can.
public partial class DotMapWalkers
{
    [Tooltip("폐허에 밤마다 나오는 그림자 괴물 (폐허 집 하나당 하나)")] public bool monsters = true;
    [Tooltip("사람들이 폐허를 지나는 길을 피하는 정도 (길 길이에 곱하는 수)")] public float ruinAvoid = 6f;
    [Tooltip("괴물이 걷는 속도 (맵 픽셀/초)")] public float monsterSpeed = 3.5f;

    readonly List<Vector2> ruinDoors = new List<Vector2>();
    Vector2 ruinCentre; float ruinRadius;   // the ruined village: the middle of its buildings' feet, out past the last one
    // every ruin on the map (x, y, radius): the generator's and the villages that fell to the monsters (DotMapWalkers.Raid)
    readonly List<Vector3> ruinAreas = new List<Vector3>();
    // in a ruin's circle and not a standing place's: where a ruin's circle reaches into a standing village (or the castle's
    // ground) the ground is the place nearer by their sizes (a shop of a standing village counted as in its neighbour's
    // ruin: its keeper "worked in a ruin", its people lived "in a ruin", nobody traded or fished there)
    bool InRuin(Vector2 p)
    {
        if (ruinAreas.Count == 0) return false;
        if (standDirty) BuildStandAreas();
        foreach (var a in ruinAreas)
        {
            float d2 = (p - new Vector2(a.x, a.y)).sqrMagnitude; if (d2 >= a.z * a.z) continue;
            float mine = Mathf.Sqrt(d2) / a.z; bool theirs = false;
            foreach (var s in standAreas)
            {
                float e2 = (p - new Vector2(s.x, s.y)).sqrMagnitude; if (e2 >= s.z * s.z) continue;
                if (Mathf.Sqrt(e2) / s.z < mine) { theirs = true; break; }
            }
            if (!theirs) return true;
        }
        return false;
    }
    // the standing places (centre, the same reach a fallen one's ruin takes), found again whenever the ruins change
    readonly List<Vector3> standAreas = new List<Vector3>(); bool standDirty = true;
    void BuildStandAreas()
    {
        standDirty = false; standAreas.Clear();
        foreach (var pl in Places()) if (pl.kind != DotMapVillage.Kind.Mine && Standing(pl)) standAreas.Add(new Vector3(pl.centre.x, pl.centre.y, Mathf.Max(25f, pl.radius + 15f)));
    }

    void FindRuins(List<DotMapObject> objs)
    {
        ruinDoors.Clear(); Vector2 sum = Vector2.zero;
        foreach (var o in objs) if (o.kind == "building" && o.group == "ruin") { ruinDoors.Add(o.foot + new Vector2(0, -1)); sum += o.foot; }
        ruinAreas.Clear(); standDirty = true;
        if (ruinDoors.Count == 0) return;
        ruinCentre = sum / ruinDoors.Count; float far = 0;
        foreach (var d in ruinDoors) far = Mathf.Max(far, Vector2.Distance(d, ruinCentre));
        ruinRadius = Mathf.Max(25f, far + 15f);
        ruinAreas.Add(new Vector3(ruinCentre.x, ruinCentre.y, ruinRadius));
    }
    // a road's cost on the people's map: its length, many times over inside the ruin
    float EdgeCost(int e)
    {
        float len = EdgeLength(e);
        if (DangerCosts && (InDanger(nodes[edges[e][0]]) || InDanger(nodes[edges[e][1]]))) return len * Mathf.Max(1f, dangerCost);   // (a fight, a ruin at night: DotMapWalkers.Danger)
        if (ruinAreas.Count == 0) return len;
        return InRuin(nodes[edges[e][0]]) || InRuin(nodes[edges[e][1]]) ? len * Mathf.Max(1f, ruinAvoid) : len;
    }

    enum MState { Hidden, Moving, Pausing, Returning, Raid, Dead }   // Raid: with the band (DotMapWalkers.Raid); Dead: gone (the base ruin's: back by day)
    class Monster
    {
        public GameObject go; public Transform t; public SpriteRenderer sr, glow, halo; public int kind;   // 0 purple, 1 white
        public Vector2 home, pos, target; public MState state = MState.Hidden; public float timer, anim, dusk, dawn; public bool left;
        public Vector3 area;   // the ruin it roams (x, y, radius)
        public int hp = 3; public Walker foe; public DotMapObject bld; public float burn;   // in a raid
        public List<Vector2> path; public int step; public float delay, pace = 1f; public Band band; public bool arrived;   // its own way there
        public bool linger, wandering; public float fadeDelay, fadeT; public int foeSaved = -1; public Vector2 spot; public bool hasSpot, atSpot;   // its own place in the village it raids
        public readonly List<Vector2> hop = new List<Vector2>(); public Vector2 hopGoal, stuckAim; public float stuckT, stuckBest = float.MaxValue; public readonly HashSet<DotMapObject> noReach = new HashSet<DotMapObject>();   // its way round the water; what it found it cannot reach   // the fight decided: about the village till sunrise, then fading out
    }
    bool monstersMade, wasMonsterNight;   // the first ones made (one per ruin building); later ones come from the villages that fall
    readonly List<Monster> monsterList = new List<Monster>();
    Sprite[][] monsterFrames; FigureSize monsterSize; Material glowPurple, glowWhite;

    bool MonsterNight(Monster m)
    {
        if (atmosphere == null) return false;
        float h = atmosphere.SunHour, a = DotMapAtmosphere.ModelSunset + m.dusk, b = DotMapAtmosphere.ModelSunrise - m.dawn;
        return h >= a || h < b;
    }

    void StepMonsters(float dt)
    {
        if (!monsters) { if (monsterList.Count > 0) { RemoveMonsters(); monstersMade = false; } return; }
        if (monsterList.Count > 0 && monsterSize != size) { RemoveMonsters(); monstersMade = false; }
        if (!monstersMade)
        {
            monstersMade = true;
            foreach (var d in ruinDoors) SpawnMonster(d, new Vector3(ruinCentre.x, ruinCentre.y, ruinRadius));
        }
        RaidNightCheck(dt * HoursPerSecond() / Mathf.Max(0.01f, Pace()));
        // dusk: the dead of a village that fell before today rise as its monsters (user choice: the next time it grows dark)
        bool nightNow = NightNow();
        if (nightNow && !wasMonsterNight) RiseFallenDead();
        wasMonsterNight = nightNow;
        foreach (var m in monsterList) StepMonster(m, dt);
    }

    void SpawnMonster(Vector2 home, Vector3 area)
    {
        // a home on the water (a boathouse's jetty): the nearest dry ground beside it
        if (wet(home)) { bool found = false; for (int rr = 1; rr <= 8 && !found; rr++) for (int k = 0; k < 16 && !found; k++) { var p = home + new Vector2(Mathf.Round(Mathf.Cos(k * 0.3927f) * rr), Mathf.Round(Mathf.Sin(k * 0.3927f) * rr)); if (!wet(p)) { home = p; found = true; } } }
        var m = MakeMonster(monsterList.Count, monsterList.Count % 2); m.home = home; m.pos = home; m.area = area;
        m.dusk = Random.Range(0f, 1f); m.dawn = Random.Range(0f, 1f); m.timer = Random.Range(0f, 4f); m.hp = startHp;
        monsterList.Add(m);
    }

    void StepMonster(Monster m, float dt)
    {
        bool night = MonsterNight(m);
        if (m.state == MState.Raid) return;   // the band moves it (RaidTick)
        if (m.state == MState.Dead)   // gone for good (user choice; BuryMonsters takes it away); the base ruin's rise again by day
        {
            if (IsBaseMonster(m) && !NightNow()) { m.state = MState.Hidden; m.hp = startHp; m.pos = m.home; m.timer = Random.Range(0f, 4f); }
            return;
        }
        switch (m.state)
        {
            case MState.Hidden:
                if (!night) return;
                m.timer -= dt; if (m.timer > 0) return;
                m.pos = m.home; m.go.SetActive(true); NextWander(m); break;
            case MState.Pausing:
                if (!night) { m.state = MState.Returning; m.target = m.home; break; }
                m.timer -= dt; m.anim += dt * 0.5f;
                if (m.timer <= 0) NextWander(m);
                break;
            case MState.Moving:
                if (!night) { m.state = MState.Returning; m.target = m.home; }
                break;
        }
        if (m.state == MState.Moving || m.state == MState.Returning)
        {
            var d = m.target - m.pos; float len = d.magnitude, step = monsterSpeed * dt;
            if (len <= step)
            {
                m.pos = m.target;
                if (m.state == MState.Returning) { m.state = MState.Hidden; m.timer = Random.Range(0f, 4f); m.go.SetActive(false); return; }   // back in its ruin
                m.state = MState.Pausing; m.timer = Random.Range(2f, 7f);
            }
            else
            {
                var next = m.pos + d / len * step;
                if (wet(next) && !wet(m.pos))   // water in the way: home out of sight (going back), or wait and try elsewhere
                {
                    if (m.state == MState.Returning) { m.pos = m.home; m.state = MState.Hidden; m.timer = Random.Range(0f, 4f); m.go.SetActive(false); return; }
                    m.state = MState.Pausing; m.timer = Random.Range(1f, 3f); PlaceMonster(m, false); return;
                }
                m.pos = next;
                if (Mathf.Abs(d.x) > 0.01f) m.left = d.x < 0;
                m.anim += dt * monsterSpeed / 2f;
            }
        }
        PlaceMonster(m, m.state == MState.Moving || m.state == MState.Returning);
    }

    // somewhere else in the ruin, on dry land in the open (no tree or roof drawn over it: they show), reached in a
    // straight line over land (a few tries, else wait a little)
    void NextWander(Monster m)
    {
        for (int k = 0; k < 20; k++)
        {
            var r = Random.insideUnitCircle * m.area.z * 0.9f;
            var p = new Vector2(Mathf.Round(m.area.x + r.x), Mathf.Round(m.area.y + r.y));
            if (Mathf.Abs(p.x) > mapW / 2f - 6f || Mathf.Abs(p.y) > mapH / 2f - 6f) continue;   // not at the map's edge
            if ((p - m.pos).sqrMagnitude < 9f || wet(p) || Covered(p) || !DryLine(m.pos, p)) continue;
            if (!InRuin(p)) continue;   // (not the part of its circle a standing village next to it holds)
            bool byCastle = false; if (!CastleFallen()) foreach (var c in castleRects) if (p.x > c.x - 30 && p.x < c.z + 30 && p.y > c.y - 30 && p.y < c.w + 30) byCastle = true;
            if (byCastle) continue;   // (never by the castle: a ruin next to it is roamed only on its far side)
            m.target = p; m.state = MState.Moving; return;
        }
        m.state = MState.Pausing; m.timer = Random.Range(1f, 3f);
    }

    void PlaceMonster(Monster m, bool moving)
    {
        int fx = Mathf.RoundToInt(m.pos.x), fy = Mathf.RoundToInt(m.pos.y);
        m.t.localPosition = new Vector3(size == FigureSize.Small ? fx - 1 : fx, fy, 0);
        m.sr.sprite = monsterFrames[m.kind][moving ? (((int)(m.anim * 2)) & 1) : 0];
        m.sr.flipX = m.left;
        int order = SortingFor(fy); m.sr.sortingOrder = order; if (m.glow != null) m.glow.sortingOrder = order; if (m.halo != null) m.halo.sortingOrder = order;
    }

    Monster MakeMonster(int index, int kind)
    {
        if (monsterFrames == null || monsterSize != size) MakeMonsterSprites();
        var go = new GameObject("monster_" + index.ToString("00")) { hideFlags = HideFlags.DontSave };
        go.transform.SetParent(transform, false);
        var m = new Monster { go = go, t = go.transform, sr = go.AddComponent<SpriteRenderer>(), anim = Random.value, kind = kind };
        m.sr.sprite = monsterFrames[kind][0];   // a plain sprite: its colours stay as they are at night (it glows)
        var mat = GlowMat(kind);
        if (mat != null)
        {
            // a faint pool of its colour around it, in the lantern's stepped bands (strength follows the night)
            var g = new GameObject("glow") { hideFlags = HideFlags.DontSave }; g.transform.SetParent(go.transform, false);
            m.glow = g.AddComponent<SpriteRenderer>(); m.glow.sharedMaterial = mat; m.glow.sprite = GlowShape();
            g.transform.localPosition = new Vector3(size == FigureSize.Small ? -3 : -4, -2, 0.02f);   // the 9x5 pool centred under its feet, on the ground (like a lantern's)
            if (SoftLights)
            {
                // soft lights: its light breathes and a faint glow of its colour shines round its body (like a fire, faintly)
                var phase = new Color(Random.value, 1, 1, 1); m.glow.color = phase; mat.SetFloat("_Flicker", lightFlicker);
                var hm = HaloMatM(kind);
                if (hm != null)
                {
                    var h = new GameObject("monster glow") { hideFlags = HideFlags.DontSave }; h.transform.SetParent(go.transform, false);
                    h.transform.localPosition = size == FigureSize.Small ? new Vector3(1.5f, 3f, -0.001f) : new Vector3(0.5f, 1.5f, -0.001f);   // the body's middle, over it
                    m.halo = h.AddComponent<SpriteRenderer>(); m.halo.sharedMaterial = hm; m.halo.sprite = HaloShape(size == FigureSize.Small ? 15 : 11); m.halo.color = phase;
                }
            }
        }
        go.SetActive(false);
        return m;
    }
    Material haloPurple, haloWhite;
    Material HaloMatM(int kind)
    {
        return kind == 0 ? HaloMat(ref haloPurple, "DotMap monster glow added (purple)", new Color(0.09f, 0.04f, 0.13f))
                         : HaloMat(ref haloWhite, "DotMap monster glow added (white)", new Color(0.08f, 0.085f, 0.10f));
    }
    void ShowGlow(Monster m, bool show) { if (m.glow != null) m.glow.enabled = show; if (m.halo != null) m.halo.enabled = show; }
    [Tooltip("몬스터 둘레 빛의 세기 (등불 빛에 곱하는 수)")] [Range(0, 1)] public float monsterGlow = 0.45f;
    Material GlowMat(int kind)
    {
        ref Material m = ref (kind == 0 ? ref glowPurple : ref glowWhite);
        if (m == null && ShaderMat(ref m, "DotMap/Glow") != null) m.name = kind == 0 ? "DotMap monster glow (purple)" : "DotMap monster glow (white)";
        if (m != null) m.SetColor("_Warm", (kind == 0 ? new Color(0.8f, 0.35f, 1.2f) : new Color(0.9f, 0.95f, 1.1f)) * monsterGlow);
        return m;
    }

    // the people's size and frames (tiny: 1x3 with a one-pixel bob; small: 3x6), a light head over its body
    static readonly Color32[][] MonsterCols =
    {
        new[] { new Color32(146, 118, 176, 255), new Color32(108, 82, 140, 255), new Color32(80, 60, 108, 255) },   // purple: head, body, legs
        new[] { new Color32(192, 196, 202, 255), new Color32(160, 166, 176, 255), new Color32(128, 134, 146, 255) },   // white
    };
    void MakeMonsterSprites()
    {
        monsterSize = size;
        string[][] rows = size == FigureSize.Small
            ? new[] { new[] { ".h.", "hhh", "bbb", ".b.", "l.l", "l.l" }, new[] { ".h.", "hhh", "bbb", ".b.", ".l.", ".l." } }
            : new[] { new[] { ".", "h", "b", "l" }, new[] { "h", "b", "l", "." } };
        monsterFrames = new Sprite[2][];
        for (int kind = 0; kind < 2; kind++)
        {
            monsterFrames[kind] = new Sprite[rows.Length];
            for (int k = 0; k < rows.Length; k++) monsterFrames[kind][k] = PixelSprite(rows[k], MonsterCols[kind]);
        }
    }
    Sprite PixelSprite(string[] rows, Color32[] cols)
    {
        int w = rows[0].Length, h = rows.Length;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
        var px = new Color32[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { char c = rows[y][x]; px[(h - 1 - y) * w + x] = c == 'h' ? cols[0] : c == 'b' ? cols[1] : c == 'l' ? cols[2] : new Color32(0, 0, 0, 0); }
        tex.SetPixels32(px); tex.Apply(false);
        var sp = Sprite.Create(tex, new Rect(0, 0, w, h), Vector2.zero, 1f, 0, SpriteMeshType.FullRect); sp.hideFlags = HideFlags.DontSave;
        made.Add(tex); made.Add(sp); return sp;
    }

    void RemoveMonsters()
    {
        bands.Clear();
        foreach (var m in monsterList) if (m.go != null) { if (Application.isPlaying) Destroy(m.go); else DestroyImmediate(m.go); }
        monsterList.Clear();
    }
    // kept with the people (SaveState / LoadState): one line each, in the order of their ruins
    void SaveMonsters(System.Text.StringBuilder sb)
    {
        if (!monstersMade) return;   // (an empty list is kept too: every monster dead stays so)
        sb.Append("monsters ").Append(monsterList.Count).Append('\n');
        foreach (var m in monsterList)
        {
            var st = m.state;
            sb.Append(m.kind).Append(' ').Append((int)st).Append(' ').Append(Num(m.pos.x)).Append(' ').Append(Num(m.pos.y)).Append(' ')
              .Append(Num(st == MState.Returning ? m.home.x : m.target.x)).Append(' ').Append(Num(st == MState.Returning ? m.home.y : m.target.y)).Append(' ').Append(Num(m.timer)).Append(' ').Append(Num(m.anim)).Append(' ')
              .Append(Num(m.dusk)).Append(' ').Append(Num(m.dawn)).Append(' ').Append(m.left ? 1 : 0).Append(' ')
              .Append(Num(m.home.x)).Append(' ').Append(Num(m.home.y)).Append(' ').Append(Num(m.area.x)).Append(' ').Append(Num(m.area.y)).Append(' ').Append(Num(m.area.z)).Append(' ').Append(m.hp);
            SaveMonsterRaid(sb, m);   // (its band, its way, its foe, its fire: DotMapWalkers.Raid)
            sb.Append('\n');
        }
    }
    bool LoadMonsters(List<string[]> rows, List<string[]> bandRows)
    {
        bool v2 = rows.Count > 0 && rows[0].Length >= 17;   // (home and area kept; older saves: one per ruin building, in order)
        if (!monsters || (!v2 && rows.Count != ruinDoors.Count)) return false;
        RemoveMonsters(); monstersMade = true; LoadBands(bandRows);
        for (int i = 0; i < rows.Count; i++)
        {
            var f = rows[i];
            var m = MakeMonster(i, Mathf.Clamp(int.Parse(f[0]), 0, 1));
            if (v2) { m.home = new Vector2(Flt(f[11]), Flt(f[12])); m.area = new Vector3(Flt(f[13]), Flt(f[14]), Flt(f[15])); m.hp = int.Parse(f[16]); }
            else { m.home = ruinDoors[i]; m.area = new Vector3(ruinCentre.x, ruinCentre.y, ruinRadius); m.hp = startHp; }
            m.state = (MState)Mathf.Clamp(int.Parse(f[1]), 0, 5);
            if (m.state == MState.Raid && !LoadMonsterRaid(m, f)) m.state = MState.Returning;   // (an older save: it heads home)
            m.pos = new Vector2(Flt(f[2]), Flt(f[3])); m.target = new Vector2(Flt(f[4]), Flt(f[5]));
            m.timer = Flt(f[6]); m.anim = Flt(f[7]); m.dusk = Flt(f[8]); m.dawn = Flt(f[9]); m.left = f[10] == "1";
            if (m.state != MState.Hidden && m.state != MState.Dead && !(m.state == MState.Raid && m.delay > 0 && (m.pos - m.home).sqrMagnitude < 0.01f)) { m.go.SetActive(true); PlaceMonster(m, m.state == MState.Moving || m.state == MState.Returning || m.state == MState.Raid); }
            monsterList.Add(m);
        }
        return true;
    }
    public int MonsterCount { get { int n = 0; foreach (var m in monsterList) if (m.state != MState.Dead) n++; return n; } }
    /// <summary>The monsters' kinds (user choice): the purple ones are ghosts, the white ones skeletons.</summary>
    public static readonly string[] MonsterNames = { "GHOST", "SKELETON" };
    /// <summary>How many monsters of each kind (MonsterNames order) haunt the ruin.</summary>
    public int[] MonsterKinds() { var c = new int[MonsterNames.Length]; foreach (var m in monsterList) if (m.state != MState.Dead) c[Mathf.Clamp(m.kind, 0, c.Length - 1)]++; return c; }
    /// <summary>How many monsters of each kind call this place's ruin home (MonsterNames order).</summary>
    public int[] MonsterKindsIn(DotMapVillage p)
    {
        var c = new int[MonsterNames.Length]; if (p == null) return c;
        float r = Mathf.Max(25f, p.radius + 20f);
        foreach (var m in monsterList) if (m.state != MState.Dead && (m.home - p.centre).sqrMagnitude <= r * r) c[Mathf.Clamp(m.kind, 0, c.Length - 1)]++;
        return c;
    }
    public int MonstersOut { get { int n = 0; foreach (var m in monsterList) if (m.state != MState.Hidden && m.state != MState.Dead) n++; return n; } }
}
