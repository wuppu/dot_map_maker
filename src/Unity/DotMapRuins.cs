using System.Collections.Generic;
using UnityEngine;

// Villages that fell to the monsters turn to ruin (user choice): exactly like the generator's ruined village (ground dry
// or faded, trees withered, houses grey-brown with boarded windows, roof holes and moss), but not all at once: it spreads
// from the houses outward over `spreadDays` game days. The Atmosphere shader does the colours (Ruined); this keeps the
// mask (per map pixel: when the ruin reaches it, how far, which village) and how far each fallen village has got.
// On the map root (DotMapLayers.Build). The castle can fall too (when no village is left).
// Slots: the shader knows 31 (1..31). A village whose ruin has spread all over gives its slot up and joins slot 1 (`Done`,
// always shown whole); one coming back takes a slot of its own again. So any number of villages can lie in ruins (a 2x
// map with ATTACK ON had 29 fall: the 31st found no slot and stayed whole). Each pixel belongs to the one fallen village
// that painted it (`owner`); a village's own buildings' feet are always its own, and another fallen village's land never
// takes the feet of a standing village's buildings (they turned to ruin with the neighbour's land while their village stood).
// A fallen village whose buildings are all mended again (DotMapWalkers.Repair) comes back: Restore draws the ruin back
// over `restoreDays`, the outer land first and the houses last (the spread run backwards), then frees its slot.
[ExecuteAlways]
public class DotMapRuins : MonoBehaviour
{
    [Tooltip("폐허가 집에서부터 다 퍼지는 데 걸리는 게임 일수")] public float spreadDays = 3f;
    [Tooltip("다 고친 마을이 원래대로 돌아오는 데 걸리는 게임 일수")] public float restoreDays = 1f;

    // village -1: the castle; wait: hours till the next morning (it starts then); restore: hours since it began to come back
    // (-1: not), from: how far the ruin had got then
    public class Fallen { public int village; public int slot; public float hours, wait, restore = -1f, from; internal DotMapVillage place; internal readonly List<int> px = new List<int>(); }
    readonly List<Fallen> fallen = new List<Fallen>();
    public IReadOnlyList<Fallen> FallenVillages => fallen;
    Texture2D mask; Color32[] maskPx; ushort[] owner; int W, H;   // owner: per pixel the fallen village that painted it (its id + 2), 0 none
    const int Done = 1;   // the slot of every village whose ruin has spread all over (shown whole)
    static ushort Key(Fallen f) { return (ushort)(f.village + 2); }
    DotMapAtmosphere atm; float lastHour = -1;
    readonly float[] prog = new float[32];

    public bool IsFallen(int village) { foreach (var f in fallen) if (f.village == village && f.restore < 0) return true; return false; }
    /// <summary>The village is mended and its ruin drawing back.</summary>
    /// <summary>The village fell and it has grown light since (its houses are ruins now).</summary>
    public bool Started(int village) { foreach (var f in fallen) if (f.village == village && f.restore < 0) return f.hours > f.wait; return false; }
    public bool IsRestoring(int village) { foreach (var f in fallen) if (f.village == village && f.restore >= 0) return true; return false; }
    /// <summary>Game hours since the village fell (0 if it hasn't).</summary>
    public float HoursSince(int village) { foreach (var f in fallen) if (f.village == village && f.restore < 0) return f.hours; return 0; }
    float Spread(Fallen f) { return f.hours <= f.wait ? -1f : Mathf.Max(0.005f, Mathf.Clamp01((f.hours - f.wait) / Mathf.Max(1f, spreadDays * 24f)) * 1.02f); }   // (at least the houses' turn once it is light)
    float Prog(Fallen f) { return f.restore < 0 ? Spread(f) : f.from * (1f - Mathf.Clamp01(f.restore / Mathf.Max(1f, restoreDays * 24f))); }
    /// <summary>All of the village mended: its ruin draws back over restoreDays.</summary>
    public void Restore(int village)
    {
        Fallen f = null; foreach (var x in fallen) if (x.village == village && x.restore < 0) f = x;
        if (f == null) { Push(); return; }
        f.from = Mathf.Max(0f, Spread(f)); f.restore = 0f;
        if (f.slot == Done) { SetSlot(f, FreeSlot()); Apply(); }   // (its own slot again, to draw back)
        else Push();
    }

    void Init()
    {
        if (atm == null) atm = GetComponent<DotMapAtmosphere>();
        if (atm == null) return;
        int w = Mathf.RoundToInt(atm.mapSize.x), h = Mathf.RoundToInt(atm.mapSize.y);
        if (mask != null && w == W && h == H) return;
        W = w; H = h;
        mask = new Texture2D(W, H, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "DotMap ruin mask", hideFlags = HideFlags.DontSave };
        maskPx = new Color32[W * H]; owner = new ushort[W * H]; mask.SetPixels32(maskPx); mask.Apply(false);
    }

