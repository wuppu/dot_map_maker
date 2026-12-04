using System;
using System.Collections.Generic;
using UnityEngine;

// Run the generator inside Unity (Editor or a player).
//   var r = DotMapUnity.Generate(new DotMapUnity.Options { seed = 42, randomLayout = true, packDir = ... }, outDir: null,
//                                keep: DotMapUnity.ViewerOutputs);
//   r.textures["lake_map_1x.png"] ...
// Main thread only. The sprite pack must be a real folder: in the Editor any path, in a desktop player for example
// Application.streamingAssetsPath + "/lakeside_village_8dir" (Android/WebGL StreamingAssets are not plain folders).
public static class DotMapUnity
{
    [Serializable]
    public class Options
    {
        public int seed = 7;
        public bool randomLayout = true;      // false: the hand-made layout
        public string villageSize = "medium"; // small / medium / large / xlarge / xxlarge / huge / mixed, or a list "xxlarge,small,small"
        public float villageAmount = 1f;      // how many villages, as a share of the usual number (0.25..1)
        public int villageSeed;               // the villages' own random stream (0: from the seed); the app draws a new one per map
        public bool plaza = true;
        public bool paletteRule = true;
        public bool staticClouds;
        public bool focus;
        public int maxClump = 10;
        public int mapWidth = 880, mapHeight = 900;   // canvas in world px (even, at least 640x360); 880x900 = the default
        public string toneRef;                // optional reference picture for colour matching (-Tone)
        public string packDir;                // sprite pack folder (packs/lakeside_village_8dir)
    }

    public class Result
    {
        public string summary;
        public Dictionary<string, Texture2D> textures;   // file name -> texture, for the outputs `keep` picked
        public Dictionary<string, string> texts;         // file name -> text (layer_objects.csv)
        public double seconds;
    }

    // the object layers: terrain without objects, the objects' atlas and their table (see DotMapLayers)
    public static bool LayerOutputs(string file)
    {
        return file.StartsWith("layer_") || file == "lake_map_lights_1x.png" || file == "cloud_tile_512.png" || file == "lake_map_water_mask_1x.png";
    }

    // the generated pieces DotMapLayers.Build needs (from a Generate result kept with LayerOutputs or ViewerOutputs)
    public static DotMapLayers.Layers LayersFrom(Result r)
    {
        Texture2D T(string n) { r.textures.TryGetValue(n, out var t); return t; }
        string S(string n) { r.texts.TryGetValue(n, out var s); return s; }
        return new DotMapLayers.Layers
        {
            terrain = T("layer_terrain_native.png"), terrainSunless = T("layer_terrain_sunless_native.png"),
            roads = T("layer_roads_native.png"), roadsSunless = T("layer_roads_sunless_native.png"), outline = T("layer_outline_native.png"),
            atlas = T("layer_objects_atlas.png"), objectsCsv = S("layer_objects.csv"), roadsCsv = S("layer_roads.csv"),
            cloudTile = T("cloud_tile_512.png"), waterMask = T("lake_map_water_mask_1x.png"), lightMap = T("lake_map_lights_1x.png"),
            objectsOcc = T("layer_objects_occ.png"), terrainOcc = T("layer_terrain_occ.png"), lightsCsv = S("layer_lights.csv"), villagesCsv = S("layer_villages.csv"),
            liveGround = T("layer_live_ground.png"), liveInfo = T("layer_live_info.png"), liveRaw = T("layer_live_raw.png"), liveCsv = S("layer_live.csv"),
        };
    }

    // what the map viewer uses: base map, night/rain previews, condition shots, lights layer, cloud data and the object layers
    public static bool ViewerOutputs(string file)
    {
        return file == "lake_map_1x.png" || file == "lake_map_night_preview_1x.png" || file == "lake_map_rain_preview_1x.png"
            || file == "lake_map_lights_1x.png" || file == "cloud_tile_512.png" || file == "lake_map_water_mask_1x.png"
            || (file.StartsWith("cond_") && file != "cond_grid.png") || LayerOutputs(file);
    }

    // what the live app needs: the day map (flat fallback and the map size) and the object layers. The night/rain
    // previews and the condition shots are left out (the Atmosphere shader draws time and weather live), and with
    // outDir null they are not even made: at 4x they were 18 of the 29 kept textures.
    public static bool AppOutputs(string file)
    {
        return file == "lake_map_1x.png" || LayerOutputs(file);
    }

