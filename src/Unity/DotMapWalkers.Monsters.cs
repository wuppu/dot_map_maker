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
    bool InRuin(Vector2 p) { return ruinDoors.Count > 0 && (p - ruinCentre).sqrMagnitude < ruinRadius * ruinRadius; }

    void FindRuins(List<DotMapObject> objs)
    {
        ruinDoors.Clear(); Vector2 sum = Vector2.zero;
        foreach (var o in objs) if (o.kind == "building" && o.group == "ruin") { ruinDoors.Add(o.foot + new Vector2(0, -1)); sum += o.foot; }
        if (ruinDoors.Count == 0) return;
        ruinCentre = sum / ruinDoors.Count; float far = 0;
        foreach (var d in ruinDoors) far = Mathf.Max(far, Vector2.Distance(d, ruinCentre));
        ruinRadius = Mathf.Max(25f, far + 15f);
    }
    // a road's cost on the people's map: its length, many times over inside the ruin
    float EdgeCost(int e)
    {
        float len = EdgeLength(e);
        if (ruinDoors.Count == 0) return len;
        return InRuin(nodes[edges[e][0]]) || InRuin(nodes[edges[e][1]]) ? len * Mathf.Max(1f, ruinAvoid) : len;
    }

    enum MState { Hidden, Moving, Pausing, Returning }
    class Monster
    {
        public GameObject go; public Transform t; public SpriteRenderer sr, glow; public int kind;   // 0 purple, 1 white
        public Vector2 home, pos, target; public MState state = MState.Hidden; public float timer, anim, dusk, dawn; public bool left;
    }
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
        if (!monsters || ruinDoors.Count == 0) { if (monsterList.Count > 0) RemoveMonsters(); return; }
        if (monsterList.Count > 0 && monsterSize != size) RemoveMonsters();
        if (monsterList.Count == 0)
            foreach (var d in ruinDoors)
            {
                var m = MakeMonster(monsterList.Count, monsterList.Count % 2); m.home = d; m.pos = d;
                m.dusk = Random.Range(0f, 1f); m.dawn = Random.Range(0f, 1f); m.timer = Random.Range(0f, 4f);
                monsterList.Add(m);
            }
        foreach (var m in monsterList) StepMonster(m, dt);
    }

    void StepMonster(Monster m, float dt)
    {
        bool night = MonsterNight(m);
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
                m.pos += d / len * step;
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
            var r = Random.insideUnitCircle * ruinRadius * 0.9f;
            var p = new Vector2(Mathf.Round(ruinCentre.x + r.x), Mathf.Round(ruinCentre.y + r.y));
            if (Mathf.Abs(p.x) > mapW / 2f - 6f || Mathf.Abs(p.y) > mapH / 2f - 6f) continue;   // not at the map's edge
            if ((p - m.pos).sqrMagnitude < 9f || wet(p) || Covered(p) || !DryLine(m.pos, p)) continue;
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
        int order = SortingFor(fy); m.sr.sortingOrder = order; if (m.glow != null) m.glow.sortingOrder = order;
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
        }
        go.SetActive(false);
        return m;
    }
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
        foreach (var m in monsterList) if (m.go != null) { if (Application.isPlaying) Destroy(m.go); else DestroyImmediate(m.go); }
        monsterList.Clear();
    }
    // kept with the people (SaveState / LoadState): one line each, in the order of their ruins
    void SaveMonsters(System.Text.StringBuilder sb)
    {
        if (monsterList.Count == 0) return;
        sb.Append("monsters ").Append(monsterList.Count).Append('\n');
        foreach (var m in monsterList)
            sb.Append(m.kind).Append(' ').Append((int)m.state).Append(' ').Append(Num(m.pos.x)).Append(' ').Append(Num(m.pos.y)).Append(' ')
              .Append(Num(m.target.x)).Append(' ').Append(Num(m.target.y)).Append(' ').Append(Num(m.timer)).Append(' ').Append(Num(m.anim)).Append(' ')
              .Append(Num(m.dusk)).Append(' ').Append(Num(m.dawn)).Append(' ').Append(m.left ? 1 : 0).Append('\n');
    }
    bool LoadMonsters(List<string[]> rows)
    {
        if (!monsters || rows.Count != ruinDoors.Count) return false;
        RemoveMonsters();
        for (int i = 0; i < rows.Count; i++)
        {
            var f = rows[i];
            var m = MakeMonster(i, Mathf.Clamp(int.Parse(f[0]), 0, 1)); m.home = ruinDoors[i];
            m.state = (MState)Mathf.Clamp(int.Parse(f[1]), 0, 3);
            m.pos = new Vector2(Flt(f[2]), Flt(f[3])); m.target = new Vector2(Flt(f[4]), Flt(f[5]));
            m.timer = Flt(f[6]); m.anim = Flt(f[7]); m.dusk = Flt(f[8]); m.dawn = Flt(f[9]); m.left = f[10] == "1";
            if (m.state != MState.Hidden) { m.go.SetActive(true); PlaceMonster(m, m.state == MState.Moving || m.state == MState.Returning); }
            monsterList.Add(m);
        }
        return true;
    }
    public int MonsterCount => monsterList.Count;
    /// <summary>The monsters' kinds (user choice): the purple ones are ghosts, the white ones skeletons.</summary>
    public static readonly string[] MonsterNames = { "GHOST", "SKELETON" };
    /// <summary>How many monsters of each kind (MonsterNames order) haunt the ruin.</summary>
    public int[] MonsterKinds() { var c = new int[MonsterNames.Length]; foreach (var m in monsterList) c[Mathf.Clamp(m.kind, 0, c.Length - 1)]++; return c; }
    public int MonstersOut { get { int n = 0; foreach (var m in monsterList) if (m.state != MState.Hidden) n++; return n; } }
}
