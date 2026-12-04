using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEngine;

// Image I/O for Unity (Texture2D). Unity-only, so it may use modern C#; the core (DotMapMaker.cs) stays C# 5.
// Normally on the main thread (Texture2D / ImageConversion). Threaded (DotMapUnity.GenerateAsync): the generator runs on
// a worker; a Load is handed to the main thread (ServiceLoads, each frame) and waited for, a Save keeps the raw pixels
// and MakeTextures turns the kept ones into textures on the main thread afterwards. PNG files are written on the
// worker (EncodeArrayToPNG is thread-safe).
public class DotMapImagesUnity : DotMapMaker.IImages
{
    public bool WriteFiles = true;                  // write the PNGs like the PowerShell build
    public Func<string, bool> KeepTexture;          // file name -> keep that output in memory as a Texture2D
    public bool Threaded;
    // set: only the outputs it names keep a CPU copy (readable); the others live on the GPU only, which halves their
    // memory on a phone (one shared RAM). null: every kept texture stays readable.
    public Func<string, bool> StayReadable;
    bool NoCpuCopy(string name) { return StayReadable != null && !StayReadable(name); }
    // set (with StayReadable): the outputs it names are read on the CPU only and never drawn: their textures are not
    // uploaded to the GPU at all (DotMapUnity.DropCpuCopy then empties them, no upload either)
    public Func<string, bool> CpuOnly;
    public readonly Dictionary<string, Texture2D> Textures = new Dictionary<string, Texture2D>();
    public readonly Dictionary<string, string> Texts = new Dictionary<string, string>();   // kept text outputs (layer_objects.csv)

    readonly int mainThread = Thread.CurrentThread.ManagedThreadId;   // made on the main thread
    bool OnMain => Thread.CurrentThread.ManagedThreadId == mainThread;

    class LoadRequest { public string path; public int[] px; public int w, h; public Exception error; public readonly ManualResetEvent done = new ManualResetEvent(false); }
    readonly Queue<LoadRequest> loads = new Queue<LoadRequest>();
    class Kept { public string name; public int w, h; public int[] argb; }
    readonly List<Kept> kept = new List<Kept>();

    // set: every kept output is also written here as a file (the app keeps the map it made, to show it again at the next
    // start without making it anew); PNGs are encoded on the worker
    public string KeepDir;

    // the generator's own layer pictures that Unity makes itself from whole sprites (DotMapCompose.Files): the core's
    // versions are dropped (its object table is kept aside for the composer: CoreObjectsCsv); Composing lets Unity's through
    public HashSet<string> Replaced; public bool Composing; public string CoreObjectsCsv;
    bool Dropped(string name, string text)
    {
        if (Replaced == null || Composing || !Replaced.Contains(name)) return false;
        if (name == "layer_objects.csv") CoreObjectsCsv = text;
        return true;
    }
    void WriteKept(string name, Func<byte[]> bytes)
    {
        if (string.IsNullOrEmpty(KeepDir)) return;
        Directory.CreateDirectory(KeepDir);
        File.WriteAllBytes(Path.Combine(KeepDir, name), bytes());
    }

