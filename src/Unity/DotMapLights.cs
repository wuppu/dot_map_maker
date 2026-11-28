using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

// Live window lights for a map built by DotMapLayers. The generator's own light code (DotMapMaker.ComputeLightMap) runs
// here again whenever a building or tree moves, appears or disappears, or a DotMapLightOccluder moves: the light map
// follows the scene. With nothing moved it is the exact map the generator baked. DotMapAtmosphere decides how strongly
// it shows (time of day, weather).
[ExecuteAlways]
public class DotMapLights : MonoBehaviour
{
    public bool live = true;
    [Tooltip("다시 계산하는 최소 간격(초). 계산 한 번에 수~수십 ms가 걸려요")] public float minInterval = 0.1f;
    public DotMapAtmosphere atmosphere;

    public Texture2D LightTexture { get; private set; }

    void OnDestroy()   // the texture is not an asset: free it with the map
    {
        if (LightTexture == null) return;
        if (Application.isPlaying) Destroy(LightTexture); else DestroyImmediate(LightTexture);
    }
    public int Recomputes { get; private set; }
    public float LastMs { get; private set; }
    public int SourceCount { get; private set; }

    int mapW = 440, mapH = 450;
    byte[] terrainOcc;
    class Src
    {
        public DotMapObject obj; public Transform tr; public byte[] occ; public bool[] cover; public int w, h;
        public readonly List<double[]> emit = new List<double[]>();   // relative to the foot
        public Vector3 lastPos; public bool lastActive;
    }
    readonly List<Src> srcs = new List<Src>();
    readonly List<double[]> staticEmit = new List<double[]>();      // sources whose building is not in the scene (fully hidden)
    bool dirty = true; float lastTime = -999f;

    static readonly HashSet<DotMapLightOccluder> extra = new HashSet<DotMapLightOccluder>();
    public static void Register(DotMapLightOccluder o) { extra.Add(o); }
    public static void Unregister(DotMapLightOccluder o) { extra.Remove(o); }

    // occ textures: red = tree, green = building (layer_objects_occ.png in the atlas layout, layer_terrain_occ.png)
    static byte Code(Color32 c) { return c.a < 128 ? (byte)0 : c.r > 128 ? (byte)1 : c.g > 128 ? (byte)2 : (byte)0; }

