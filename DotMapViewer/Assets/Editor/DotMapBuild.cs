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
// DotMap > Windows 빌드 (or batch: -buildTarget Win64 -executeMethod DotMapBuild.Windows): the same app for another PC.
//   - the pack in StreamingAssets as above (a desktop player reads it in place), the condition shots left out
//   - 64-bit Windows (Mono), named "Dot Map Clock" (its saved map and settings go to LocalLow/DefaultCompany/Dot Map Clock),
//     running on in the background (another window in front, or minimized)
//   - writes <repo>/out/windows/DotMapClock/DotMapClock.exe (copy or zip the whole folder), or DOTMAP_WIN_OUT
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

    // the pack into StreamingAssets, with a list of its files; false if the pack is missing
    static bool CopyPack(string repo)
    {
        string pack = Path.Combine(repo, "packs", DotMapPaths.PackName);
        if (!Directory.Exists(pack)) { Debug.LogError("[DotMap] sprite pack not found: " + pack); if (Application.isBatchMode) EditorApplication.Exit(1); return false; }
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
        return true;
    }

    // the app shows the map as objects: the flat condition shots and previews in Resources/Maps (19 full-size images,
    // over 200 MB for a 2x map) stay out of a player build; they are set aside and put back afterwards
    static BuildReport BuildWithoutShots(string path, BuildTarget target)
    {
        var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
        if (scenes.Length == 0) scenes = new[] { "Assets/Scenes/MapView.unity" };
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
        try { return BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes = scenes, locationPathName = path, target = target, options = BuildOptions.None }); }
        finally
        {
            foreach (var n in held)
            {
                File.Move(Path.Combine(hold, n), Path.Combine(maps, n));
                if (File.Exists(Path.Combine(hold, n + ".meta"))) File.Move(Path.Combine(hold, n + ".meta"), Path.Combine(maps, n + ".meta"));
            }
            if (held.Count > 0) AssetDatabase.Refresh();
        }
    }

    static void Report(BuildReport report, string path)
    {
        var sum = report.summary;
        Debug.Log("[DotMapBuild] " + sum.result + ": " + path + " (" + (sum.totalSize / 1048576.0).ToString("0.0") + " MB, " + sum.totalTime.TotalSeconds.ToString("0") + " s, " + sum.totalErrors + " errors)");
        if (Application.isBatchMode) EditorApplication.Exit(sum.result == BuildResult.Succeeded ? 0 : 1);
    }

    [MenuItem("DotMap/Android APK 빌드", priority = 40)]
    public static void Android()
    {
        string repo = DotMapPaths.RepoRoot;
        if (!CopyPack(repo)) return;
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
        Report(BuildWithoutShots(apk, BuildTarget.Android), apk);
    }

    [MenuItem("DotMap/Windows 빌드", priority = 41)]
    public static void Windows()
    {
        string repo = DotMapPaths.RepoRoot;
        if (!CopyPack(repo)) return;
        IncludeShaders();
        string name0 = PlayerSettings.productName;
        PlayerSettings.productName = "Dot Map Clock";   // (put back afterwards: the Editor's own players keep their name)
        // a clock on the desk keeps going with another window in front (user choice): without this a PC player stops
        // whenever it loses focus (no time, weather, people or music) and catches up only when clicked again
        bool bg0 = PlayerSettings.runInBackground;
        PlayerSettings.runInBackground = true;
        string outDir = System.Environment.GetEnvironmentVariable("DOTMAP_WIN_OUT");
        if (string.IsNullOrEmpty(outDir)) outDir = Path.Combine(repo, "out", "windows", "DotMapClock");
        if (File.Exists(Path.Combine(outDir, "DotMapClock.exe"))) Directory.Delete(outDir, true);   // a clean folder to hand over (only an earlier build of it)
        Directory.CreateDirectory(outDir);
        string exe = Path.Combine(outDir, "DotMapClock.exe");
        BuildReport report;
        try { report = BuildWithoutShots(exe, BuildTarget.StandaloneWindows64); }
        finally { PlayerSettings.productName = name0; PlayerSettings.runInBackground = bg0; }
        // Unity's debug symbols for crash reports are not part of the app
        foreach (var d in Directory.GetDirectories(outDir, "*DoNotShip*")) Directory.Delete(d, true);
        Report(report, exe);
    }
}
