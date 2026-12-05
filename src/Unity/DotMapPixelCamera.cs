using UnityEngine;

// Renders the map at its own pixel size, then scales it up to the screen (Built-in pipeline; PC and mobile alike).
// The map is pixel art (1 unit = 1 map pixel), so drawing it at screen resolution only runs the shaders (time of day,
// weather, rain, lights) many times per map pixel for nothing. With this on the camera, the camera draws into a small
// RenderTexture with `texelsPerMapPixel` texels per map pixel (2 keeps the half-pixel rain; 1 is the lightest), and a
// hidden display camera stretches it over the screen with point filtering: the same picture, a fraction of the work
// (at 4x zoom and 2 texels per map pixel, a quarter of the pixels; at 8x, a sixteenth).
// The camera is snapped to the texel grid while it renders, so panning never makes pixels shimmer. When the view is
// zoomed out so far that a map pixel is smaller than a texel would be, it renders straight to the screen as before.
// The RenderTexture is remade when the screen or zoom changes and released when the component goes away.
[ExecuteAlways]
[RequireComponent(typeof(Camera))]
public class DotMapPixelCamera : MonoBehaviour
{
    [Tooltip("맵 픽셀 하나를 몇 텍셀로 그릴지 (1: 가장 가벼움, 2: 반 픽셀 비까지 보임)")] [Range(1, 4)] public int texelsPerMapPixel = 2;
    [Tooltip("카메라를 텍셀 격자에 맞춰 화면을 움직여도 픽셀이 떨리지 않게 해요")] public bool snapToTexels = true;
    [Tooltip("에디터에서 Play가 아닐 때도 적용해요")] public bool inEditMode = true;

    Camera cam, display;
    RenderTexture rt;
    bool active; Vector3 savedPos; float savedSize;

    /// <summary>The low-resolution target while active (null when rendering straight to the screen).</summary>
    public RenderTexture Target => active ? rt : null;
    /// <summary>Pixels the shaders run for each frame (the RenderTexture's, or the screen's when inactive).</summary>
    public int ShadedPixels => active && rt != null ? rt.width * rt.height : Screen.width * Screen.height;

    // Pixel art needs neither HDR nor MSAA: every sprite pixel is opaque or discarded, nothing goes past 1. With the scene
    // camera's HDR on (and the PC's Ultra quality giving MSAA 2x) each frame went through a 16-bit multisampled target and
    // a resolve: measured on PC (Arc 130V, 1600x1000) 1.9 -> 1.3 ms GPU a clear frame, 4.6 -> 3.8 in rain; the picture
    // the same but for 1/255 on 0.5 % of the pixels (the HDR target's rounding). Play mode only (no scene change in the
    // Editor).
    void OnEnable()
    {
        cam = GetComponent<Camera>();
        if (Application.isPlaying && cam != null) { cam.allowHDR = false; cam.allowMSAA = false; }
    }

    void OnDisable()
    {
        if (cam != null && cam.targetTexture == rt) cam.targetTexture = null;
        if (display != null) { if (Application.isPlaying) Destroy(display.gameObject); else DestroyImmediate(display.gameObject); display = null; }
        ReleaseTarget(); active = false;
    }

    void ReleaseTarget()
    {
        if (rt == null) return;
        if (RenderTexture.active == rt) RenderTexture.active = null;
        rt.Release(); if (Application.isPlaying) Destroy(rt); else DestroyImmediate(rt);
        rt = null;
    }

    // decide the target before the camera culls: size from the camera's view, the display camera on demand
    void OnPreCull()
    {
        if (cam == null) cam = GetComponent<Camera>();
        int sw = Screen.width, sh = Screen.height;
        bool want = cam.orthographic && (Application.isPlaying || inEditMode) && sw > 0 && sh > 0;
        int tp = Mathf.Max(1, texelsPerMapPixel);
        int h = Mathf.CeilToInt(cam.orthographicSize * 2f * tp - 0.001f), w = Mathf.CeilToInt(h * (float)sw / sh - 0.001f);
        if (h >= sh || w >= sw || h < 8) want = false;   // zoomed out past one texel per screen pixel: nothing to save
        if (!want) { if (active) { cam.targetTexture = null; active = false; if (display != null) display.enabled = false; } return; }

        if (rt == null || rt.width != w || rt.height != h)
        {
            if (cam.targetTexture == rt) cam.targetTexture = null;
            ReleaseTarget();
            rt = new RenderTexture(w, h, 16, RenderTextureFormat.ARGB32) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "DotMap pixel target", hideFlags = HideFlags.DontSave };
            rt.Create();
        }
        EnsureDisplay();
        display.enabled = true;
        cam.targetTexture = rt; active = true;

        // exactly `tp` texels per map pixel, the view's edges on the texel grid
        savedPos = transform.position; savedSize = cam.orthographicSize;
        cam.orthographicSize = h / (2f * tp);
        if (snapToTexels)
        {
            float halfW = w / (2f * tp), halfH = h / (2f * tp), step = 1f / tp;
            Vector3 p = savedPos;
            p.x = Mathf.Round((p.x - halfW) / step) * step + halfW;
            p.y = Mathf.Round((p.y - halfH) / step) * step + halfH;
            transform.position = p;
        }
    }

    void OnPostRender()
    {
        if (!active) return;
        transform.position = savedPos; cam.orthographicSize = savedSize;   // the rest of the game sees the camera as it was
    }

    void EnsureDisplay()
    {
        if (display != null) return;
        var go = new GameObject("DotMap pixel display") { hideFlags = HideFlags.HideAndDontSave };
        display = go.AddComponent<Camera>();
        display.cullingMask = 0; display.clearFlags = CameraClearFlags.SolidColor; display.backgroundColor = Color.black;
        display.orthographic = true; display.depth = cam.depth + 100; display.useOcclusionCulling = false; display.allowHDR = false; display.allowMSAA = false;
        go.AddComponent<DotMapPixelDisplay>().source = this;
    }

    // the display camera draws the target over the whole screen, point-filtered
    internal void Present()
    {
        if (!active || rt == null) return;
        GL.PushMatrix(); GL.LoadPixelMatrix(0, Screen.width, Screen.height, 0);
        Graphics.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), rt);
        GL.PopMatrix();
    }
}
