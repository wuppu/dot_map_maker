using UnityEngine;

// Lives on the hidden display camera made by DotMapPixelCamera: after that camera clears the screen, it draws the
// low-resolution map over the whole screen. Goes away by itself if its DotMapPixelCamera is gone.
[ExecuteAlways]
public class DotMapPixelDisplay : MonoBehaviour
{
    public DotMapPixelCamera source;
    void OnPostRender()
    {
        if (source != null) { source.Present(); return; }
        if (Application.isPlaying) Destroy(gameObject); else DestroyImmediate(gameObject);
    }
}
