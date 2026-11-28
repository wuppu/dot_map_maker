using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

// Puts a generated map into the scene as objects:
//   Terrain (sprite) -> Roads (sprite, the visible road pixels) -> one GameObject per building and tree (DotMapObject)
//   + Road Network: one invisible GameObject per road/bridge segment (DotMapRoad, drawn in the Scene view).
// Drawn in order they look exactly like the flat map. 1 unit = 1 native map pixel; the map is centred on the root.
// With a material using "DotMap/Atmosphere" and a DotMapAtmosphere on the root, time of day and weather run live.
public static class DotMapLayers
{
    public class Entry
    {
        public int order, angle, variant, x, y, w, h, footX, footY, atlasX, atlasY;
        public string kind, name;
    }

    public class Layers
    {
        public Texture2D terrain, terrainSunless, roads, roadsSunless, atlas;   // layer_*.png
        public string objectsCsv, roadsCsv;                                     // layer_objects.csv, layer_roads.csv
        public Texture2D cloudTile, waterMask, lightMap;                        // for DotMapAtmosphere (optional)
        public Texture2D objectsOcc, terrainOcc; public string lightsCsv;     // for DotMapLights: live lights (optional, readable)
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
        var root = new GameObject(rootName);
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

        // Sorting: sortingOrder only goes to 32767, too few for one number per object on a big map (a 2x map has over
        // 22,000). Objects therefore share one number per foot row (2 * row + 2; the odd numbers between are for walkers),
        // and inside a row their draw order is kept by z (later = nearer the camera), which Unity sorts by next.
        var groups = new Dictionary<string, Transform>();
        int row = -1, lastFoot = int.MinValue;
        if (L.atlas != null && L.objectsCsv != null)
            foreach (var e in ParseCsv(L.objectsCsv))
            {
                if (e.footY != lastFoot) { row++; lastFoot = e.footY; }   // the generator draws top to bottom: rows only go down
                if (!groups.TryGetValue(e.kind, out var group))
                {
                    var g = new GameObject(e.kind == "building" ? "Buildings" : e.kind == "tree" ? "Trees" : "Objects");
                    g.transform.SetParent(root.transform, false); group = g.transform; groups[e.kind] = group;
                }
                var sp = Sprite.Create(L.atlas, AtlasRect(e, L.atlas.height), Vector2.zero, 1f, 0, SpriteMeshType.FullRect);
                var sr = NewSprite(group, ObjectName(e), sp, row * 2 + 2, material);
                var pos = BoxPosition(e, mapW, mapH); pos.z = -e.order * 1e-5f;   // same row: the later object is drawn on top
                sr.transform.localPosition = pos;
                var info = sr.gameObject.AddComponent<DotMapObject>();
                info.kind = e.kind; info.spriteName = e.name; info.angle = e.angle; info.order = e.order; info.row = row;
                info.foot = new Vector2(e.footX - mapW / 2f, mapH / 2f - e.footY);
                info.boxSize = new Vector2Int(e.w, e.h); info.footInBox = new Vector2Int(e.footX - e.x, e.footY - e.y); info.atlasPos = new Vector2Int(e.atlasX, e.atlasY);
            }

        if (L.roadsCsv != null)
        {
            var net = new GameObject("Road Network").transform; net.SetParent(root.transform, false);
            int k = 0;
            foreach (var raw in L.roadsCsv.Split('\n'))
            {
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

        if (material != null)
        {
            var atm = root.AddComponent<DotMapAtmosphere>();
            atm.cloudTile = L.cloudTile; atm.waterMask = L.waterMask; atm.lightMap = L.lightMap;
            atm.mapSize = new Vector2(mapW, mapH);
            // live lights: recomputed in Unity when objects move (falls back to the baked light map without the data)
            if (L.lightsCsv != null && L.objectsOcc != null && L.objectsOcc.isReadable)
            {
                var lights = root.AddComponent<DotMapLights>();
                lights.atmosphere = atm;
                lights.Init(root.GetComponentsInChildren<DotMapObject>(true), L.objectsOcc, L.terrainOcc, L.lightsCsv, mapW, mapH, L.atlas);
            }
        }
        // tiny people walking the roads (Play mode)
        var roadObjs = root.GetComponentsInChildren<DotMapRoad>(true);
        if (roadObjs.Length > 0)
            root.AddComponent<DotMapWalkers>().Init(roadObjs, root.GetComponentsInChildren<DotMapObject>(true), material, L.waterMask);
        return root;
    }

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