    public void SaveText(string path, string text)
    {
        string name = Path.GetFileName(path);
        if (Dropped(name, text)) return;
        if (KeepTexture != null && KeepTexture(name)) WriteKept(name, () => new System.Text.UTF8Encoding(false).GetBytes(text));
        if (WriteFiles)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
        }
        if (KeepTexture != null && KeepTexture(name)) lock (Texts) Texts[name] = text;
    }

    volatile bool cancelled;
    // the build was given up: every waiting and later load fails, so the worker stops
    public void Cancel()
    {
        cancelled = true;
        lock (loads) while (loads.Count > 0) { var r = loads.Dequeue(); r.error = new OperationCanceledException("map build cancelled"); r.done.Set(); }
    }

    public int[] Load(string path, out int w, out int h)
    {
        if (!Threaded || OnMain) return LoadNow(path, out w, out h);
        var r = new LoadRequest { path = path };
        lock (loads) { if (cancelled) throw new OperationCanceledException("map build cancelled"); loads.Enqueue(r); }
        r.done.WaitOne();   // the main thread decodes it (ServiceLoads)
        r.done.Close();
        if (r.error != null) throw new IOException(r.error.Message, r.error);
        w = r.w; h = r.h; return r.px;
    }

    // main thread: decode the pictures the worker is waiting for
    public void ServiceLoads()
    {
        while (true)
        {
            LoadRequest r;
            lock (loads) { if (loads.Count == 0) return; r = loads.Dequeue(); }
            try { r.px = LoadNow(r.path, out r.w, out r.h); } catch (Exception ex) { r.error = ex; }
            r.done.Set();
        }
    }

    int[] LoadNow(string path, out int w, out int h)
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
        if (Dropped(name, null)) return;
        bool keep = KeepTexture != null && KeepTexture(name);
        if (!WriteFiles && !keep) return;
        if (keep) WriteKept(name, () => ImageConversion.EncodeArrayToPNG(ToColors(w, h, argb), UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm, (uint)w, (uint)h));
        if (keep && Threaded && !WriteFiles) { lock (kept) kept.Add(new Kept { name = name, w = w, h = h, argb = ToTextureOrder(w, h, argb) }); return; }
        var px = ToColors(w, h, argb);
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
            if (Threaded && !OnMain) lock (kept) kept.Add(new Kept { name = name, w = w, h = h, argb = ToTextureOrder(w, h, argb) });
            else MakeTexture(name, w, h, px);
        }
    }

    // the worker readies a kept picture for the texture: rows bottom-up and RGBA bytes (an int read little-endian), so
    // the main thread only copies it in (SetPixelData), one texture per frame
    static int[] ToTextureOrder(int w, int h, int[] argb)
    {
        var o = new int[w * h];
        for (int y = 0; y < h; y++)
        {
            int src = y * w, dst = (h - 1 - y) * w;
            for (int x = 0; x < w; x++)
            {
                int c = argb[src + x];
                o[dst + x] = (int)((uint)c & 0xFF00FF00u) | ((c >> 16) & 0xFF) | ((c & 0xFF) << 16);   // A G kept, R and B swapped
            }
        }
        return o;
    }

    // main thread, after a threaded build: one step of making the kept outputs textures; false when none are left.
    // A step either copies the next FillStep pixels into a new texture (made without clearing) or uploads the one
    // filled before; one only read on the CPU is never uploaded. A 4x map's 3520x3600 picture took 62-78 ms in one
    // frame: now its fill is 4 frames of about 5 ms and its upload one of about 15
    const int FillStep = 4 << 20;   // pixels (16 MB)
    Texture2D filling, toUpload; Kept fillK; int fillAt;
    public bool MakeNextTexture()
    {
        if (toUpload != null) { var u = toUpload; toUpload = null; u.Apply(false, NoCpuCopy(u.name + ".png")); return true; }
        if (filling == null)
        {
            Kept k;
            lock (kept) { if (kept.Count == 0) return false; k = kept[0]; kept.RemoveAt(0); }
            filling = NewTexture(k.name, k.w, k.h); fillK = k; fillAt = 0;
            if (Textures.TryGetValue(k.name, out var old)) Destroy(old);
            Textures[k.name] = filling;
        }
        var dst = filling.GetPixelData<int>(0);
        int n = Math.Min(FillStep, fillK.argb.Length - fillAt);
        Unity.Collections.NativeArray<int>.Copy(fillK.argb, fillAt, dst, fillAt, n);
        fillAt += n;
        if (fillAt < fillK.argb.Length) return true;
        if (StayReadable == null || CpuOnly == null || !CpuOnly(fillK.name)) toUpload = filling;
        filling = null; fillK = null;
        return true;
    }
    public void MakeTextures() { while (MakeNextTexture()) { } }
    // a build that was given up: drop what it kept
    public void DropKept() { lock (kept) kept.Clear(); toUpload = null; filling = null; fillK = null; foreach (var t in Textures.Values) Destroy(t); Textures.Clear(); }

    static Color32[] ToColors(int w, int h, int[] argb)
    {
        var px = new Color32[w * h];
        for (int y = 0; y < h; y++)
        {
            int row = (h - 1 - y) * w;
            for (int x = 0; x < w; x++) { int c = argb[y * w + x]; px[row + x] = new Color32((byte)(c >> 16), (byte)(c >> 8), (byte)c, (byte)(c >> 24)); }
        }
        return px;
    }

    void MakeTexture(string name, int w, int h, Color32[] px)
    {
        var tex = NewTexture(name, w, h);
        tex.SetPixels32(px); tex.Apply(false, NoCpuCopy(name));
        if (Textures.TryGetValue(name, out var old)) Destroy(old);
        Textures[name] = tex;
    }

    // RGBA32 (sRGB, as new Texture2D(w, h, TextureFormat.RGBA32, false)), its pixels neither cleared nor uploaded when
    // made: every pixel is set right after. A plain new Texture2D cleared and uploaded the whole picture first (about
    // 20-28 ms of the 45-75 a 4x map's 3520x3600 picture took on the main thread)
    static readonly UnityEngine.Experimental.Rendering.GraphicsFormat TexFormat =
        UnityEngine.Experimental.Rendering.GraphicsFormatUtility.GetGraphicsFormat(TextureFormat.RGBA32, true);
    static Texture2D NewTexture(string name, int w, int h)
    {
        return new Texture2D(w, h, TexFormat, UnityEngine.Experimental.Rendering.TextureCreationFlags.DontInitializePixels
            | UnityEngine.Experimental.Rendering.TextureCreationFlags.DontUploadUponCreate)
        {
            filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = Path.GetFileNameWithoutExtension(name)
        };
    }

    static void Destroy(UnityEngine.Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o);
    }
}
