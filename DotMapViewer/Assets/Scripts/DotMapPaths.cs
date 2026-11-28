using System.IO;
using UnityEngine;

// Where the generator's files are. In the Editor this project sits inside the dot_map_maker repo
// (<repo>/DotMapViewer), so the sprite pack is <repo>/packs/lakeside_village_8dir. A player build reads the pack from
// StreamingAssets/lakeside_village_8dir instead (copy it there before building; desktop players only).
public static class DotMapPaths
{
    public static string RepoRoot => Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));

    public static string PackDir
    {
        get
        {
#if UNITY_EDITOR
            return Path.Combine(RepoRoot, "packs", "lakeside_village_8dir");
#else
            return Path.Combine(Application.streamingAssetsPath, "lakeside_village_8dir");
#endif
        }
    }

    public static string ToneRef => Path.Combine(RepoRoot, "reference", "game_background.png");
    public static string OutDir => Path.Combine(RepoRoot, "out", "unity");   // gitignored, like every build output
}
