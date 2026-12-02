using System.Collections.Generic;
using UnityEngine;

// Marks the buildings of a place (DotMapVillage): a steady one-pixel ring in a warm yellow around each (user choice: no
// blinking), drawn just behind the building in its own slot, so whatever stands in front still covers it. It stays
// until Clear() (the app clears it on the next tap outside its plate), or for `seconds` when given.
//   DotMapHighlight.Show(place);   DotMapHighlight.Clear();
public class DotMapHighlight : MonoBehaviour
{
    static DotMapHighlight current;
    static Material mat;
    readonly List<SpriteRenderer> rings = new List<SpriteRenderer>();
    float until;
    DotMapVillage place;
    public static DotMapVillage Showing => current != null ? current.place : null;

    public static void Show(DotMapVillage place, float seconds = 0f)
    {
        Clear();
        if (place == null) return;
        if (mat == null) { var sh = Shader.Find("DotMap/Highlight"); if (sh == null) return; mat = new Material(sh) { hideFlags = HideFlags.DontSave, name = "DotMap highlight" }; }
        var go = new GameObject("DotMap highlight") { hideFlags = HideFlags.DontSave };
        current = go.AddComponent<DotMapHighlight>(); current.place = place;
        current.until = seconds > 0 ? Time.realtimeSinceStartup + seconds : float.MaxValue;
        var offsets = new[] { new Vector3(-1, 0), new Vector3(1, 0), new Vector3(0, -1), new Vector3(0, 1) };
        foreach (var b in place.buildings)
        {
            if (b == null) continue; var sr = b.GetComponent<SpriteRenderer>(); if (sr == null || sr.sprite == null) continue;
            foreach (var d in offsets)
            {
                var r = new GameObject("ring") { hideFlags = HideFlags.DontSave };
                r.transform.SetParent(b.transform, false);
                r.transform.localPosition = d + new Vector3(0, 0, 5e-6f);   // just behind the building (later objects of its row stay in front)
                var rr = r.AddComponent<SpriteRenderer>(); rr.sprite = sr.sprite; rr.sharedMaterial = mat; rr.sortingOrder = sr.sortingOrder;
                current.rings.Add(rr);
            }
        }
    }

    public static void Clear() { if (current != null) { current.Free(); Destroy(current.gameObject); current = null; } }

    void Free() { foreach (var r in rings) if (r != null) Destroy(r.gameObject); rings.Clear(); }

    void Update()
    {
        if (Time.realtimeSinceStartup >= until || place == null) { if (current == this) current = null; Free(); Destroy(gameObject); }   // over, or the map was made anew
    }

    void OnDestroy() { Free(); if (current == this) current = null; }
}