    /// <summary>The village (DotMapVillage) falls: its ruin starts to spread from its houses. `hours` already past (a
    /// saved game coming back).</summary>
    public void Fall(DotMapVillage v, float hours = 0f, float wait = -1f)
    {
        if (v == null) return;
        int id = v.kind == DotMapVillage.Kind.Castle ? -1 : v.number;
        if (IsFallen(id)) return;
        // (falling again while it was coming back: the ruin spreads again from the next morning, on the same land)
        foreach (var f in fallen) if (f.village == id) { f.restore = -1f; f.hours = hours; f.wait = wait >= 0 ? wait : (atm != null ? Mathf.Repeat(DotMapAtmosphere.ModelSunrise - atm.SunHour, 24f) : 0f); Push(); return; }
        Init(); if (mask == null) return;
        int slot = FreeSlot();
        // the ruin starts the next morning (user choice: not the night it fell)
        if (wait < 0) wait = atm != null ? Mathf.Repeat(DotMapAtmosphere.ModelSunrise - atm.SunHour, 24f) : 0f;
        var nf = new Fallen { village = id, slot = slot, hours = hours, wait = wait, place = v };
        fallen.Add(nf);
        Paint(nf);
        Apply();
    }
    bool SlotUsed(int s) { foreach (var f in fallen) if (f.slot == s) return true; return false; }
    bool SpreadAll(Fallen f) { return f.restore < 0 && f.hours - f.wait >= Mathf.Max(1f, spreadDays * 24f); }
    // a slot of its own (2..31); all taken: the one spread farthest gives its up and is shown whole (or, with every slot
    // coming back, the one nearest back is back at once)
    int FreeSlot()
    {
        for (int s = 2; s < 32; s++) if (!SlotUsed(s)) return s;
        Fallen best = null;
        foreach (var f in fallen) if (f.slot != Done && f.restore < 0 && (best == null || Spread(f) > Spread(best))) best = f;
        if (best != null) { int s = best.slot; ToDone(best); return s; }
        foreach (var f in fallen) if (f.slot != Done && (best == null || f.restore > best.restore)) best = f;
        int bs = best.slot; ClearVillage(best); fallen.Remove(best); return bs;
    }
    void SetSlot(Fallen f, int slot)
    {
        f.slot = slot; ushort k = Key(f);
        foreach (int i in f.px) if (owner[i] == k) maskPx[i].a = (byte)slot;
    }
    void ToDone(Fallen f) { SetSlot(f, Done); }
    // a village all come back: its pixels free, then the other fallen villages take what of it is theirs
    void ClearVillage(Fallen f)
    {
        if (maskPx == null) return;
        ushort k = Key(f);
        foreach (int i in f.px) if (owner[i] == k) { maskPx[i] = new Color32(0, 0, 0, 0); owner[i] = 0; }
        f.px.Clear();
        foreach (var o in fallen) if (o != f && o.place != null) Paint(o);
    }
    // the feet (as the shader reads them, 3x3) of every building of a village still standing, other than `v`
    readonly HashSet<int> standingFeet = new HashSet<int>();
    void StandingFeet(DotMapVillage v)
    {
        standingFeet.Clear();
        foreach (var p in GetComponentsInChildren<DotMapVillage>(true))
        {
            if (p == v || p.kind == DotMapVillage.Kind.Mine) continue;
            int id = p.kind == DotMapVillage.Kind.Castle ? -1 : p.number; bool down = false;
            foreach (var f in fallen) if (f.village == id) down = true;
            if (down) continue;
            foreach (var b in p.buildings) if (b != null) foreach (int ti in FootPixels(b)) standingFeet.Add(ti);
        }
    }
    // each building reads the mask where its foot lands after the vertex colour's 8 bits (DotMapLayers.FootColor: foot /
    // map size in a byte, the shader floor(col * size)): a few px off on a big map. That pixel and the 8 round it.
    IEnumerable<int> FootPixels(DotMapObject b)
    {
        float fx = b.foot.x + W / 2f, fy = H / 2f - b.foot.y;
        int qx = Mathf.FloorToInt(Mathf.Clamp(Mathf.RoundToInt(fx * 255f / Mathf.Max(1, W)), 0, 255) / 255f * W);
        int qy = Mathf.FloorToInt(Mathf.Clamp(Mathf.RoundToInt(fy * 255f / Mathf.Max(1, H)), 0, 255) / 255f * H);
        for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
        {
            int x = qx + dx, y = qy + dy; if (x < 0 || y < 0 || x >= W || y >= H) continue;
            yield return (H - 1 - y) * W + x;
        }
    }

