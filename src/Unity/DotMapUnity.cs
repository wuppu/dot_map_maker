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
            roads = T("layer_roads_native.png"), roadsSunless = T("layer_roads_sunless_native.png"),
            atlas = T("layer_objects_atlas.png"), objectsCsv = S("layer_objects.csv"), roadsCsv = S("layer_roads.csv"),
            cloudTile = T("cloud_tile_512.png"), waterMask = T("lake_map_water_mask_1x.png"), lightMap = T("lake_map_lights_1x.png"),
            objectsOcc = T("layer_objects_occ.png"), terrainOcc = T("layer_terrain_occ.png"), lightsCsv = S("layer_lights.csv"),
        };
    }

    // what the map viewer uses: base map, night/rain previews, condition shots, lights layer, cloud data and the object layers
    public static bool ViewerOutputs(string file)
    {
        return file == "lake_map_1x.png" || file == "lake_map_night_preview_1x.png" || file == "lake_map_rain_preview_1x.png"
            || file == "lake_map_lights_1x.png" || file == "cloud_tile_512.png" || file == "lake_map_water_mask_1x.png"
            || (file.StartsWith("cond_") && file != "cond_grid.png") || LayerOutputs(file);
    }

    // outDir: write every PNG there (same files as tools/build.ps1), or null to keep results in memory only.
    public static Result Generate(Options o, string outDir, Func<string, bool> keep)
    {
        if (string.IsNullOrEmpty(o.packDir) || !System.IO.Directory.Exists(o.packDir))
            throw new System.IO.DirectoryNotFoundException("Sprite pack folder not found: " + o.packDir);
        var img = new DotMapImagesUnity { WriteFiles = outDir != null, KeepTexture = keep };
        DotMapMaker.Images = img;
        DotMapMaker.PackDir = o.packDir;
        DotMapMaker.RandomLayout = o.randomLayout;
        DotMapMaker.VillageSize = string.IsNullOrEmpty(o.villageSize) ? "medium" : o.villageSize.ToLowerInvariant().Replace(" ", "");
        DotMapMaker.Plaza = o.plaza;
        DotMapMaker.PaletteRule = o.paletteRule;
        DotMapMaker.StaticClouds = o.staticClouds;
        DotMapMaker.Focus = o.focus;
        DotMapMaker.MaxClump = o.maxClump;
        DotMapMaker.MapW = o.mapWidth; DotMapMaker.MapH = o.mapHeight;
        DotMapMaker.ToneRef = string.IsNullOrEmpty(o.toneRef) ? null : o.toneRef;
        DotMapMaker.NoiseSalt = o.randomLayout ? o.seed * 1013 : 0;   // same rule as build.ps1
        var t0 = DateTime.Now;
        string summary = DotMapMaker.Build(outDir ?? "dotmap", o.seed);
        return new Result { summary = summary, textures = img.Textures, texts = img.Texts, seconds = (DateTime.Now - t0).TotalSeconds };
    }
}