    // outDir: write every PNG there (same files as tools/build.ps1), or null to keep results in memory only.
    // With outDir null the preview pictures (3x, night/rain, condition shots) are made only when `keep` takes one.
    public static Result Generate(Options o, string outDir, Func<string, bool> keep)
    {
        if (Running != null) throw new InvalidOperationException("A map is being made in the background already");
        var img = new DotMapImagesUnity { WriteFiles = outDir != null, KeepTexture = keep };
        Setup(o, outDir, keep, img);
        var t0 = DateTime.Now;
        string summary;
        try { summary = DotMapMaker.Build(outDir ?? "dotmap", o.seed); Compose(img, outDir ?? "dotmap"); }
        finally { DotMapMaker.ReleaseState(); DotMapMaker.Images = null; DotMapMaker.Previews = true; }   // nothing of this build stays in memory but its results
        return new Result { summary = summary, textures = img.Textures, texts = img.Texts, seconds = (DateTime.Now - t0).TotalSeconds };
    }

    // ---- in the background: the generator runs on a worker thread, the app keeps drawing ----
    //   var job = DotMapUnity.GenerateAsync(options, DotMapUnity.AppOutputs);
    //   each frame (main thread): if (job.Update()) { use job.result or job.error }
    // Update hands the worker the pictures it loads (Texture2D decoding is main-thread only) and, once the worker is
    // done, makes the kept textures. One build at a time (the generator's state is static). The pixels are the same as
    // Generate's.
    public class Job
    {
        public Result result; public Exception error;
        public string Stage => stage;           // the last pipeline step finished (DotMapMaker.OnStage)
        public bool Finished { get; private set; }
        internal DotMapImagesUnity img; internal volatile bool workerDone, cancelled; internal volatile string stage = "start";
        internal string summary; internal DateTime t0; internal System.Threading.Thread thread;

        // give up: the worker stops at its next picture load (or ends normally); the generator is free once it has
        public void Cancel()
        {
            if (Finished) return;
            cancelled = true; Finished = true; img.Cancel(); img.DropKept();
            error = new OperationCanceledException("map build cancelled");
            lock (runLock) if (workerDone && Running == this) Running = null;
        }

        public bool Update()
        {
            if (Finished) return true;
            img.ServiceLoads();
            if (!workerDone) return false;
            if (error == null && img.MakeNextTexture()) { stage = "textures"; return false; }   // one texture step per frame (fill or upload)
            Finished = true; lock (runLock) Running = null;
            if (error == null)
            {
                result = new Result { summary = summary, textures = img.Textures, texts = img.Texts, seconds = (DateTime.Now - t0).TotalSeconds };
            }
            else img.DropKept();
            return true;
        }
    }
    public static Job Running { get; private set; }
    static readonly object runLock = new object();

    // the outputs the scene build reads on the CPU (DotMapLights: atlas and occluders; DotMapWalkers and the viewer: water
    // mask and cloud tile). Every other kept texture can live on the GPU only; these can drop their copy once the scene
    // is built (DropCpuCopies).
    public static bool CpuNeeded(string file)
    {
        return file == "layer_objects_atlas.png" || file == "layer_objects_occ.png" || file == "layer_terrain_occ.png"
            || file == "lake_map_water_mask_1x.png" || file == "cloud_tile_512.png" || file.StartsWith("layer_live_");
    }
    // the outputs only the scene build reads, on the CPU (DotMapLights: the occluders; DotMapLiveGround: layer_live_*),
    // never drawn: a background build for the app (StayReadable set) doesn't upload them, and DropCpuCopy empties them
    public static bool CpuOnly(string file)
    {
        return file == "layer_objects_occ.png" || file == "layer_terrain_occ.png" || file.StartsWith("layer_live_", StringComparison.Ordinal);
    }
    // let go of the CPU copy of every texture given (once nothing reads them on the CPU any more): about half their
    // memory, on a phone where CPU and GPU share one RAM
    public static void DropCpuCopies(IEnumerable<Texture2D> textures)
    {
        foreach (var t in textures) DropCpuCopy(t);
    }
    // one texture: uploaded once more without its CPU copy; one only the scene build read (CpuOnly) is emptied instead
    // (nothing draws it: no 10-60 ms upload of a picture nobody sees)
    public static void DropCpuCopy(Texture2D t)
    {
        if (t == null || !t.isReadable) return;
        if (CpuOnly(t.name + ".png")) t.Reinitialize(1, 1);
        t.Apply(false, true);
    }

