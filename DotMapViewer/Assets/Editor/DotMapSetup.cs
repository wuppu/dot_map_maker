using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Builds the viewer scene the first time the project opens, and offers menu items to rebuild it
// and to import another dot_map_maker output folder.
[InitializeOnLoad]
static class DotMapSetup
{
    const string ScenePath = "Assets/Scenes/MapView.unity";
    const string MapsDir = "Assets/Resources/Maps";
    const string DataDir = "Assets/Resources/MapData";
    const string LayersDir = "Assets/Resources/Layers";

    static DotMapSetup() { EditorApplication.delayCall += Ensure; }

    static void Ensure()
    {
        // iOS refuses location without a reason to show the player (the clock's real weather, DotMapRealWeather)
        if (string.IsNullOrEmpty(PlayerSettings.iOS.locationUsageDescription)) PlayerSettings.iOS.locationUsageDescription = "Shows the weather where you are on the clock.";
        // the clock-and-weather app works upright and on its side on phones (the map fills either), and in any window on PC
        if (PlayerSettings.defaultInterfaceOrientation != UIOrientation.AutoRotation) PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
        PlayerSettings.allowedAutorotateToPortrait = true; PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
        PlayerSettings.allowedAutorotateToLandscapeLeft = true; PlayerSettings.allowedAutorotateToLandscapeRight = true;
        if (!PlayerSettings.resizableWindow) PlayerSettings.resizableWindow = true;
        if (Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode) return;
        if (!File.Exists(ScenePath)) { CreateScene(); return; }
        if (EditorSceneManager.GetActiveScene().path == ScenePath) EnsureObjectsView(true);
        if (SessionState.GetBool("dotmap_opened", false)) return;
        SessionState.SetBool("dotmap_opened", true);
        if (EditorSceneManager.GetActiveScene().path != ScenePath) EditorSceneManager.OpenScene(ScenePath);
        EnsureObjectsView(true);
        // the generated maps are not in git (Assets/Resources/Maps etc. are ignored): a fresh clone makes one here
        if (!Directory.Exists(MapsDir) || Directory.GetFiles(MapsDir, "*.png").Length == 0) DotMapGeneratorWindow.GenerateDefault();
    }

    [MenuItem("DotMap/Show map as objects", priority = 1)]
    static void ShowAsObjects()
    {
        EnsureObjectsView(!EditorApplication.isPlaying);
        var ov = Object.FindAnyObjectByType<MapObjectsView>(FindObjectsInactive.Include);
        ov.gameObject.SetActive(true); ov.Rebuild();
        var mv = Object.FindAnyObjectByType<MapViewer>(); if (mv != null) { mv.objectsMode = true; mv.index = 0; mv.Refresh(); }
        Selection.activeGameObject = ov.gameObject;
        EditorGUIUtility.PingObject(ov.gameObject);
        Debug.Log("[DotMap] " + ov.ObjectCount + " buildings and trees as objects under 'DotMap Objects'");
    }

