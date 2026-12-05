using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// A screen drawn as a list of textured boxes in Unity UI (user choice: Unity UI, not IMGUI): the owner fills `cmds` (a
// picture, where in GUI coordinates (top-left origin, screen pixels), its colour, and the clip box it is cut to) each frame
// it wants, then calls Show; the UI is touched only when the list or the screen size changed, so a still screen costs no
// draw work. One Screen Space Overlay canvas (pixel perfect, one canvas unit = one screen pixel), a CanvasGroup for the
// fade, one pooled RawImage per box under a RectMask2D for the clipped ones. Used by the clock face (DotMapClock) and the
// app's windows (DotMapAppUI: settings, places, the place's plate, the raid notice, the buttons).
public class DotMapUILayer
{
    public struct Draw { public Texture tex; public Rect r; public Color col; public int clip; }
    public readonly List<Draw> cmds = new List<Draw>();
    public readonly List<Rect> clips = new List<Rect>();

    readonly string name; readonly int order;
    Transform parent;
    Canvas canvas; CanvasGroup group; RectTransform root;
    readonly List<RectTransform> nodes = new List<RectTransform>(); readonly List<RawImage> images = new List<RawImage>(); readonly List<RectMask2D> masks = new List<RectMask2D>();
    int hash, screen;

    public DotMapUILayer(string name, int sortingOrder) { this.name = name; order = sortingOrder; }

    public void Clear() { cmds.Clear(); clips.Clear(); }
    public void Add(Texture t, Rect r, Color col, int clip = -1) { if (t != null) cmds.Add(new Draw { tex = t, r = r, col = col, clip = clip }); }

    /// <summary>Put the list on screen under `owner` (made on first use), faded by `alpha`; hidden when `on` is false.</summary>
    public void Show(Transform owner, bool on, float alpha = 1f)
    {
        if (canvas == null) { if (!on) return; Make(owner); }
        if (canvas.enabled != on) canvas.enabled = on;
        if (!on) return;
        if (group.alpha != alpha) group.alpha = alpha;
        int h = cmds.Count;
        unchecked
        {
            foreach (var c in cmds) h = h * 31 + c.tex.GetHashCode() * 7 + c.r.GetHashCode() * 3 + c.col.GetHashCode() + c.clip;
            foreach (var g in clips) h = h * 17 + g.GetHashCode();
        }
        int scr = Screen.width * 65536 + Screen.height;
        if (h == hash && scr == screen) return;   // (nothing changed: nothing to do)
        hash = h; screen = scr;
        for (int k = 0; k < cmds.Count; k++)
        {
            if (k >= nodes.Count) AddNode();
            var c = cmds[k]; var node = nodes[k]; var img = images[k];
            if (!node.gameObject.activeSelf) node.gameObject.SetActive(true);
            Rect box = c.clip >= 0 ? clips[c.clip] : c.r;
            Place(node, box.x, box.y, box.width, box.height);
            if (masks[k].enabled != c.clip >= 0) masks[k].enabled = c.clip >= 0;
            Place(img.rectTransform, c.r.x - box.x, c.r.y - box.y, c.r.width, c.r.height);
            if (img.texture != c.tex) img.texture = c.tex;
            if (img.color != c.col) img.color = c.col;
        }
        for (int k = cmds.Count; k < nodes.Count; k++) if (nodes[k].gameObject.activeSelf) nodes[k].gameObject.SetActive(false);
    }

    public void Hide() { if (canvas != null && canvas.enabled) canvas.enabled = false; }

    static void Place(RectTransform t, float x, float y, float w, float h)
    {
        var p = new Vector2(x, -y); var s = new Vector2(w, h);   // (GUI coordinates: y down from the top)
        if (t.anchoredPosition != p) t.anchoredPosition = p;
        if (t.sizeDelta != s) t.sizeDelta = s;
    }

    void Make(Transform owner)
    {
        parent = owner;
        // one left from before (a script reload in Play mode forgets this object but keeps its canvas on screen, frozen:
        // two pictures over each other) goes first
        for (int i = parent.childCount - 1; i >= 0; i--)
        {
            var c = parent.GetChild(i);
            if (c.name == name) { c.gameObject.SetActive(false); Object.Destroy(c.gameObject); }
        }
        nodes.Clear(); images.Clear(); masks.Clear(); hash = 0;
        var go = new GameObject(name) { hideFlags = HideFlags.DontSave };
        go.transform.SetParent(parent, false);
        canvas = go.AddComponent<Canvas>(); canvas.renderMode = RenderMode.ScreenSpaceOverlay; canvas.pixelPerfect = true; canvas.sortingOrder = order;
        var scaler = go.AddComponent<CanvasScaler>(); scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize; scaler.scaleFactor = 1;
        group = go.AddComponent<CanvasGroup>(); group.interactable = false; group.blocksRaycasts = false;   // (taps are read by the owner)
        root = go.GetComponent<RectTransform>();
    }
    void AddNode()
    {
        var n = new GameObject("draw " + nodes.Count, typeof(RectTransform)) { hideFlags = HideFlags.DontSave };
        var rt = n.GetComponent<RectTransform>(); rt.SetParent(root, false); TopLeft(rt);
        var mask = n.AddComponent<RectMask2D>(); mask.enabled = false;
        var im = new GameObject("image", typeof(RectTransform)) { hideFlags = HideFlags.DontSave };
        var irt = im.GetComponent<RectTransform>(); irt.SetParent(rt, false); TopLeft(irt);
        var raw = im.AddComponent<RawImage>(); raw.raycastTarget = false;
        nodes.Add(rt); images.Add(raw); masks.Add(mask);
    }
    static void TopLeft(RectTransform t) { t.anchorMin = t.anchorMax = new Vector2(0, 1); t.pivot = new Vector2(0, 1); }

    public void Destroy()
    {
        if (canvas != null) { if (Application.isPlaying) Object.Destroy(canvas.gameObject); else Object.DestroyImmediate(canvas.gameObject); }
        canvas = null; group = null; root = null;
        nodes.Clear(); images.Clear(); masks.Clear(); hash = 0;
    }
}
