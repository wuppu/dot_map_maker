using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;

// The live light map worked out on the GPU for DotMapLights (user choice), the same as DotMapMaker.ComputeLightMap bit for
// bit. The CPU keeps what is cheap: the occluder map (DotMapLights rasterizes the objects as before), the light sources,
// where each window's light leaves its facade (WindowExit), and per kind of source a stamp: for every pixel it can reach,
// whether it lights it and which band it gets for 0..7 tree pixels in the way, from the generator's own double arithmetic
// (WindowCone, SideCone, LampPool, PassOf, BandIndex). The GPU (DotMap/LightPass) walks from each source to each pixel
// through the occluder map in whole numbers and looks the band up; the brightest source wins (BlendOp Max). The result is a
// RenderTexture in the layout of the CPU light texture (alpha = the light, row 0 = the map's bottom row).
public class DotMapLightsGpu : System.IDisposable
{
    public static bool Supported
    {
        get
        {
            if (!SystemInfo.supportsRenderTextures || SystemInfo.graphicsShaderLevel < 35 || !SystemInfo.SupportsTextureFormat(TextureFormat.R8)) return false;
            var sh = Shader.Find("DotMap/LightPass"); return sh != null && sh.isSupported;
        }
    }
    public RenderTexture Target { get; private set; }
    public bool Lost => Target == null || !Target.IsCreated();   // (a lost device: its contents are gone, a full pass again)
    public int Sources { get; private set; }

    readonly int W, H;
    readonly Material mat; readonly Texture2D occTex; Texture2D stampTex;
    readonly Mesh mesh = new Mesh { name = "DotMap light sources", hideFlags = HideFlags.DontSave }, clearMesh = new Mesh { name = "DotMap light clear", hideFlags = HideFlags.DontSave };
    readonly CommandBuffer cb = new CommandBuffer { name = "DotMap lights" };
    readonly byte[] occPx;
    static readonly int OccId = Shader.PropertyToID("_Occ"), StampId = Shader.PropertyToID("_Stamp"), MapId = Shader.PropertyToID("_Map"), StampSizeId = Shader.PropertyToID("_StampSize"), ClipId = Shader.PropertyToID("_Clip");

    public DotMapLightsGpu(int w, int h)
    {
        W = w; H = h;
        mat = new Material(Shader.Find("DotMap/LightPass")) { hideFlags = HideFlags.DontSave, name = "DotMap light pass" };
        occTex = new Texture2D(w, h, TextureFormat.R8, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "DotMap light occluders", hideFlags = HideFlags.DontSave };
        occPx = new byte[w * h];
        mesh.indexFormat = IndexFormat.UInt32; mesh.MarkDynamic();
        mat.SetVector(MapId, new Vector4(w, h, 1f / w, 1f / h));
        mat.SetTexture(OccId, occTex);
        Make();
    }
    void Make()
    {
        if (Target != null) { Target.Release(); Object.DestroyImmediate(Target); }
        Target = new RenderTexture(W, H, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "DotMap live lights (GPU)", hideFlags = HideFlags.DontSave, useMipMap = false, autoGenerateMips = false };
        Target.Create();
    }
    public void Dispose()
    {
        void Free(Object o) { if (o == null) return; if (Application.isPlaying) Object.Destroy(o); else Object.DestroyImmediate(o); }
        if (Target != null) Target.Release();
        Free(Target); Free(mat); Free(occTex); Free(stampTex); Free(mesh); Free(clearMesh); cb.Release();
    }

