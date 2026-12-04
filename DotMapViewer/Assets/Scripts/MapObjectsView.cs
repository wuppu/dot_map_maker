using UnityEngine;

// Shows the map as objects with live time and weather: Terrain + Roads sprites, one GameObject per building and tree,
// the road network as data objects, and a DotMapAtmosphere on the root (DotMapLayers). Built from
// Assets/Resources/Layers (imported by DotMap > Generator / Import). Children are rebuilt whenever this is enabled and
// are not saved with the scene, so the scene file stays small; they still show in the Hierarchy to select and inspect.
[ExecuteAlways]
public class MapObjectsView : MonoBehaviour
{
    GameObject root;
    Material material;
    public int ObjectCount { get; private set; }
    public int RoadCount { get; private set; }
    public DotMapAtmosphere Atmosphere { get; private set; }

    // kept across rebuilds (a new map keeps the current time and weather)
    float keepTime = 12f; bool keepFlow; DotMapAtmosphere.Weather keepWeather;

    void OnEnable() { Rebuild(); }
    void OnDisable() { Clear(); }
    void OnDestroy()   // the material is made here, not an asset: free it with the view
    {
        Clear();
        if (material != null) { if (Application.isPlaying) Destroy(material); else DestroyImmediate(material); material = null; }
    }

    public void Rebuild()
    {
        T Load<T>(string n) where T : Object { return Resources.Load<T>("Layers/" + n); }
        var L = new DotMapLayers.Layers
        {
            terrain = Load<Texture2D>("layer_terrain_native"), terrainSunless = Load<Texture2D>("layer_terrain_sunless_native"),
            roads = Load<Texture2D>("layer_roads_native"), roadsSunless = Load<Texture2D>("layer_roads_sunless_native"), outline = Load<Texture2D>("layer_outline_native"),
            atlas = Load<Texture2D>("layer_objects_atlas"),
            objectsCsv = Load<TextAsset>("layer_objects")?.text, roadsCsv = Load<TextAsset>("layer_roads")?.text,
            cloudTile = Load<Texture2D>("cloud_tile_512"), waterMask = Load<Texture2D>("lake_map_water_mask_1x"), lightMap = Load<Texture2D>("lake_map_lights_1x"),
            objectsOcc = Load<Texture2D>("layer_objects_occ"), terrainOcc = Load<Texture2D>("layer_terrain_occ"), lightsCsv = Load<TextAsset>("layer_lights")?.text, villagesCsv = Load<TextAsset>("layer_villages")?.text,
            liveGround = Load<Texture2D>("layer_live_ground"), liveInfo = Load<Texture2D>("layer_live_info"), liveRaw = Load<Texture2D>("layer_live_raw"), liveCsv = Load<TextAsset>("layer_live")?.text,
        };
        if (L.terrain == null || L.atlas == null || L.objectsCsv == null) { Clear(); return; }
        Use(L, true);
    }
    // copies of imported textures the live ground writes into (DotMapLayers.LiveCopies), freed with the map
    readonly System.Collections.Generic.List<Texture2D> copies = new System.Collections.Generic.List<Texture2D>();

    // build from a map made in memory (Play mode)
    public void Use(DotMapLayers.Layers L) { Use(L, false); }
    void Use(DotMapLayers.Layers L, bool assets)
    {
        Clear();
        if (assets) copies.AddRange(DotMapLayers.LiveCopies(L));
        if (material == null) material = DotMapLayers.AtmosphereMaterial();
        if (material != null) material.hideFlags = HideFlags.DontSave;
        root = DotMapLayers.Build(transform, L, material);
        Shown();
    }
    /// <summary>Build from a map made in memory a little each frame (Play mode; a coroutine, see
    /// DotMapLayers.BuildStepped): the map on screen stays until the new one is whole, then the two swap at once.</summary>
    public System.Collections.IEnumerator UseStepped(DotMapLayers.Layers L)
    {
        if (material == null) material = DotMapLayers.AtmosphereMaterial();
        if (material != null) material.hideFlags = HideFlags.DontSave;
        GameObject made = null;
        var it = DotMapLayers.BuildStepped(transform, L, material, g => made = g);
        while (it.MoveNext()) yield return null;
        Clear(made);   // the old map goes (its time and weather are kept for the new one)
        root = made;
        Shown();
    }
    // the map just built (root) on screen
    void Shown()
    {
        SetDontSave(root.transform);
        root.SetActive(visible);
        ObjectCount = root.GetComponentsInChildren<DotMapObject>(true).Length;
        var trees = root.GetComponentInChildren<DotMapTrees>(true); if (trees != null) ObjectCount += trees.Count;
        RoadCount = root.GetComponentsInChildren<DotMapRoad>(true).Length;
        Atmosphere = root.GetComponent<DotMapAtmosphere>();
        if (Atmosphere != null) { Atmosphere.timeOfDay = keepTime; Atmosphere.timeFlows = keepFlow; Atmosphere.weather = keepWeather; Atmosphere.dayLengthSeconds = 120f; }
        var viewer = FindAnyObjectByType<MapViewer>(); if (viewer != null) viewer.Refresh();
    }

    bool visible = true;
    // hide or show the objects without rebuilding them (the viewer shows them for the day map only)
    public void SetVisible(bool on) { visible = on; if (root != null) root.SetActive(on); if (!on) Shader.SetGlobalFloat("_DM_On", 0); }

    static void SetDontSave(Transform t)
    {
        t.gameObject.hideFlags = HideFlags.DontSave;
        foreach (Transform c in t) SetDontSave(c);
    }

    void Clear() { Clear(null); }
    // every map under the view but keep (a map being built a little each frame, or just built)
    void Clear(GameObject keep)
    {
        if (Atmosphere != null) { keepTime = Atmosphere.timeOfDay; keepFlow = Atmosphere.timeFlows; keepWeather = Atmosphere.weather; }
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            var c = transform.GetChild(i).gameObject; if (c == keep) continue;
            // the sprites were made with Sprite.Create (not assets): free them with their objects
            foreach (var r in c.GetComponentsInChildren<SpriteRenderer>(true))
                if (r.sprite != null) { if (Application.isPlaying) Destroy(r.sprite); else DestroyImmediate(r.sprite); }
            foreach (var t in c.GetComponentsInChildren<DotMapTrees>(true)) t.Free();   // the merged tree meshes
            if (Application.isPlaying) Destroy(c); else DestroyImmediate(c);
        }
        foreach (var t in copies) if (t != null) { if (Application.isPlaying) Destroy(t); else DestroyImmediate(t); }
        copies.Clear();
        root = null; ObjectCount = 0; RoadCount = 0; Atmosphere = null;
    }
}
