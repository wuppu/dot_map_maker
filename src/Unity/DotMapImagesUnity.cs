using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

// Image I/O for Unity (Texture2D). Unity-only, so it may use modern C#; the core (DotMapMaker.cs) stays C# 5.
// Must run on the main thread (Texture2D / ImageConversion).
public class DotMapImagesUnity : DotMapMaker.IImages
{
    public bool WriteFiles = true;                  // write the PNGs like the PowerShell build
    public Func<string, bool> KeepTexture;          // file name -> keep that output in memory as a Texture2D
    public readonly Dictionary<string, Texture2D> Textures = new Dictionary<string, Texture2D>();
    public readonly Dictionary<string, string> Texts = new Dictionary<string, string>();   // kept text outputs (layer_objects.csv)

    public void SaveText(string path, string text)
    {
        string name = Path.GetFileName(path);
        if (WriteFiles)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
        }
        if (KeepTexture != null && KeepTexture(name)) Texts[name] = text;
    }

    public int[] Load(string path, out int w, out int h)
    {
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        try
        {
            if (!tex.LoadImage(File.ReadAllBytes(path))) throw new IOException("Cannot read image: " + path);
            w = tex.width; h = tex.height;
            var src = tex.GetPixels32(); var o = new int[w * h];
            for (int y = 0; y < h; y++)
            {
                int row = (h - 1 - y) * w;   // Texture2D rows are bottom-up, the core wants top-down
                for (int x = 0; x < w; x++) { var c = src[row + x]; o[y * w + x] = (c.a << 24) | (c.r << 16) | (c.g << 8) | c.b; }
            }
            return o;
        }
        finally { Destroy(tex); }
    }

    public void Save(string path, int w, int h, int[] argb)
    {
        string name = Path.GetFileName(path);
        bool keep = KeepTexture != null && KeepTexture(name);
        if (!WriteFiles && !keep) return;
        var px = new Color32[w * h];
        for (int y = 0; y < h; y++)
        {
            int row = (h - 1 - y) * w;
            for (int x = 0; x < w; x++) { int c = argb[y * w + x]; px[row + x] = new Color32((byte)(c >> 16), (byte)(c >> 8), (byte)c, (byte)(c >> 24)); }
        }
        if (WriteFiles)
        {
            // encoded on the CPU, no texture: a 2x map writes 5280x5400 previews, and a Texture2D that size per file
            // ran the Editor out of graphics memory on Direct3D 12 (device removed -> crash)
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(path, ImageConversion.EncodeArrayToPNG(px, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm, (uint)w, (uint)h));
        }
        if (keep)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = Path.GetFileNameWithoutExtension(name)
            };
            tex.SetPixels32(px); tex.Apply(false, false);
            if (Textures.TryGetValue(name, out var old)) Destroy(old);
            Textures[name] = tex;
        }
    }

    static void Destroy(UnityEngine.Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o);
    }
}