    // ---- the occluder map, one byte a pixel (R8: a quarter of RGBA32 to upload): bits 0-1 = 0 ground, 1 tree, 2 building;
    // bits 2-7 = which own-light object (the castle's pieces) shows there (its slot, 0 none) ----
    readonly List<int> ownOwners = new List<int>();   // own-light owners (object orders), slot = index + 1
    int Slot(int owner) { int k = ownOwners.IndexOf(owner); if (k < 0) { ownOwners.Add(owner); k = ownOwners.Count - 1; } return k + 1; }
    byte OccByte(byte o, int top)
    {
        if (top <= 0) return o;
        for (int k = 0; k < ownOwners.Count; k++) if (ownOwners[k] == top) return (byte)(o | (k + 1) << 2);
        return o;
    }
    /// <summary>The occluders over the whole map (occ: 1 tree, 2 building; top: which object shows, its order).</summary>
    public void SetOcc(byte[] occ, int[] top, List<double[]> emitters)
    {
        foreach (var e in emitters) if (e[0] < 0.5 && e[6] > 0.5) Slot((int)e[11]);
        int n = W * H;
        if (ownOwners.Count == 0) System.Array.Copy(occ, occPx, n);
        else for (int i = 0; i < n; i++) occPx[i] = OccByte(occ[i], top[i]);
        occTex.LoadRawTextureData(occPx); occTex.Apply(false);
    }
    /// <summary>The occluders again in [x0, x1) x [y0, y1) only (a local pass).</summary>
    public void SetOcc(byte[] occ, int[] top, List<double[]> emitters, int x0, int y0, int x1, int y1)
    {
        foreach (var e in emitters) if (e[0] < 0.5 && e[6] > 0.5 && !ownOwners.Contains((int)e[11])) { SetOcc(occ, top, emitters); return; }   // (a new own-light owner: every slot again)
        int w = x1 - x0, h = y1 - y0; if (w <= 0 || h <= 0) return;
        var block = new byte[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int i = (y0 + y) * W + x0 + x; block[y * w + x] = occPx[i] = OccByte(occ[i], top[i]); }
        var tmp = new Texture2D(w, h, TextureFormat.R8, false, true); tmp.LoadRawTextureData(block); tmp.Apply(false);
        if (SystemInfo.copyTextureSupport != CopyTextureSupport.None) Graphics.CopyTexture(tmp, 0, 0, 0, 0, w, h, occTex, 0, 0, x0, y0);
        else { occTex.LoadRawTextureData(occPx); occTex.Apply(false); }
        if (Application.isPlaying) Object.Destroy(tmp); else Object.DestroyImmediate(tmp);
    }

