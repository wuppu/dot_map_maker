using System;
using System.Collections.Generic;
using UnityEngine;

// Puts a generated map into the scene as objects: one terrain sprite plus one GameObject per building and tree, built
// from layer_terrain_native.png, layer_objects_atlas.png and layer_objects.csv. Drawn in order, they look exactly like
// the flat map. 1 unit = 1 native map pixel; the map is centred on the parent (440x450 units).
public static class DotMapLayers
{
    public class Entry
    {
        public int order, angle, variant, x, y, w, h, footX, footY, atlasX, atlasY;
        public string kind, name;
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

    // Runtime build (creates sprites with Sprite.Create). getSprite lets the Editor pass sprites stored as assets instead.
    public static GameObject Build(Transform parent, Texture2D terrain, Texture2D atlas, string csv, string rootName = "DotMap Objects",
                                   Func<Entry, Sprite> getSprite = null, Sprite terrainSprite = null)
    {
        var root = new GameObject(rootName);
        root.transform.SetParent(parent, false);
        int mapW = terrain.width, mapH = terrain.height;

        var tGo = new GameObject("Terrain");
        tGo.transform.SetParent(root.transform, false);
        var tsr = tGo.AddComponent<SpriteRenderer>();
        tsr.sprite = terrainSprite != null ? terrainSprite
            : Sprite.Create(terrain, new Rect(0, 0, mapW, mapH), new Vector2(0.5f, 0.5f), 1f, 0, SpriteMeshType.FullRect);
        tsr.sortingOrder = -1;

        var groups = new Dictionary<string, Transform>();
        foreach (var e in ParseCsv(csv))
        {
            if (!groups.TryGetValue(e.kind, out var group))
            {
                var g = new GameObject(e.kind == "building" ? "Buildings" : e.kind == "tree" ? "Trees" : "Objects");
                g.transform.SetParent(root.transform, false); group = g.transform; groups[e.kind] = group;
            }
            var go = new GameObject(ObjectName(e));
            go.transform.SetParent(group, false);
            go.transform.localPosition = BoxPosition(e, mapW, mapH);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = getSprite != null ? getSprite(e)
                : Sprite.Create(atlas, AtlasRect(e, atlas.height), Vector2.zero, 1f, 0, SpriteMeshType.FullRect);
            sr.sortingOrder = e.order;   // the generator's draw order: the composite looks exactly like the flat map
            var info = go.AddComponent<DotMapObject>();
            info.kind = e.kind; info.spriteName = e.name; info.angle = e.angle; info.order = e.order;
            info.foot = new Vector2(e.footX - mapW / 2f, mapH / 2f - e.footY);
        }
        return root;
    }
}