    // the worker's stack. The core has no recursion (its fills and searches keep their own stacks; a 4x map built fine
    // with 1 MB). Mono's first collection after a thread starts stopped every thread for a time that grows fast with
    // the stack's size (measured: 4 MB none, 16 MB 90 ms, 32 MB 300 ms, 64 MB 1-2 s): with 64 MB every MAKE MAP
    // stopped the app for about a second just after it began
    internal static int WorkerStack = 4 << 20;
    public static Job GenerateAsync(Options o, Func<string, bool> keep, Func<string, bool> stayReadable = null, string keepDir = null)
    {
        if (Running != null) throw new InvalidOperationException("A map is being made in the background already");
        var img = new DotMapImagesUnity { WriteFiles = false, KeepTexture = keep, Threaded = true, StayReadable = stayReadable, KeepDir = keepDir,   // keepDir: the kept outputs as files too
            CpuOnly = stayReadable != null ? (Func<string, bool>)CpuOnly : null };
        Setup(o, null, keep, img);
        var job = new Job { img = img, t0 = DateTime.Now };
        DotMapMaker.Prepare();   // the big arrays made here, not by the worker while a frame renders (see Prepare)
        DotMapMaker.OnStage = s => job.stage = s;
        job.thread = new System.Threading.Thread(() =>
        {
            try { job.summary = DotMapMaker.Build("dotmap", o.seed); Compose(img, "dotmap"); job.stage = "compose"; }
            catch (Exception ex) { job.error = ex; }
            finally
            {
                DotMapMaker.ReleaseState(); DotMapMaker.Images = null; DotMapMaker.Previews = true; DotMapMaker.OnStage = null;
                lock (runLock) { job.workerDone = true; if (job.cancelled && Running == job) Running = null; }
            }
        }, WorkerStack) { IsBackground = true, Name = "DotMap generator" };
        Running = job;
        job.thread.Start();
        if (Application.isPlaying)
        {
            var go = new GameObject("DotMap generator (background)") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<DotMapJobPump>().job = job;
        }
        return job;
    }

    // Unity puts the map's layers together itself from whole sprites (user choice; DotMapCompose): the generator's own cut
    // layer pictures are dropped and Unity's take their names. Off: the generator's layers as before.
    public static bool UseCompose = true;
    public static DotMapCompose.Result LastCompose;   // (checks: the composer's result of the last build, when KeepComposeResult)
    public static bool KeepComposeResult;
    static void Compose(DotMapImagesUnity img, string dir)
    {
        var cd = DotMapMaker.LastCompose; DotMapMaker.LastCompose = null;
        if (!UseCompose || cd == null) return;
        var r = DotMapCompose.Run(cd, img.CoreObjectsCsv);
        img.Composing = true;
        try { DotMapCompose.Save(r, img, dir); } finally { img.Composing = false; }
        LastCompose = KeepComposeResult ? r : null;
    }

    static void Setup(Options o, string outDir, Func<string, bool> keep, DotMapImagesUnity img)
    {
        DotMapMaker.KeepCompose = UseCompose; DotMapMaker.SkipCutLayers = UseCompose;   // (the composer makes those layers: the core's would be dropped)
        if (UseCompose) img.Replaced = new HashSet<string>(DotMapCompose.Files);
        if (string.IsNullOrEmpty(o.packDir) || !System.IO.Directory.Exists(o.packDir))
            throw new System.IO.DirectoryNotFoundException("Sprite pack folder not found: " + o.packDir);
        DotMapMaker.Images = img;
        DotMapMaker.PackDir = o.packDir;
        DotMapMaker.RandomLayout = o.randomLayout;
        DotMapMaker.VillageSize = string.IsNullOrEmpty(o.villageSize) ? "medium" : o.villageSize.ToLowerInvariant().Replace(" ", "");
        DotMapMaker.VillageAmount = Mathf.Clamp(o.villageAmount, 0.25f, 1f);
        DotMapMaker.VillageSeed = o.villageSeed;
        DotMapMaker.Plaza = o.plaza;
        DotMapMaker.PaletteRule = o.paletteRule;
        DotMapMaker.StaticClouds = o.staticClouds;
        DotMapMaker.Focus = o.focus;
        DotMapMaker.MaxClump = o.maxClump;
        DotMapMaker.MapW = o.mapWidth; DotMapMaker.MapH = o.mapHeight;
        DotMapMaker.ToneRef = string.IsNullOrEmpty(o.toneRef) ? null : o.toneRef;
        DotMapMaker.NoiseSalt = o.randomLayout ? o.seed * 1013 : 0;   // same rule as build.ps1
        DotMapMaker.Previews = outDir != null || keep == null || keep("lake_map_3x.png") || keep("lake_map_night_preview_1x.png")
            || keep("lake_map_rain_preview_1x.png") || keep("cond_day_sunny.png");
    }
}