    // ---- stamps: per kind of source, two texels per pixel it can reach ----
    // texel 0: rgb = the band (3 bits) for 0..7 tree pixels in the way; a = 1 lit at all, 2 anything to pass (past1), 4 past the facade (pastK0), 8 traced from the exit (fromExit)
    // texel 1: the same bands where the pixel is building (a window's own wall below it: x 0.3)
    class Stamp { public int dx0, dy0, dx1, dy1; public Color32[] px; public int ax, ay; }
    readonly Dictionary<string, Stamp> stamps = new Dictionary<string, Stamp>();
    bool stampsChanged;
    static Color32 Table(double v, int flags)
    {
        uint t = 0; for (int c = 0; c < 8; c++) t |= (uint)DotMapMaker.BandIndex(v * DotMapMaker.PassOf(c)) << (3 * c);
        return new Color32((byte)(t & 255), (byte)((t >> 8) & 255), (byte)((t >> 16) & 255), (byte)flags);
    }
    Stamp WindowStamp(int ang, int k0)
    {
        string key = "w" + ang + "_" + k0;
        if (stamps.TryGetValue(key, out var s)) return s;
        DotMapMaker.WindowFacing(ang, out double fx, out double fy, out double strength);
        int R0 = (int)DotMapMaker.LightLen + 2 + k0;
        s = new Stamp { dx0 = -R0, dy0 = -2, dx1 = R0, dy1 = R0 };
        int sw = (s.dx1 - s.dx0 + 1) * 2, sh = s.dy1 - s.dy0 + 1; s.px = new Color32[sw * sh];
        for (int dy = s.dy0; dy <= s.dy1; dy++) for (int dx = s.dx0; dx <= s.dx1; dx++)
        {
            int i = (dy - s.dy0) * sw + (dx - s.dx0) * 2;
            if (dx == 0 && dy == 0) { s.px[i] = s.px[i + 1] = new Color32(255, 255, 255, 1); continue; }   // (the window itself: the shader writes 1)
            if (!DotMapMaker.WindowCone(dx, dy, fx, fy, k0, out double v, out bool wall, out bool past1, out bool pastK0, out bool fromExit)) continue;
            int flags = 1 | (past1 ? 2 : 0) | (pastK0 ? 4 : 0) | (fromExit ? 8 : 0);
            s.px[i] = Table(v * strength, flags);                                     // (the order of ComputeLightMap: wall, strength, pass)
            s.px[i + 1] = wall ? Table(v * 0.3 * strength, flags) : s.px[i];
        }
        stamps[key] = s; stampsChanged = true; return s;
    }
    Stamp SideStamp(double dirx, double diry, double strength)
    {
        string key = "s" + dirx.ToString("R", CultureInfo.InvariantCulture) + "_" + diry.ToString("R", CultureInfo.InvariantCulture) + "_" + strength.ToString("R", CultureInfo.InvariantCulture);
        if (stamps.TryGetValue(key, out var s)) return s;
        double fx = dirx, fy = diry, l = System.Math.Sqrt(fx * fx + fy * fy); fx /= l; fy /= l; double len = DotMapMaker.LightLen * 0.8;
        int R0 = (int)len + 2;
        s = new Stamp { dx0 = -R0, dy0 = -R0, dx1 = R0, dy1 = R0 };
        int sw = (2 * R0 + 1) * 2, sh = 2 * R0 + 1; s.px = new Color32[sw * sh];
        for (int dy = -R0; dy <= R0; dy++) for (int dx = -R0; dx <= R0; dx++)
        {
            if (!DotMapMaker.SideCone(dx, dy, fx, fy, len, strength, out double v)) continue;
            int i = (dy + R0) * sw + (dx + R0) * 2; s.px[i] = s.px[i + 1] = Table(v, 1);
        }
        stamps[key] = s; stampsChanged = true; return s;
    }
    Stamp LampStamp(double strength)
    {
        string key = "l" + strength.ToString("R", CultureInfo.InvariantCulture);
        if (stamps.TryGetValue(key, out var s)) return s;
        int R0 = (int)DotMapMaker.LampLen + 2;
        s = new Stamp { dx0 = -R0, dy0 = -R0, dx1 = R0, dy1 = R0 };
        int sw = (2 * R0 + 1) * 2, sh = 2 * R0 + 1; s.px = new Color32[sw * sh];
        for (int dy = -R0; dy <= R0; dy++) for (int dx = -R0; dx <= R0; dx++)
        {
            if (dx == 0 && dy == 0) continue;   // (the glass: the shader writes 1)
            if (!DotMapMaker.LampPool(dx, dy, strength, out double v)) continue;
            int i = (dy + R0) * sw + (dx + R0) * 2; s.px[i] = s.px[i + 1] = Table(v, 1);
        }
        stamps[key] = s; stampsChanged = true; return s;
    }
    void PackStamps()
    {
        if (!stampsChanged && stampTex != null) return;
        stampsChanged = false;
        const int AW = 2048; int cx = 0, cy = 0, rowH = 0;
        var list = new List<Stamp>(stamps.Values);
        list.Sort((a, b) => (b.dy1 - b.dy0).CompareTo(a.dy1 - a.dy0));
        foreach (var s in list)
        {
            int w = (s.dx1 - s.dx0 + 1) * 2, h = s.dy1 - s.dy0 + 1;
            if (cx + w > AW) { cx = 0; cy += rowH; rowH = 0; }
            s.ax = cx; s.ay = cy; cx += w; if (h > rowH) rowH = h;
        }
        int AH = Mathf.Max(1, cy + rowH);
        var px = new Color32[AW * AH];
        foreach (var s in list)
        {
            int w = (s.dx1 - s.dx0 + 1) * 2, h = s.dy1 - s.dy0 + 1;
            for (int y = 0; y < h; y++) System.Array.Copy(s.px, y * w, px, (s.ay + y) * AW + s.ax, w);
        }
        if (stampTex != null) { if (Application.isPlaying) Object.Destroy(stampTex); else Object.DestroyImmediate(stampTex); }
        stampTex = new Texture2D(AW, AH, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "DotMap light stamps", hideFlags = HideFlags.DontSave };
        stampTex.SetPixels32(px); stampTex.Apply(false);
        mat.SetTexture(StampId, stampTex); mat.SetVector(StampSizeId, new Vector4(AW, AH, 1f / AW, 1f / AH));
    }