    // the village's mask: within its reach (out past its houses like the generator's ruinArea) the land it takes, with a
    // ragged noisy edge; when each pixel turns (by its distance from the nearest building, the houses on the first day);
    // dry through in the inner part, faded further out
    void Paint(Fallen fl)
    {
        var v = fl.place; int slot = fl.slot; ushort key = Key(fl);
        StandingFeet(v);
        var feet = new List<Vector2>();
        foreach (var b in v.buildings) if (b != null) feet.Add(new Vector2(b.foot.x + W / 2f, H / 2f - b.foot.y));
        if (feet.Count == 0) return;
        Vector2 c = Vector2.zero; foreach (var f in feet) c += f; c /= feet.Count;
        float far = 0; foreach (var f in feet) far = Mathf.Max(far, Vector2.Distance(f, c));
        float R = far * 1.1f + 25f;
        int x0 = Mathf.Max(0, Mathf.FloorToInt(c.x - R)), x1 = Mathf.Min(W - 1, Mathf.CeilToInt(c.x + R));
        int y0 = Mathf.Max(0, Mathf.FloorToInt(c.y - R)), y1 = Mathf.Min(H - 1, Mathf.CeilToInt(c.y + R));
        int bw = x1 - x0 + 1, bh = y1 - y0 + 1;
        // distance to the nearest building (two-pass chamfer from the feet)
        var dist = new float[bw * bh]; for (int i = 0; i < dist.Length; i++) dist[i] = 1e9f;
        foreach (var f in feet)
        {
            int fx = Mathf.RoundToInt(f.x) - x0, fy = Mathf.RoundToInt(f.y) - y0;
            for (int dy = -3; dy <= 0; dy++) for (int dx = -2; dx <= 2; dx++)   // the house's own patch
            {
                int px = fx + dx, py = fy + dy; if (px < 0 || py < 0 || px >= bw || py >= bh) continue;
                dist[py * bw + px] = 0;
            }
        }
        const float D1 = 1f, D2 = 1.4142f;
        for (int y = 0; y < bh; y++) for (int x = 0; x < bw; x++)
        {
            int i = y * bw + x; float d = dist[i];
            if (x > 0) d = Mathf.Min(d, dist[i - 1] + D1);
            if (y > 0) { d = Mathf.Min(d, dist[i - bw] + D1); if (x > 0) d = Mathf.Min(d, dist[i - bw - 1] + D2); if (x < bw - 1) d = Mathf.Min(d, dist[i - bw + 1] + D2); }
            dist[i] = d;
        }
        for (int y = bh - 1; y >= 0; y--) for (int x = bw - 1; x >= 0; x--)
        {
            int i = y * bw + x; float d = dist[i];
            if (x < bw - 1) d = Mathf.Min(d, dist[i + 1] + D1);
            if (y < bh - 1) { d = Mathf.Min(d, dist[i + bw] + D1); if (x < bw - 1) d = Mathf.Min(d, dist[i + bw + 1] + D2); if (x > 0) d = Mathf.Min(d, dist[i + bw - 1] + D2); }
            dist[i] = d;
        }
        float dmax = 1; for (int i = 0; i < dist.Length; i++) if (dist[i] < 1e8f) dmax = Mathf.Max(dmax, dist[i]);
        for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
        {
            float d = Vector2.Distance(new Vector2(x, y), c), t = 1 - d / R;
            if (t <= 0) continue;
            // the generator's RuinNear: all of the inner part, patches further out thinning to green
            bool take = t >= 0.35f || Mathf.PerlinNoise(x * 0.09f + 13.7f, y * 0.09f + 4.1f) < t * 2.2f - 0.1f;
            if (!take) continue;
            int ti = (H - 1 - y) * W + x;
            if (owner[ti] != 0) continue;   // another fallen village had it first (or it is already ours)
            if (standingFeet.Contains(ti)) continue;   // (a standing village's building stands there)
            float dh = dist[(y - y0) * bw + (x - x0)];
            // when: the houses first (their own day), then outward by the distance, a ragged front
            float order = dh <= 0 ? 0f : Mathf.Clamp01(   // (its houses the moment it grows light, user choice: a burnt house is a ruin by morning; the land after)
                0.15f + dh / dmax * 0.8f + (Mathf.PerlinNoise(x * 0.06f + 3.3f, y * 0.06f + 8.8f) - 0.5f) * 0.12f);
            byte level = d <= R * 0.65f ? (byte)255 : (byte)128;
            maskPx[ti] = new Color32(0, (byte)Mathf.Clamp(Mathf.RoundToInt(order * 254) + 1, 1, 255), level, (byte)slot);
            owner[ti] = key; fl.px.Add(ti);
        }
        // its buildings' feet as the shader reads them (a few px off on a big map, sometimes outside the ragged edge, so
        // one stayed whole among the ruins), always its own, even where another fallen village's land had them: they turn
        // the moment it grows light
        foreach (var b in v.buildings)
        {
            if (b == null) continue;
            foreach (int ti in FootPixels(b))
            {
                if (owner[ti] != key) fl.px.Add(ti);
                maskPx[ti] = new Color32(0, 1, 255, (byte)slot); owner[ti] = key;
            }
        }
    }
    static float Hash(int x, int y) { unchecked { uint h = (uint)(x * 374761393 + y * 668265263); h = (h ^ (h >> 13)) * 1274126177u; h ^= h >> 16; return (h & 0xFFFF) / 65536f; } }