    // atlas (layer_objects_atlas.png, readable) tells which pixels each object covers, so a window hidden behind a
    // tree or another house gives no light; without it the occluder pixels stand in for the cover
    public void Init(DotMapObject[] objects, Texture2D objectsOcc, Texture2D terrainOccTex, string lightsCsv, int w, int h, Texture2D atlas = null)
    {
        mapW = w; mapH = h; srcs.Clear(); staticEmit.Clear();
        terrainOcc = new byte[w * h];
        if (terrainOccTex != null && terrainOccTex.isReadable)
        {
            var tp = terrainOccTex.GetPixels32();
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) terrainOcc[y * w + x] = Code(tp[(h - 1 - y) * w + x]);
        }
        Color32[] ap = null; int aw = 0, ah = 0;
        if (objectsOcc != null && objectsOcc.isReadable) { ap = objectsOcc.GetPixels32(); aw = objectsOcc.width; ah = objectsOcc.height; }
        Color32[] cp = null; int cw = 0, ch = 0;
        if (atlas != null && atlas.isReadable) { cp = atlas.GetPixels32(); cw = atlas.width; ch = atlas.height; }
        var byOrder = new Dictionary<int, Src>();
        foreach (var o in objects)
        {
            var s = new Src { obj = o, tr = o.transform, w = o.boxSize.x, h = o.boxSize.y };
            s.occ = new byte[s.w * s.h]; s.cover = new bool[s.w * s.h];
            for (int y = 0; y < s.h; y++) for (int x = 0; x < s.w; x++)
            {
                int ax = o.atlasPos.x + x, ay = o.atlasPos.y + y;
                if (ap != null && ax < aw && ay < ah) s.occ[y * s.w + x] = Code(ap[(ah - 1 - ay) * aw + ax]);
                s.cover[y * s.w + x] = cp != null && ax < cw && ay < ch ? cp[(ch - 1 - ay) * cw + ax].a >= 128 : s.occ[y * s.w + x] != 0;
            }
            srcs.Add(s); byOrder[o.order] = s;
        }
        srcs.Sort((a, b) => a.obj.order.CompareTo(b.obj.order));   // draw order: later objects cover earlier ones
        SourceCount = 0;
        if (!string.IsNullOrEmpty(lightsCsv))
            foreach (var raw in lightsCsv.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("order,")) continue;
                var f = line.Split(','); double P(int i) => double.Parse(f[i], CultureInfo.InvariantCulture);
                int order = (int)P(0);
                // { kind, x, y, angle, dirx, diry, strength, rx0, ry0, rx1, ry1, owner }
                var e = new[] { P(1), P(2), P(3), P(4), P(5), P(6), P(7), P(8), P(9), P(10), P(11), order };
                if (byOrder.TryGetValue(order, out var s)) s.emit.Add(e);
                else
                {
                    double ox = P(12) - P(2), oy = P(13) - P(3);   // the hidden building's foot, as generated
                    // its building is fully hidden: its visible windows are covered too, only its hidden-wall light stays
                    if (e[0] > 0.5) staticEmit.Add(new[] { e[0], e[1] + ox, e[2] + oy, e[3], e[4], e[5], e[6], e[7] + ox, e[8] + oy, e[9] + ox, e[10] + oy, order });
                }
                SourceCount++;
            }
        if (LightTexture == null || LightTexture.width != w || LightTexture.height != h)
        {
            LightTexture = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "DotMap live lights", hideFlags = HideFlags.DontSave };
        }
        foreach (var s in srcs) { s.lastPos = s.tr.localPosition; s.lastActive = s.tr.gameObject.activeInHierarchy; }
        dirty = true; Recompute();
    }

    void LateUpdate()
    {
        if (!live || terrainOcc == null) return;
        foreach (var s in srcs)
        {
            if (s.tr == null) continue;
            bool act = s.tr.gameObject.activeInHierarchy; var p = s.tr.localPosition;
            if (act != s.lastActive || p != s.lastPos) { s.lastActive = act; s.lastPos = p; dirty = true; }
        }
        foreach (var o in extra)
        {
            if (o == null) continue;
            var sr = o.GetComponent<SpriteRenderer>(); bool act = o.isActiveAndEnabled && sr.enabled;
            if (o.transform.position != o.lastPos || sr.sprite != o.lastSprite || act != o.lastActive) { o.lastPos = o.transform.position; o.lastSprite = sr.sprite; o.lastActive = act; dirty = true; }
        }
        float now = Time.realtimeSinceStartup;
        if (dirty && now - lastTime >= minInterval) Recompute();
    }

    public void MarkDirty() { dirty = true; }

    public void Recompute()
    {
        if (terrainOcc == null) return;
        var t0 = System.Diagnostics.Stopwatch.StartNew();
        int W = mapW, H = mapH;
        var occ = (byte[])terrainOcc.Clone();
        var top = new int[W * H];   // which object shows at each pixel now (draw order; 0 = ground)
        var em = new List<double[]>(staticEmit);
        var placed = new List<double[]>();   // window sources, checked against `top` once every object is in place
        foreach (var s in srcs)
        {
            if (s.tr == null || !s.tr.gameObject.activeInHierarchy) continue;
            var p = s.tr.localPosition;
            int bx = Mathf.RoundToInt(p.x + W / 2f), by = Mathf.RoundToInt(H / 2f - p.y - s.h);   // the box's top-left on the map now
            for (int y = 0; y < s.h; y++)
            {
                int my = by + y; if (my < 0 || my >= H) continue;
                for (int x = 0; x < s.w; x++)
                {
                    int mx = bx + x; if (mx < 0 || mx >= W) continue;
                    int k = y * s.w + x;
                    if (s.cover[k]) { top[my * W + mx] = s.obj.order; occ[my * W + mx] = s.occ[k]; }
                }
            }
            double fx = bx + s.obj.footInBox.x, fy = by + s.obj.footInBox.y;
            foreach (var r in s.emit)
            {
                var e = new[] { r[0], r[1] + fx, r[2] + fy, r[3], r[4], r[5], r[6], r[7] + fx, r[8] + fy, r[9] + fx, r[10] + fy, r[11] };
                if (e[0] < 0.5) placed.Add(e); else em.Add(e);
            }
        }
        // a window pixel covered by an object drawn later (a tree or a house in front) gives no light
        foreach (var e in placed)
        {
            int x = (int)e[1], y = (int)e[2];
            if (x >= 0 && y >= 0 && x < W && y < H && top[y * W + x] == (int)e[11]) em.Add(e);
        }
        foreach (var o in extra) if (o != null && o.isActiveAndEnabled) Rasterize(o, occ, W, H);

        var I = DotMapMaker.ComputeLightMap(W, H, em, occ);
        var px = new Color32[W * H];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            px[(H - 1 - y) * W + x] = new Color32(255, 192, 112, (byte)(int)(I[y * W + x] * 255));   // warm light, alpha = intensity (like lake_map_lights_1x)
        LightTexture.SetPixels32(px); LightTexture.Apply(false);
        if (atmosphere != null) { atmosphere.lightMap = LightTexture; atmosphere.Apply(); }
        dirty = false; lastTime = Time.realtimeSinceStartup; Recomputes++;
        LastMs = (float)t0.Elapsed.TotalMilliseconds;
    }

    // an extra occluder's sprite pixels, in this map's pixel grid
    void Rasterize(DotMapLightOccluder o, byte[] occ, int W, int H)
    {
        var sr = o.GetComponent<SpriteRenderer>(); var sp = sr.sprite; if (sp == null || !sr.enabled) return;
        byte code = o.likeTree ? (byte)1 : (byte)2;
        var b = sr.bounds;
        Vector3 lo = transform.InverseTransformPoint(b.min), hi = transform.InverseTransformPoint(b.max);
        int x0 = Mathf.FloorToInt(Mathf.Min(lo.x, hi.x) + W / 2f), x1 = Mathf.CeilToInt(Mathf.Max(lo.x, hi.x) + W / 2f);
        int y0 = Mathf.FloorToInt(H / 2f - Mathf.Max(lo.y, hi.y)), y1 = Mathf.CeilToInt(H / 2f - Mathf.Min(lo.y, hi.y));
        var tex = sp.texture; bool readable = tex != null && tex.isReadable; var r = sp.textureRect;
        for (int y = Mathf.Max(0, y0); y < Mathf.Min(H, y1); y++)
            for (int x = Mathf.Max(0, x0); x < Mathf.Min(W, x1); x++)
            {
                if (readable)
                {
                    float u = (x + 0.5f - x0) / Mathf.Max(1, x1 - x0), v = 1f - (y + 0.5f - y0) / Mathf.Max(1, y1 - y0);
                    if (sr.flipX) u = 1 - u; if (sr.flipY) v = 1 - v;
                    var c = tex.GetPixel((int)(r.x + u * r.width), (int)(r.y + v * r.height));
                    if (c.a < 0.5f) continue;
                }
                occ[y * W + x] = code;
            }
    }
}
