using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

// Puts a generated map into the scene as objects:
//   Terrain (sprite) -> Roads (sprite, the visible road pixels) -> one GameObject per building (DotMapObject) and the
//   trees merged into one mesh per run in a row (DotMapTrees; MergeTrees off: one GameObject per tree)
//   + Road Network: one invisible GameObject per road/bridge segment (DotMapRoad, drawn in the Scene view).
// Drawn in order they look exactly like the flat map. 1 unit = 1 native map pixel; the map is centred on the root.
// With a material using "DotMap/Atmosphere" and a DotMapAtmosphere on the root, time of day and weather run live.
public static class DotMapLayers
{
    public class Entry
    {
        public int order, angle, variant, x, y, w, h, footX, footY, atlasX, atlasY;
        public string kind, name, group;   // group: manor / house / tree ("" in tables made before it existed)
        public int village;                // the village a building belongs to (1-based; 0 = none or an older table)
        public int row;                    // foot row, set by Build (sortingOrder = 2 * row + 2)
        public float localFootY;           // foot y in the map's local units, set by Build
    }

    // Trees as merged meshes (DotMapTrees) instead of one GameObject each: far fewer objects, the same pixels; the trees
    // can't be moved one by one then. Needs a material (the Atmosphere one); without it trees stay sprites.
    public static bool MergeTrees = true;

    public class Layers
    {
        public Texture2D terrain, terrainSunless, roads, roadsSunless, atlas;   // layer_*.png
        public Texture2D outline;                                               // layer_outline_native.png: the clumps' outline rings (Unity's DotMapCompose)
        public string objectsCsv, roadsCsv;                                     // layer_objects.csv, layer_roads.csv
        public Texture2D cloudTile, waterMask, lightMap;                        // for DotMapAtmosphere (optional)
        public Texture2D objectsOcc, terrainOcc; public string lightsCsv;     // for DotMapLights: live lights (optional, readable)
        public string villagesCsv;                                              // layer_villages.csv: the places' names (optional)
        public Texture2D liveGround, liveInfo, liveRaw; public string liveCsv;   // layer_live_*: for DotMapLiveGround (optional, readable)
    }