    void Apply()
    {
        if (mask == null) return;
        mask.SetPixels32(maskPx); mask.Apply(false);
        Push();
    }
    // the globals the Atmosphere shader reads: the mask, how far each slot has spread
    public void Push()
    {
        System.Array.Clear(prog, 0, prog.Length);
        foreach (var f in fallen) { float pr = Prog(f); prog[f.slot] = f.slot == Done ? 2f : f.restore >= 0 && pr <= 0 ? -1f : pr; }
        Shader.SetGlobalFloat("_DM_RuinOn", fallen.Count > 0 && mask != null ? 1 : 0);
        if (mask != null) Shader.SetGlobalTexture("_DM_RuinMask", mask);
        Shader.SetGlobalFloatArray("_DM_RuinProg", prog);
    }

    void Update()
    {
        if (atm == null) atm = GetComponent<DotMapAtmosphere>();
        // game hours go by (the clock's forward steps, a new day wrapping round)
        if (atm != null)
        {
            float h = atm.timeOfDay;
            if (lastHour >= 0) { float d = Mathf.Repeat(h - lastHour, 24f); if (d < 12f) foreach (var f in fallen) { f.hours += d; if (f.restore >= 0) f.restore += d; } }
            lastHour = h;
        }
        // a village all come back: its land is its own again
        for (int i = fallen.Count - 1; i >= 0; i--) if (fallen[i].restore >= restoreDays * 24f) { var f = fallen[i]; fallen.RemoveAt(i); ClearVillage(f); Apply(); }
        // spread all over: shown whole from now on, its slot free for another
        bool moved = false;
        foreach (var f in fallen) if (f.slot != Done && SpreadAll(f)) { ToDone(f); moved = true; }
        if (moved) Apply();
        if (fallen.Count > 0) Push(); else Shader.SetGlobalFloat("_DM_RuinOn", 0);
    }


    // ---- kept with the game (DotMapAppUI): "village hours wait restore from;" ----
    static string R(float v) { return v.ToString("R", System.Globalization.CultureInfo.InvariantCulture); }
    static float P(string v) { return float.Parse(v, System.Globalization.CultureInfo.InvariantCulture); }
    public string SaveState() { var sb = new System.Text.StringBuilder(); foreach (var f in fallen) sb.Append(f.village).Append(' ').Append(R(f.hours)).Append(' ').Append(R(f.wait)).Append(' ').Append(R(f.restore)).Append(' ').Append(R(f.from)).Append(';'); return sb.ToString(); }
    public void LoadState(string s, IList<DotMapVillage> places)
    {
        // (from a clean map: whatever an earlier load left goes first)
        fallen.Clear(); if (maskPx != null) { System.Array.Clear(maskPx, 0, maskPx.Length); System.Array.Clear(owner, 0, owner.Length); Apply(); }
        if (string.IsNullOrEmpty(s)) return;
        foreach (var part in s.Split(';'))
        {
            var f = part.Trim().Split(' '); if (f.Length < 2) continue;
            int id = int.Parse(f[0]); float hrs = float.Parse(f[1], System.Globalization.CultureInfo.InvariantCulture);
            float wt = f.Length > 2 ? float.Parse(f[2], System.Globalization.CultureInfo.InvariantCulture) : 0f;
            foreach (var p in places) if (p != null && ((id < 0 && p.kind == DotMapVillage.Kind.Castle) || (id > 0 && p.kind == DotMapVillage.Kind.Village && p.number == id))) Fall(p, hrs, wt);
            if (f.Length > 4) foreach (var x in fallen) if (x.village == id) { x.restore = P(f[3]); x.from = P(f[4]); }
        }
    }

    void OnDestroy()
    {
        Shader.SetGlobalFloat("_DM_RuinOn", 0);
        if (mask != null) { if (Application.isPlaying) Destroy(mask); else DestroyImmediate(mask); }
    }
}