    // the scene object that shows the map as buildings and trees (its children are rebuilt, not saved)
    static void EnsureObjectsView(bool save)
    {
        bool changed = false;
        // scenes made before DotMapPixelCamera existed get it on the main camera once
        var cam = Camera.main; if (cam != null && cam.GetComponent<DotMapPixelCamera>() == null) { cam.gameObject.AddComponent<DotMapPixelCamera>(); changed = true; }
        if (Object.FindAnyObjectByType<MapObjectsView>(FindObjectsInactive.Include) == null) { new GameObject("DotMap Objects").AddComponent<MapObjectsView>(); changed = true; }
        if (save && changed) EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene());
    }

    [MenuItem("DotMap/Rebuild viewer scene")]
    public static void CreateScene()
    {
        Directory.CreateDirectory("Assets/Scenes");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
        var cam = camGo.AddComponent<Camera>();
        cam.orthographic = true; cam.orthographicSize = 225;
        cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0.08f, 0.09f, 0.11f);
        cam.allowHDR = false; cam.allowMSAA = false;   // pixel art: neither is needed (DotMapPixelCamera)
        camGo.transform.position = new Vector3(0, 0, -10);
        camGo.AddComponent<DotMapPixelCamera>();   // draw at map resolution, then scale up (lighter on PC and mobile)
        var viewer = new GameObject("MapViewer");
        viewer.AddComponent<SpriteRenderer>();
        viewer.AddComponent<MapViewer>();
        EnsureObjectsView(false);
        EditorSceneManager.SaveScene(scene, ScenePath);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
    }

    public static bool Wanted(string n)
    {
        return n == "lake_map_1x.png" || n == "lake_map_night_preview_1x.png" || n == "lake_map_rain_preview_1x.png"
            || (n.StartsWith("cond_") && n != "cond_grid.png");
    }

    [MenuItem("DotMap/Import map folder...")]
    static void ImportFolder()
    {
        string dir = EditorUtility.OpenFolderPanel("dot_map_maker output folder", EditorPrefs.GetString("dotmap_dir", Path.Combine(DotMapPaths.RepoRoot, "out")), "");
        if (string.IsNullOrEmpty(dir)) return;
        EditorPrefs.SetString("dotmap_dir", dir);
        ImportFrom(dir);
    }

    // copy one dot_map_maker output folder into the viewer (overwrites in place so asset GUIDs stay; drops maps the
    // new folder doesn't have) and show it
    public static int ImportFrom(string dir)
    {
        Directory.CreateDirectory(MapsDir);
        var keep = new System.Collections.Generic.HashSet<string>();
        int n = 0;
        foreach (var f in Directory.GetFiles(dir, "*.png"))
        {
            string name = Path.GetFileName(f);
            if (!Wanted(name)) continue;
            File.Copy(f, Path.Combine(MapsDir, name), true); keep.Add(name); n++;
        }
        foreach (var f in Directory.GetFiles(MapsDir, "*.png"))
            if (!keep.Contains(Path.GetFileName(f))) AssetDatabase.DeleteAsset(f.Replace('\\', '/'));
        // moving-cloud data (cloud tile + water mask)
        Directory.CreateDirectory(DataDir);
        foreach (var name in new[] { "cloud_tile_512.png", "lake_map_water_mask_1x.png" })
        {
            string f = Path.Combine(dir, name);
            if (File.Exists(f)) File.Copy(f, Path.Combine(DataDir, name), true);
            else Debug.LogWarning("[DotMap] " + name + " is missing: clouds will not move");
        }
        // object layers: terrain without objects, the objects' atlas and table (buildings and trees as GameObjects)
        Directory.CreateDirectory(LayersDir);
        foreach (var name in new[] { "layer_terrain_native.png", "layer_terrain_sunless_native.png", "layer_roads_native.png", "layer_roads_sunless_native.png", "layer_outline_native.png",
                                     "layer_objects_atlas.png", "layer_objects.csv", "layer_roads.csv",
                                     "layer_objects_occ.png", "layer_terrain_occ.png", "layer_lights.csv", "layer_villages.csv",
                                     "layer_live_ground.png", "layer_live_info.png", "layer_live_raw.png", "layer_live.csv",
                                     "lake_map_lights_1x.png", "cloud_tile_512.png", "lake_map_water_mask_1x.png" })
        {
            string f = Path.Combine(dir, name);
            if (File.Exists(f)) File.Copy(f, Path.Combine(LayersDir, name), true);
            else Debug.LogWarning("[DotMap] " + name + " is missing: the map can't be shown as objects (build it with the current dot_map_maker)");
        }
        AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);
        var mv = Object.FindAnyObjectByType<MapViewer>(); if (mv != null) mv.Load();
        if (!EditorApplication.isPlaying && EditorSceneManager.GetActiveScene().path == ScenePath) EnsureObjectsView(true);
        var ov = Object.FindAnyObjectByType<MapObjectsView>(FindObjectsInactive.Include); if (ov != null) ov.Rebuild();
        Debug.Log("[DotMap] " + n + " maps imported from " + dir);
        return n;
    }

    // batch check: build the scene and render the first map to a PNG
    public static void CaptureForCheck()
    {
        CreateScene();
        var cam = Camera.main; var viewer = Object.FindAnyObjectByType<MapViewer>(); viewer.Load();
        var rt = new RenderTexture(880, 900, 24); cam.targetTexture = rt; cam.orthographicSize = 225; cam.Render();
        RenderTexture.active = rt; var tex = new Texture2D(880, 900, TextureFormat.RGB24, false); tex.ReadPixels(new Rect(0, 0, 880, 900), 0, 0); tex.Apply();
        string outPath = System.Environment.GetEnvironmentVariable("DOTMAP_CAPTURE") ?? "capture.png";
        File.WriteAllBytes(outPath, tex.EncodeToPNG());
        cam.targetTexture = null; RenderTexture.active = null;
        Debug.Log("[DotMap] captured " + outPath);
        // moving clouds: the same map at two times
        foreach (var t in new[] { 0f, 8f })
        {
            var f = viewer.CloudFrame(0, t);
            if (f == null) { Debug.LogError("[DotMap] clouds did not animate"); break; }
            File.WriteAllBytes(outPath.Replace(".png", "_clouds_" + (int)t + ".png"), f.EncodeToPNG());
        }
    }
}
