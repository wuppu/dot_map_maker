using System.Collections.Generic;
using UnityEngine;

// The trees of a map built by DotMapLayers with MergeTrees on: instead of one GameObject per tree (88,000 on a 4x map),
// each run of trees that follow each other in one foot row (no building drawn between them) is one mesh of quads cut
// from the object atlas, drawn in the generator's order (later quads over earlier ones). It looks exactly like the
// separate sprites. The trees stay where they were generated: `trees` keeps their table rows for DotMapLights
// (occluders, cover) and DotMapWalkers (sorting against feet).
[ExecuteAlways]
public class DotMapTrees : MonoBehaviour
{
    [System.NonSerialized] public List<DotMapLayers.Entry> trees = new List<DotMapLayers.Entry>();
    [System.NonSerialized] public List<Mesh> meshes = new List<Mesh>();
    public int Count => trees.Count;
    public int MeshCount => meshes.Count;

    // the meshes are made at run time, not assets: free them with the map (also called by MapObjectsView.Clear,
    // since OnDestroy does not run for an object that was never active)
    public void Free()
    {
        foreach (var m in meshes) if (m != null) { if (Application.isPlaying) Destroy(m); else DestroyImmediate(m); }
        meshes.Clear();
    }
    void OnDestroy() { Free(); }
}
