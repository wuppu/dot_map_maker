using UnityEditor;
using UnityEngine;

// Map PNGs in Assets/Resources/Maps import as crisp sprites: point filter, no compression, no mipmaps.
// "_1x" files are drawn in 2x2 blocks, so they get 2 pixels per unit; native files 1. Both end up 440x450 units.
class DotMapImport : AssetPostprocessor
{
    public override uint GetVersion() { return 9; }   // bump when the import rules change, so Unity reimports the maps

    // background music (Assets/Resources/Music, DotMapMusic): streamed from the build (a 3-4 minute track never sits whole
    // in memory), Vorbis at a modest quality (the OST is soft synth music; 60 tracks stay near 100 MB), stereo, 48 kHz kept
    void OnPreprocessAudio()
    {
        if (!assetPath.StartsWith("Assets/Resources/Music/")) return;
        var ai = (AudioImporter)assetImporter;
        ai.forceToMono = false; ai.loadInBackground = true;
        var s = ai.defaultSampleSettings;
        s.loadType = AudioClipLoadType.Streaming; s.compressionFormat = AudioCompressionFormat.Vorbis; s.quality = MusicQuality;
        s.sampleRateSetting = AudioSampleRateSetting.PreserveSampleRate; s.preloadAudioData = false;
        ai.defaultSampleSettings = s;
    }
    public const float MusicQuality = 0.3f;

    void OnPreprocessTexture()
    {
        if (assetPath.StartsWith("Assets/Resources/Clock/"))
        {
            // the clock's letters and digits (DotMapClock): exact pixels, drawn with GUI at whole-number scales
            var ci = (TextureImporter)assetImporter;
            ci.textureType = TextureImporterType.Default; ci.alphaIsTransparency = true;
            ci.filterMode = FilterMode.Point; ci.mipmapEnabled = false; ci.npotScale = TextureImporterNPOTScale.None;
            ci.wrapMode = TextureWrapMode.Clamp; ci.textureCompression = TextureImporterCompression.Uncompressed;
            return;
        }
        if (assetPath.StartsWith("Assets/Resources/Layers/"))
        {
            // terrain and object atlas: exact pixels, 1 px = 1 unit (the sprites are cut at runtime by DotMapLayers)
            var li = (TextureImporter)assetImporter;
            li.textureType = TextureImporterType.Default; li.alphaIsTransparency = true;
            li.isReadable = assetPath.EndsWith("_occ.png") || assetPath.EndsWith("layer_objects_atlas.png") || assetPath.EndsWith("lake_map_water_mask_1x.png") || assetPath.Contains("/layer_live_");   // (layer_live_*: DotMapLiveGround reads them once)   // read on the CPU by DotMapLights (cover and occluders) and DotMapWalkers (water)
            li.filterMode = FilterMode.Point; li.mipmapEnabled = false; li.npotScale = TextureImporterNPOTScale.None;
            li.wrapMode = TextureWrapMode.Clamp; li.textureCompression = TextureImporterCompression.Uncompressed; li.maxTextureSize = 16384;   // big maps (a whole-sprite atlas grows past 8192)
            return;
        }
        if (assetPath.StartsWith("Assets/Resources/MapData/"))
        {
            // cloud tile and water mask: raw data read by MapViewer on the CPU
            var di = (TextureImporter)assetImporter;
            di.textureType = TextureImporterType.Default; di.isReadable = true; di.sRGBTexture = true;
            di.filterMode = FilterMode.Point; di.mipmapEnabled = false; di.npotScale = TextureImporterNPOTScale.None;
            di.textureCompression = TextureImporterCompression.Uncompressed; di.maxTextureSize = 8192;
            return;
        }
        if (!assetPath.StartsWith("Assets/Resources/Maps/")) return;
        var ti = (TextureImporter)assetImporter;
        ti.isReadable = true;   // the base maps feed the moving-cloud overlay
        ti.textureType = TextureImporterType.Sprite;
        ti.spriteImportMode = SpriteImportMode.Single;
        ti.filterMode = FilterMode.Point;
        ti.mipmapEnabled = false;
        ti.textureCompression = TextureImporterCompression.Uncompressed;
        ti.npotScale = TextureImporterNPOTScale.None;
        ti.maxTextureSize = 8192;   // big maps: a 2x map is 1760 wide, a custom one can be more
        ti.alphaIsTransparency = true;
        ti.spritePixelsPerUnit = assetPath.Contains("_1x") ? 2 : 1;
        var s = new TextureImporterSettings(); ti.ReadTextureSettings(s);
        s.spriteAlignment = (int)SpriteAlignment.Center; s.spriteMeshType = SpriteMeshType.FullRect;
        ti.SetTextureSettings(s);
    }
}