    // ---- a pass: the light again in `clip` (map px, x0 y0 x1 y1, top row first) from these sources ----
    readonly List<Vector3> vs = new List<Vector3>(); readonly List<Vector4> ua = new List<Vector4>(), ub = new List<Vector4>(), uc = new List<Vector4>(); readonly List<int> tris = new List<int>();
    readonly Dictionary<int, (double fx, double fy, double s)> facing = new Dictionary<int, (double, double, double)>();
    /// <summary>Works the light out again inside clip (everything when it is the whole map) from emitters (as for
    /// ComputeLightMap, map px), over the occluders last given (occ / top: the same arrays, for where windows leave their
    /// facade).</summary>
    public void Render(List<double[]> emitters, byte[] occ, int[] top, RectInt clip)
    {
        if (Lost) Make();
        vs.Clear(); ua.Clear(); ub.Clear(); uc.Clear(); tris.Clear();
        var made = new List<(Stamp st, double[] e, int mode, int slot, int ox, int oy)>();
        foreach (var e in emitters)
        {
            int x0 = (int)e[1], y0 = (int)e[2];
            if (e[0] > 1.5)
            {
                if (x0 < 0 || y0 < 0 || x0 >= W || y0 >= H) continue;
                made.Add((LampStamp(e[6]), e, 3, 0, x0, y0));
            }
            else if (e[0] < 0.5)
            {
                if (x0 < 0 || y0 < 0 || x0 >= W || y0 >= H) continue;
                int ang = (int)e[3];
                if (!facing.TryGetValue(ang, out var f)) { DotMapMaker.WindowFacing(ang, out double fx, out double fy, out double st); f = (fx, fy, st); facing[ang] = f; }
                bool high = e[6] > 0.5, own = high && top != null; int owner = (int)e[11];
                DotMapMaker.WindowExit(occ, top, W, H, x0, y0, f.fx, f.fy, high, own, owner, out int k0, out int ox, out int oy);
                made.Add((WindowStamp(ang, k0), e, own ? 1 : 0, own ? Slot(owner) : 0, ox, oy));
            }
            else made.Add((SideStamp(e[4], e[5], e[6]), e, 2, 0, x0, y0));
        }
        PackStamps();
        foreach (var m in made)
        {
            var s = m.st; var e = m.e; int x0 = (int)e[1], y0 = (int)e[2];
            float qx0 = x0 + s.dx0, qy0 = y0 + s.dy0, qx1 = x0 + s.dx1 + 1, qy1 = y0 + s.dy1 + 1;
            if (qx1 <= clip.xMin || qy1 <= clip.yMin || qx0 >= clip.xMax || qy0 >= clip.yMax) continue;
            int b = vs.Count;
            vs.Add(new Vector3(qx0, qy0, 0)); vs.Add(new Vector3(qx1, qy0, 0)); vs.Add(new Vector3(qx1, qy1, 0)); vs.Add(new Vector3(qx0, qy1, 0));
            var a = new Vector4(s.ax - s.dx0 * 2, s.ay - s.dy0, m.mode, m.slot);
            var bb = new Vector4(x0, y0, m.ox, m.oy);
            var c = m.mode == 2 ? new Vector4((float)e[7], (float)e[8], (float)e[9], (float)e[10]) : new Vector4(1, 1, 0, 0);   // (an empty box)
            for (int k = 0; k < 4; k++) { ua.Add(a); ub.Add(bb); uc.Add(c); }
            tris.Add(b); tris.Add(b + 1); tris.Add(b + 2); tris.Add(b); tris.Add(b + 2); tris.Add(b + 3);
        }
        Sources = vs.Count / 4;
        mesh.Clear(); mesh.SetVertices(vs); mesh.SetUVs(0, ua); mesh.SetUVs(1, ub); mesh.SetUVs(2, uc); mesh.SetTriangles(tris, 0, false);
        mesh.bounds = new Bounds(new Vector3(W / 2f, H / 2f, 0), new Vector3(W * 4, H * 4, 10));
        bool whole = clip.xMin <= 0 && clip.yMin <= 0 && clip.xMax >= W && clip.yMax >= H;
        mat.SetVector(ClipId, new Vector4(clip.xMin, clip.yMin, clip.xMax, clip.yMax));
        cb.Clear();
        cb.SetRenderTarget(Target);
        cb.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.Ortho(0, W, 0, H, -1, 1));
        if (whole) cb.ClearRenderTarget(false, true, new Color(1, 192f / 255f, 112f / 255f, 0));
        else
        {
            clearMesh.Clear();
            clearMesh.SetVertices(new List<Vector3> { new Vector3(clip.xMin, clip.yMin, 0), new Vector3(clip.xMax, clip.yMin, 0), new Vector3(clip.xMax, clip.yMax, 0), new Vector3(clip.xMin, clip.yMax, 0) });
            var z = new List<Vector4> { Vector4.zero, Vector4.zero, Vector4.zero, Vector4.zero };
            clearMesh.SetUVs(0, z); clearMesh.SetUVs(1, z); clearMesh.SetUVs(2, z);
            clearMesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0); clearMesh.bounds = mesh.bounds;
            cb.DrawMesh(clearMesh, Matrix4x4.identity, mat, 0, 1);
        }
        if (Sources > 0) cb.DrawMesh(mesh, Matrix4x4.identity, mat, 0, 0);
        Graphics.ExecuteCommandBuffer(cb);
    }

    /// <summary>The light map read back (0..1 per map pixel, top row first), for checks.</summary>
    public double[] Read()
    {
        var prev = RenderTexture.active; RenderTexture.active = Target;
        var t = new Texture2D(W, H, TextureFormat.RGBA32, false, true); t.ReadPixels(new Rect(0, 0, W, H), 0, 0); t.Apply(false);
        RenderTexture.active = prev;
        var p = t.GetPixels32(); Object.DestroyImmediate(t);
        var o = new double[W * H];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) o[y * W + x] = p[(H - 1 - y) * W + x].a / 255.0;
        return o;
    }
}
