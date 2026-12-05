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
        // the imported pictures as loaded (Play mode: those the built map no longer uses are let go, see FreeImported)
        var imported = assets && Application.isPlaying ? new[] { L.terrain, L.terrainSunless, L.roads, L.roadsSunless, L.outline, L.atlas, L.waterMask,
                                                                  L.cloudTile, L.lightMap, L.objectsOcc, L.terrainOcc, L.liveGround, L.liveInfo, L.liveRaw } : null;
        if (assets) copies.AddRange(DotMapLayers.LiveCopies(L));
        if (material == null) material = DotMapLayers.AtmosphereMaterial();
        if (material != null) material.hideFlags = HideFlags.DontSave;
        root = DotMapLayers.Build(transform, L, material);
        if (imported != null) FreeImported(imported, L);
        Shown();
    }
    // Memory (Play mode, a map built from Resources/Layers): the built map has read what it needs, as a map made in Play
    // has (MapViewer drops those CPU copies the same way). The imported pictures it no longer uses go at once
    // (Resources.UnloadAsset: the originals of the live ground's copies, the occluders and layer_live_*, which only the
    // build reads); the copies keep their GPU picture only (the live ground writes them on the GPU); the ones still drawn
    // straight from the import (cloud tile, light map) go when this map does (ReleaseAssets). Measured on PC: see CLAUDE.md.
    readonly System.Collections.Generic.List<Texture2D> heldAssets = new System.Collections.Generic.List<Texture2D>();
    void FreeImported(Texture2D[] imported, DotMapLayers.Layers L)
    {
        var used = new System.Collections.Generic.HashSet<Texture2D> { L.terrain, L.terrainSunless, L.roads, L.roadsSunless, L.outline, L.atlas, L.waterMask, L.cloudTile, L.lightMap };
        var done = new System.Collections.Generic.HashSet<Texture2D>();
        foreach (var t in imported)
        {
            if (t == null || !done.Add(t)) continue;
            if (used.Contains(t)) heldAssets.Add(t); else Resources.UnloadAsset(t);
        }
        DotMapUnity.DropCpuCopies(copies);
    }
    // the imported pictures the map on screen still draws, let go with it (Play mode)
    void ReleaseAssets()
    {
        if (Application.isPlaying) foreach (var t in heldAssets) if (t != null) Resources.UnloadAsset(t);
        heldAssets.Clear();
    }
    /// <summary>Build from a map made in memory a little each frame (Play mode; a coroutine, see
    /// DotMapLayers.BuildStepped): the map on screen stays until the new one is whole, then the two swap at once.</summary>
    public System.Collections.IEnumerator UseStepped(DotMapLayers.Layers L)
    {
        // the new map gets a material of its own: the old one's is switched off to hide it at once (Retire)
        if (root != null && material != null) { retiredMats.Add(material); material = null; }
        if (material == null) material = DotMapLayers.AtmosphereMaterial();
        if (material != null) material.hideFlags = HideFlags.DontSave;
        GameObject made = null;
        var it = DotMapLayers.BuildStepped(transform, L, material, g => made = g);
        while (it.MoveNext()) yield return null;
        Retire(made);   // the old map goes (its time and weather are kept for the new one): hidden now, destroyed bit by bit
        root = made;
        Shown();
    }

    // An old map put away by a swap: hidden at once, then switched off and destroyed a little each frame (Update).
    // Measured at 4x (16.7k objects): deactivating it took about 20 ms, destroying 18, freeing the merged tree meshes
    // 28 and its people 20-35, all in the frame of the swap. Now that frame only switches its material off (every
    // sprite and tree mesh of the map draws with it, the people out too), hides what draws with other materials (the
    // people's parts, monsters, fires: DotMapWalkers.Retire) and removes the root's scripts but the walkers' (as a
    // destroy would: atmosphere, ruins, lights, live ground); later frames deactivate it group by group (cheaper than
    // one by one) and destroy it from the leaves up
    readonly System.Collections.Generic.List<GameObject> hiding = new System.Collections.Generic.List<GameObject>();
    readonly System.Collections.Generic.List<Transform> dying = new System.Collections.Generic.List<Transform>();
    readonly System.Collections.Generic.List<Material> retiredMats = new System.Collections.Generic.List<Material>();
    int hidingAt, dyingAt;
    const int HidePerFrame = 2000, DestroyPerFrame = 500;   // about 2 and 3-6 ms at 4x (Editor, destroyed at once)
    void Retire(GameObject keep)
    {
        if (Atmosphere != null) { keepTime = Atmosphere.timeOfDay; keepFlow = Atmosphere.timeFlows; keepWeather = Atmosphere.weather; }
        foreach (var m in retiredMats) if (m != null) m.SetShaderPassEnabled("Always", false);   // (the Atmosphere shader's one pass)
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            var c = transform.GetChild(i).gameObject; if (c == keep) continue;
            var walkers = c.GetComponent<DotMapWalkers>(); if (walkers != null) walkers.Retire();
            foreach (var b in c.GetComponents<MonoBehaviour>()) if (b != walkers) { if (Application.isPlaying) Destroy(b); else DestroyImmediate(b); }
            foreach (Transform g in c.transform) foreach (Transform gg in g) hiding.Add(gg.gameObject);
            var all = c.GetComponentsInChildren<Transform>(true);   // (a parent before its children: taken from the end)
            for (int k = all.Length - 1; k >= 0; k--) dying.Add(all[k]);
        }
        foreach (var t in copies) if (t != null) { if (Application.isPlaying) Destroy(t); else DestroyImmediate(t); }
        copies.Clear();
        ReleaseAssets();
        root = null; ObjectCount = 0; RoadCount = 0; Atmosphere = null;
    }
    void Update() { if (dying.Count > 0) DestroyDying(HidePerFrame, DestroyPerFrame); }
    void DestroyDying(int hideMost, int most)
    {
        for (int n = 0; hidingAt < hiding.Count && n < hideMost; hidingAt++, n++) if (hiding[hidingAt] != null) hiding[hidingAt].SetActive(false);
        if (hidingAt < hiding.Count) return;
        for (int n = 0; dyingAt < dying.Count && n < most; dyingAt++)
        {
            var t = dying[dyingAt]; if (t == null) continue;   // (gone with its owner already, e.g. a walker)
            var go = t.gameObject;
            // the sprites (Sprite.Create) and the merged trees' meshes are not assets: freed with their objects, each
            // tree mesh with its own run (DotMapTrees.Free all at once took 28 ms at 4x)
            var r = go.GetComponent<SpriteRenderer>();
            if (r != null && r.sprite != null) { if (Application.isPlaying) Destroy(r.sprite); else DestroyImmediate(r.sprite); }
            var mf = go.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null && go.GetComponentInParent<DotMapTrees>(true) != null)
            { var m = mf.sharedMesh; mf.sharedMesh = null; if (Application.isPlaying) Destroy(m); else DestroyImmediate(m); n += 3; }   // (a mesh costs about 4 objects)
            var trees = go.GetComponent<DotMapTrees>(); if (trees != null) trees.Free();   // (any left)
            if (Application.isPlaying) Destroy(go); else DestroyImmediate(go);
            n++;
        }
        if (dyingAt < dying.Count) return;
        dying.Clear(); dyingAt = 0; hiding.Clear(); hidingAt = 0;
        foreach (var m in retiredMats) if (m != null) { if (Application.isPlaying) Destroy(m); else DestroyImmediate(m); }
        retiredMats.Clear();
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
        if (dying.Count > 0) DestroyDying(int.MaxValue, int.MaxValue);   // (an old map still going: all of it now)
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
        ReleaseAssets();
        root = null; ObjectCount = 0; RoadCount = 0; Atmosphere = null;
    }
}
