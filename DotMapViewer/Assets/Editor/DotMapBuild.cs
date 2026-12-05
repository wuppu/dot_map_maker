using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

// DotMap > Android APK 빌드 (or batch: -executeMethod DotMapBuild.Android): the clock-and-weather app for phones.
//   - copies the sprite pack into Assets/StreamingAssets/lakeside_village_8dir with files.txt (DotMapPaths unpacks it
//     on the phone so the settings window can make new maps), gitignored
//   - 64-bit ARM (IL2CPP), turns with the phone (portrait and landscape), named "Dot Map Clock"
//   - leaves the flat condition shots of Resources/Maps out of the build (put back afterwards): the app uses objects
//   - writes <repo>/out/android/DotMapClock.apk (out/ is gitignored), or DOTMAP_APK_OUT
//   - build from a short path: Windows' 260-character limit breaks Gradle's native step deep inside a temp folder
public static class DotMapBuild
{
    // The map's materials are made at run time with Shader.Find ("DotMap/Atmosphere", Glow, Lantern, Shadow) and no
    // scene asset refers to them, so a player build stripped them: on the phone the map had no live time, weather or
    // lights. They go into Graphics Settings > Always Included Shaders (kept in ProjectSettings).
    public static readonly string[] Shaders = { "DotMap/Atmosphere", "DotMap/Glow", "DotMap/Lantern", "DotMap/Shadow", "DotMap/Highlight", "DotMap/Stain", "DotMap/LightPass", "DotMap/LightSoft", "DotMap/Weather" };
    public static void IncludeShaders()
    {
        var gs = AssetDatabase.LoadAssetAtPath<UnityEngine.Rendering.GraphicsSettings>("ProjectSettings/GraphicsSettings.asset");
        if (gs == null) return;
        var so = new SerializedObject(gs); var list = so.FindProperty("m_AlwaysIncludedShaders"); bool changed = false;
        foreach (var name in Shaders)
        {
            var sh = Shader.Find(name); if (sh == null) { Debug.LogWarning("[DotMapBuild] shader not found: " + name); continue; }
            bool has = false; for (int i = 0; i < list.arraySize; i++) if (list.GetArrayElementAtIndex(i).objectReferenceValue == sh) has = true;
            if (has) continue;
            list.InsertArrayElementAtIndex(list.arraySize); list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = sh; changed = true;
        }
        if (changed) { so.ApplyModifiedProperties(); AssetDatabase.SaveAssets(); Debug.Log("[DotMapBuild] DotMap shaders added to Always Included Shaders"); }
    }

    [MenuItem("DotMap/Android APK 빌드", priority = 40)]
    public static void Android()
    {
        string repo = DotMapPaths.RepoRoot, pack = Path.Combine(repo, "packs", DotMapPaths.PackName);
        if (!Directory.Exists(pack)) { Debug.LogError("[DotMap] sprite pack not found: " + pack); if (Application.isBatchMode) EditorApplication.Exit(1); return; }

        // the pack into StreamingAssets, with a list of its files
        string sa = Path.Combine(Application.dataPath, "StreamingAssets", DotMapPaths.PackName);
        if (Directory.Exists(sa)) Directory.Delete(sa, true);
        var files = Directory.GetFiles(pack, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".md")).ToArray();
        var list = new System.Text.StringBuilder();
        list.Append("# build ").Append(System.DateTime.UtcNow.Ticks).Append('\n');   // a new stamp each build: the phone unpacks the pack again even when only a file's contents changed
        foreach (var f in files)
        {
            string rel = f.Substring(pack.Length + 1).Replace('\\', '/');
            string dst = Path.Combine(sa, rel); Directory.CreateDirectory(Path.GetDirectoryName(dst)); File.Copy(f, dst, true);
            list.Append(rel).Append('\n');
        }
        File.WriteAllText(Path.Combine(sa, "files.txt"), list.ToString());
        AssetDatabase.Refresh();

        IncludeShaders();

        // phone settings
        PlayerSettings.productName = "Dot Map Clock";
        PlayerSettings.SetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.Android, "com.dotmapmaker.clock");
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
        PlayerSettings.allowedAutorotateToPortrait = true; PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
        PlayerSettings.allowedAutorotateToLandscapeLeft = true; PlayerSettings.allowedAutorotateToLandscapeRight = true;
        if (string.IsNullOrEmpty(PlayerSettings.iOS.locationUsageDescription)) PlayerSettings.iOS.locationUsageDescription = "Shows the weather where you are on the clock.";
        EditorUserBuildSettings.buildAppBundle = false;   // an .apk to install directly

        // where the .apk goes: DOTMAP_APK_OUT (a build copy writes into the real repo), else <repo>/out/android
        string outDir = System.Environment.GetEnvironmentVariable("DOTMAP_APK_OUT");
        if (string.IsNullOrEmpty(outDir)) outDir = Path.Combine(repo, "out", "android");
        Directory.CreateDirectory(outDir);
        string apk = Path.Combine(outDir, "DotMapClock.apk");
        var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
        if (scenes.Length == 0) scenes = new[] { "Assets/Scenes/MapView.unity" };

        // the app shows the map as objects: the flat condition shots and previews in Resources/Maps (19 full-size
        // images, over 200 MB for a 2x map) stay out of the phone build; they are set aside and put back afterwards
        string maps = Path.Combine(Application.dataPath, "Resources", "Maps"), hold = Path.Combine(Application.dataPath, "..", "Library", "DotMapBuildHold");
        var held = new System.Collections.Generic.List<string>();
        if (Directory.Exists(maps))
        {
            Directory.CreateDirectory(hold);
            foreach (var f in Directory.GetFiles(maps, "*.png"))
            {
                string n = Path.GetFileName(f); if (n == "lake_map_1x.png") continue;
                File.Move(f, Path.Combine(hold, n)); if (File.Exists(f + ".meta")) File.Move(f + ".meta", Path.Combine(hold, n + ".meta"));
                held.Add(n);
            }
            AssetDatabase.Refresh();
        }
        BuildReport report;
        try { report = BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes = scenes, locationPathName = apk, target = BuildTarget.Android, options = BuildOptions.None }); }
        finally
        {
            foreach (var n in held)
            {
                File.Move(Path.Combine(hold, n), Path.Combine(maps, n));
                if (File.Exists(Path.Combine(hold, n + ".meta"))) File.Move(Path.Combine(hold, n + ".meta"), Path.Combine(maps, n + ".meta"));
            }
            if (held.Count > 0) AssetDatabase.Refresh();
        }
        var sum = report.summary;
        Debug.Log("[DotMapBuild] " + sum.result + ": " + apk + " (" + (sum.totalSize / 1048576.0).ToString("0.0") + " MB, " + sum.totalTime.TotalSeconds.ToString("0") + " s, " + sum.totalErrors + " errors)");
        if (Application.isBatchMode) EditorApplication.Exit(sum.result == BuildResult.Succeeded ? 0 : 1);
    }
}
