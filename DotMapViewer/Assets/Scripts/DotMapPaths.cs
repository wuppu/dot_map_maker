using System.IO;
using UnityEngine;
using UnityEngine.Networking;

// Where the generator's files are. In the Editor this project sits inside the dot_map_maker repo
// (<repo>/DotMapViewer), so the sprite pack is <repo>/packs/lakeside_village_8dir. A player build carries the pack in
// StreamingAssets/lakeside_village_8dir (DotMapBuild copies it there, with files.txt listing its files). Desktop players
// read it in place; on Android StreamingAssets sits inside the APK, where plain file reads can't reach, so PreparePack
// unpacks it once into persistentDataPath and the generator reads it from there.
public static class DotMapPaths
{
    public const string PackName = "lakeside_village_8dir";
    public static string RepoRoot => Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));

    public static string PackDir
    {
        get
        {
#if UNITY_EDITOR
            return Path.Combine(RepoRoot, "packs", PackName);
#elif UNITY_ANDROID
            return Path.Combine(Application.persistentDataPath, PackName);
#else
            return Path.Combine(Application.streamingAssetsPath, PackName);
#endif
        }
    }

    /// <summary>Make sure the pack can be read from PackDir (Android: unpack it from the APK the first time; elsewhere
    /// nothing to do). Returns false if it isn't there.</summary>
    public static bool PreparePack()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        string dst = PackDir, done = Path.Combine(dst, ".unpacked");
        string list = ReadStreaming(PackName + "/files.txt");
        if (list == null) return Directory.Exists(dst);
        if (File.Exists(done) && File.ReadAllText(done) == list) return true;   // already unpacked (same list, same build stamp: a pack file edited
        // with the same names, e.g. hidden_lights.csv, comes with a new stamp, so it is unpacked again)
        foreach (var raw in list.Split('\n'))
        {
            string rel = raw.Trim(); if (rel.Length == 0 || rel[0] == '#') continue;   // (# build stamp)
            byte[] data = ReadStreamingBytes(PackName + "/" + rel); if (data == null) continue;
            string path = Path.Combine(dst, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, data);
        }
        File.WriteAllText(done, list);
        return true;
#else
        return Directory.Exists(PackDir);
#endif
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    // StreamingAssets on Android is a jar: UnityWebRequest reads it (a short wait on the main thread; the pack is small)
    static byte[] ReadStreamingBytes(string rel)
    {
        using (var req = UnityWebRequest.Get(Application.streamingAssetsPath + "/" + rel))
        {
            var op = req.SendWebRequest();
            while (!op.isDone) { }
            return req.result == UnityWebRequest.Result.Success ? req.downloadHandler.data : null;
        }
    }
    static string ReadStreaming(string rel) { var b = ReadStreamingBytes(rel); return b != null ? System.Text.Encoding.UTF8.GetString(b) : null; }
#endif

    public static string ToneRef => Path.Combine(RepoRoot, "reference", "game_background.png");
    public static string OutDir => Path.Combine(RepoRoot, "out", "unity");   // gitignored, like every build output
}