    // an object's foot and kind for the Atmosphere shader, in its vertex colour (DotMapRuins turns whole objects by their
    // foot): r, g = the foot / the map size, b = 0.8 building, 0.4 tree, 0 else
    public static Color32 FootColor(Entry e, int mapW, int mapH)
    {
        byte k = e.kind == "building" ? (byte)204 : e.kind == "tree" ? (byte)102 : (byte)0;
        return new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(e.footX * 255f / Mathf.Max(1, mapW)), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(e.footY * 255f / Mathf.Max(1, mapH)), 0, 255), k, 255);
    }

    public static List<Entry> ParseCsv(string csv)
    {
        var list = new List<Entry>();
        foreach (var raw in csv.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("order,")) continue;
            var f = line.Split(',');
            list.Add(new Entry
            {
                order = int.Parse(f[0]), kind = f[1], name = f[2], angle = int.Parse(f[3]), variant = int.Parse(f[4]),
                x = int.Parse(f[5]), y = int.Parse(f[6]), w = int.Parse(f[7]), h = int.Parse(f[8]),
                footX = int.Parse(f[9]), footY = int.Parse(f[10]), atlasX = int.Parse(f[11]), atlasY = int.Parse(f[12]),
                group = f.Length > 13 ? f[13] : "",
                village = f.Length > 14 ? int.Parse(f[14]) : 0,
            });
        }
        list.Sort((a, b) => a.order.CompareTo(b.order));
        return list;
    }

    // Sprite rect of an entry inside the atlas texture (Unity rects start at the bottom).
    public static Rect AtlasRect(Entry e, int atlasHeight) { return new Rect(e.atlasX, atlasHeight - e.atlasY - e.h, e.w, e.h); }

    // World position (bottom-left of the object's box) for a map that is mapW x mapH native px, centred on the parent.
    public static Vector3 BoxPosition(Entry e, int mapW, int mapH) { return new Vector3(e.x - mapW / 2f, mapH / 2f - (e.y + e.h), 0); }

    public static string ObjectName(Entry e)
    {
        string shortName = e.name.Substring(e.name.LastIndexOf('/') + 1);
        return e.kind + "_" + e.order.ToString("00000") + "_" + shortName;
    }

    // The default material for live time and weather (null if the shader is missing, e.g. stripped from a build).
    /// <summary>DotMapLiveGround writes into the terrain, roads, outline, atlas and water mask it gets. A map built from
    /// imported textures (Resources) must give it copies: written into, an asset stays changed in the Editor's memory (after
    /// Play mode too) and the next build would show the old changes. Replaces those textures in L by copies when the map has
    /// the live files and returns the copies (the caller frees them with the map).</summary>
    public static List<Texture2D> LiveCopies(Layers L)
    {
        var made = new List<Texture2D>();
        if (L.liveGround == null || L.liveInfo == null || L.liveRaw == null || L.liveCsv == null) return made;
        Texture2D Copy(Texture2D t)
        {
            if (t == null) return null;
            var c = new Texture2D(t.width, t.height, t.format, t.mipmapCount > 1) { name = t.name, filterMode = t.filterMode, wrapMode = t.wrapMode, hideFlags = HideFlags.DontSave };
            if (t.isReadable) { c.LoadRawTextureData(t.GetRawTextureData<byte>()); c.Apply(false, false); }
            else { c.Apply(false, true); Graphics.CopyTexture(t, c); }
            made.Add(c); return c;
        }
        L.terrain = Copy(L.terrain); L.terrainSunless = Copy(L.terrainSunless); L.roads = Copy(L.roads); L.roadsSunless = Copy(L.roadsSunless);
        L.outline = Copy(L.outline); L.atlas = Copy(L.atlas); L.waterMask = Copy(L.waterMask);
        return made;
    }

    public static Material AtmosphereMaterial()
    {
        var s = Shader.Find("DotMap/Atmosphere");
        return s != null ? new Material(s) { name = "DotMap Atmosphere" } : null;
    }

    // Older call: terrain + objects only.
    public static GameObject Build(Transform parent, Texture2D terrain, Texture2D atlas, string csv, string rootName = "DotMap Objects")
    {
        return Build(parent, new Layers { terrain = terrain, atlas = atlas, objectsCsv = csv }, null, rootName);
    }

    public static GameObject Build(Transform parent, Layers L, Material material, string rootName = "DotMap Map")
    {
        var made = new GameObject[1]; var it = Steps(parent, L, material, rootName, made, false, 0f);
        while (it.MoveNext()) { }
        return made[0];
    }
    /// <summary>The same scene built a little each frame (user: no stop when a new map comes in): run it as a coroutine
    /// (each MoveNext about msPerFrame of work); the root stays inactive, so the map on screen keeps going, and done gets
    /// it at the end, to show it (SetActive) in place of the old one. The heavy parts that need no Unity calls run on
    /// worker threads meanwhile (DotMapLiveGround, DotMapWalkers' land grid).</summary>
    public static IEnumerator BuildStepped(Transform parent, Layers L, Material material, Action<GameObject> done, string rootName = "DotMap Map", float msPerFrame = 6f)
    {
        var made = new GameObject[1]; var it = Steps(parent, L, material, rootName, made, true, msPerFrame);
        while (it.MoveNext()) yield return null;
        done(made[0]);
    }
    static IEnumerator Steps(Transform parent, Layers L, Material material, string rootName, GameObject[] made, bool stepped, float msPerFrame)
    {
        var tw = System.Diagnostics.Stopwatch.StartNew(); var times = new System.Text.StringBuilder();
        void Mark(string what) { times.Append(what).Append(' ').Append(tw.ElapsedMilliseconds).Append(" ms, "); tw.Restart(); }
        var frame = System.Diagnostics.Stopwatch.StartNew();
        bool Due() { return stepped && frame.Elapsed.TotalMilliseconds >= msPerFrame; }
        var root = new GameObject(rootName); made[0] = root;
        if (stepped) root.SetActive(false);   // (hidden until it is whole: no Update, no drawing)
        root.transform.SetParent(parent, false);
        int mapW = L.terrain.width, mapH = L.terrain.height;
        var center = new Vector2(0.5f, 0.5f);

        var tsr = NewSprite(root.transform, "Terrain", Sprite.Create(L.terrain, new Rect(0, 0, mapW, mapH), center, 1f, 0, SpriteMeshType.FullRect), -2, material);
        Ground(tsr, L.terrainSunless ?? L.terrain, 1);
        if (L.roads != null)
        {
            var rsr = NewSprite(root.transform, "Roads", Sprite.Create(L.roads, new Rect(0, 0, mapW, mapH), center, 1f, 0, SpriteMeshType.FullRect), -1, material);
            Ground(rsr, L.roadsSunless ?? L.roads, 2);
        }
        // the outline round every clump of objects: over the ground, under every object (so never inside a clump)
        if (L.outline != null)
        {
            var osr = NewSprite(root.transform, "Outlines", Sprite.Create(L.outline, new Rect(0, 0, mapW, mapH), center, 1f, 0, SpriteMeshType.FullRect), 0, material);
            if (material != null) osr.color = new Color32(0, 0, 0, 255);   // (no foot, no kind: the Atmosphere shader leaves it as it is)
        }

        // Sorting: sortingOrder only goes to 32767, too few for one number per object on a big map (a 2x map has over
        // 22,000). Objects therefore share one number per foot row (2 * row + 2; the odd numbers between are for walkers),
        // and inside a row their draw order is kept by z (later = nearer the camera), which Unity sorts by next.
        var groups = new Dictionary<string, Transform>();
        Transform Group(string kind)
        {
            if (!groups.TryGetValue(kind, out var group))
            {
                var g = new GameObject(kind == "building" ? "Buildings" : kind == "tree" ? "Trees" : kind == "lamp" ? "Lamps" : "Objects");
                g.transform.SetParent(root.transform, false); group = g.transform; groups[kind] = group;
            }
            return group;
        }
        // places: a village's buildings go under its own object (Buildings / Village 01, ...), the castle's pieces under
        // Castle, each mine under Mine 01, ...; a DotMapVillage on each keeps them (names from layer_villages.csv)
        var villages = new Dictionary<string, DotMapVillage>(); var placeList = new List<DotMapVillage>(); int mines = 0;
        DotMapVillage Place(string key, DotMapVillage.Kind kind, int number, string objName)
        {
            if (villages.TryGetValue(key, out var v)) return v;
            var g = new GameObject(objName); g.transform.SetParent(Group("building"), false);
            v = g.AddComponent<DotMapVillage>(); v.kind = kind; v.number = number; villages[key] = v; placeList.Add(v);
            return v;
        }
        DotMapVillage PlaceOf(Entry e)
        {
            if (e.kind != "building") return null;
            if (e.village > 0) return Place("v" + e.village, DotMapVillage.Kind.Village, e.village, "Village " + e.village.ToString("00"));
            if (e.village < 0) return Place("castle", DotMapVillage.Kind.Castle, 0, "Castle");   // the houses outside its gate
            if (e.group == "manor" && e.name.StartsWith("buildings/castle_", System.StringComparison.Ordinal)) return Place("castle", DotMapVillage.Kind.Castle, 0, "Castle");
            if (e.group == "mine") { mines++; return Place("m" + mines, DotMapVillage.Kind.Mine, mines, "Mine " + mines.ToString("00")); }
            return null;
        }
        Transform Parent(Entry e, out DotMapVillage place) { place = PlaceOf(e); return place != null ? place.transform : Group(e.kind); }
        bool merge = MergeTrees && material != null && L.atlas != null;
        DotMapTrees treeData = null; var run = new List<Entry>(); MaterialPropertyBlock block = null;
        // one mesh for the trees waiting in `run` (same row, consecutive in draw order)
        void Flush()
        {
            if (run.Count == 0) return;
            if (treeData == null) treeData = Group("tree").gameObject.AddComponent<DotMapTrees>();
            if (block == null) { block = new MaterialPropertyBlock(); block.SetTexture("_MainTex", L.atlas); block.SetFloat("_Ground", 0); }
            var v = new Vector3[run.Count * 4]; var uv = new Vector2[run.Count * 4]; var tri = new int[run.Count * 6];
            float aw = L.atlas.width, ah = L.atlas.height;
            for (int i = 0; i < run.Count; i++)
            {
                var e = run[i]; var p = BoxPosition(e, mapW, mapH); var r = AtlasRect(e, L.atlas.height);
                v[i * 4] = new Vector3(p.x, p.y); v[i * 4 + 1] = new Vector3(p.x + e.w, p.y); v[i * 4 + 2] = new Vector3(p.x, p.y + e.h); v[i * 4 + 3] = new Vector3(p.x + e.w, p.y + e.h);
                uv[i * 4] = new Vector2(r.xMin / aw, r.yMin / ah); uv[i * 4 + 1] = new Vector2(r.xMax / aw, r.yMin / ah); uv[i * 4 + 2] = new Vector2(r.xMin / aw, r.yMax / ah); uv[i * 4 + 3] = new Vector2(r.xMax / aw, r.yMax / ah);
                tri[i * 6] = i * 4; tri[i * 6 + 1] = i * 4 + 2; tri[i * 6 + 2] = i * 4 + 1; tri[i * 6 + 3] = i * 4 + 1; tri[i * 6 + 4] = i * 4 + 2; tri[i * 6 + 5] = i * 4 + 3;
                treeData.trees.Add(e);
            }
            var mesh = new Mesh { name = "trees row " + run[0].row, hideFlags = HideFlags.DontSave };
            if (v.Length > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            var vc = new Color32[run.Count * 4];   // each tree's foot and kind for the Atmosphere shader (FootColor)
            for (int i = 0; i < run.Count; i++) { var fc = FootColor(run[i], mapW, mapH); vc[i * 4] = vc[i * 4 + 1] = vc[i * 4 + 2] = vc[i * 4 + 3] = fc; }
            mesh.vertices = v; mesh.uv = uv; mesh.colors32 = vc; mesh.triangles = tri;   // triangles draw in this order: later trees on top
            mesh.UploadMeshData(true);
            treeData.meshes.Add(mesh);
            var go = new GameObject("trees_" + run[0].order.ToString("00000") + "_x" + run.Count);
            go.transform.SetParent(treeData.transform, false);
            go.transform.localPosition = new Vector3(0, 0, -run[0].order * 1e-5f);   // between the buildings of its row, like the sprites
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>(); mr.sharedMaterial = material; mr.sortingOrder = run[0].row * 2 + 2;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; mr.receiveShadows = false;
            mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off; mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            mr.SetPropertyBlock(block);
            run.Clear();
        }
        int row = -1, lastFoot = int.MinValue;
        List<Entry> entries;
        if (L.atlas == null || L.objectsCsv == null) entries = new List<Entry>();
        else if (!stepped) entries = ParseCsv(L.objectsCsv);
        else   // (a 4x map's table is several MB: read on a worker meanwhile)
        {
            string csv = L.objectsCsv; var job = System.Threading.Tasks.Task.Run(() => ParseCsv(csv));
            while (!job.IsCompleted) yield return null;
            entries = job.Result; frame.Restart();
        }
        foreach (var e in entries)
            {
                if (Due()) { yield return null; frame.Restart(); }
                if (e.footY != lastFoot) { row++; lastFoot = e.footY; }   // the generator draws top to bottom: rows only go down
                e.row = row; e.localFootY = mapH / 2f - e.footY;
                if (merge && e.kind == "tree")
                {
                    if (run.Count > 0 && run[0].row != row) Flush();
                    run.Add(e); continue;
                }
                Flush();   // a building ends the run: it is drawn between the trees before and after it
                var group = Parent(e, out var place);
                var sp = Sprite.Create(L.atlas, AtlasRect(e, L.atlas.height), Vector2.zero, 1f, 0, SpriteMeshType.FullRect);
                var sr = NewSprite(group, ObjectName(e), sp, row * 2 + 2, material);
                if (material != null) sr.color = FootColor(e, mapW, mapH);   // (the Atmosphere shader reads its foot and kind from it and never shows it; plain sprites would be tinted)
                var pos = BoxPosition(e, mapW, mapH); pos.z = -e.order * 1e-5f;   // same row: the later object is drawn on top
                sr.transform.localPosition = pos;
                var info = sr.gameObject.AddComponent<DotMapObject>();
                info.kind = e.kind; info.spriteName = e.name; info.angle = e.angle; info.order = e.order; info.row = row; info.group = e.group; info.village = e.village;
                if (place != null) place.buildings.Add(info);
                info.foot = new Vector2(e.footX - mapW / 2f, mapH / 2f - e.footY);
                info.boxSize = new Vector2Int(e.w, e.h); info.footInBox = new Vector2Int(e.footX - e.x, e.footY - e.y); info.atlasPos = new Vector2Int(e.atlasX, e.atlasY);
            }
        Flush(); Mark("objects");
        // their names (and which village is the ruin) from layer_villages.csv: kind,number,name,x,y,ruined
        if (L.villagesCsv != null)
            foreach (var raw in L.villagesCsv.Split('\n'))
            {
                string line = raw.Trim(); if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("kind,")) continue;
                var f = line.Split(','); if (f.Length < 3) continue;
                string key = f[0] == "castle" ? "castle" : f[0] == "village" ? "v" + f[1] : f[0] == "mine" ? "m" + f[1] : null;
                if (key != null && villages.TryGetValue(key, out var pl)) { pl.placeName = f[2]; pl.ruined = f.Length > 5 && f[5] == "1"; pl.name = pl.gameObject.name + " " + f[2]; }
            }
        foreach (var v in placeList) v.Refresh();
        var fixedTrees = treeData != null ? treeData.trees : null;

        if (L.roadsCsv != null)
        {
            var net = new GameObject("Road Network").transform; net.SetParent(root.transform, false);
            int k = 0;
            foreach (var raw in L.roadsCsv.Split('\n'))
            {
                if (Due()) { yield return null; frame.Restart(); }
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("type,")) continue;
                var f = line.Split(',');
                float P(int i) => float.Parse(f[i], CultureInfo.InvariantCulture);
                var go = new GameObject((f[0] == "bridge" ? "bridge_" : "road_") + (k++).ToString("000"));
                go.transform.SetParent(net, false);
                var r = go.AddComponent<DotMapRoad>();
                r.bridge = f[0] == "bridge"; r.width = P(5);
                r.start = new Vector2(P(1) - mapW / 2f, mapH / 2f - P(2));
                r.end = new Vector2(P(3) - mapW / 2f, mapH / 2f - P(4));
            }
        }

        Mark("roads");
        if (stepped) { yield return null; frame.Restart(); }
        if (material != null)
        {
            var atm = root.AddComponent<DotMapAtmosphere>();
            atm.cloudTile = L.cloudTile; atm.waterMask = L.waterMask; atm.lightMap = L.lightMap;
            atm.mapSize = new Vector2(mapW, mapH);
            root.AddComponent<DotMapRuins>();   // villages that fall to the monsters turn to ruin (the shader's Ruined)
            // live lights: recomputed in Unity when objects move (falls back to the baked light map without the data)
            if (L.lightsCsv != null && L.objectsOcc != null && L.objectsOcc.isReadable)
            {
                var lights = root.AddComponent<DotMapLights>();
                lights.atmosphere = atm;
                var li = lights.InitSteps(root.GetComponentsInChildren<DotMapObject>(true), L.objectsOcc, L.terrainOcc, L.lightsCsv, mapW, mapH, L.atlas, fixedTrees, !stepped);
                while (li.MoveNext()) yield return null;   // (stepped: while its worker runs)
                frame.Restart();
            }
        }
        Mark("lights");
        if (stepped) { yield return null; frame.Restart(); }
        // shadows, reflections, outlines, forest shade and tree tops follow the objects when they move or hide
        if (material != null && L.liveGround != null && L.liveInfo != null && L.liveRaw != null && L.liveCsv != null && L.liveGround.isReadable && L.liveInfo.isReadable && L.liveRaw.isReadable)
            root.AddComponent<DotMapLiveGround>().Init(L, entries, root.GetComponentsInChildren<DotMapObject>(true));
        Mark("live ground");
        if (stepped) { yield return null; frame.Restart(); }
        // tiny people walking the roads (Play mode)
        var roadObjs = root.GetComponentsInChildren<DotMapRoad>(true);
        if (roadObjs.Length > 0)
        {
            var walkersC = root.AddComponent<DotMapWalkers>();
            foreach (var v in placeList) if (!string.IsNullOrEmpty(v.placeName)) walkersC.reservedNames.Add(v.placeName);   // people never share a place's name
            var wi = walkersC.InitSteps(roadObjs, root.GetComponentsInChildren<DotMapObject>(true), material, L.waterMask, fixedTrees, !stepped);
            while (wi.MoveNext()) yield return null;   // (stepped: while its workers run)
        }
        Mark("walkers"); LastBuildTimes = times.ToString();
    }
    /// <summary>How long the parts of the last Build took, in ms (for checks).</summary>
    public static string LastBuildTimes = "";

    static SpriteRenderer NewSprite(Transform parent, string name, Sprite sprite, int order, Material material)
    {
        var go = new GameObject(name); go.transform.SetParent(parent, false);
        var sr = go.AddComponent<SpriteRenderer>(); sr.sprite = sprite; sr.sortingOrder = order;
        if (material != null) sr.sharedMaterial = material;
        return sr;
    }

    // terrain and roads carry their sun-shadow-free twin for night, rain and lamplight
    static void Ground(SpriteRenderer sr, Texture2D sunless, int ground)
    {
        if (sr.sharedMaterial == null || sr.sharedMaterial.shader.name != "DotMap/Atmosphere") return;
        var b = new MaterialPropertyBlock(); sr.GetPropertyBlock(b);
        b.SetFloat("_Ground", ground);
        if (sunless != null) b.SetTexture("_SunlessTex", sunless);
        sr.SetPropertyBlock(b);
    }
}
