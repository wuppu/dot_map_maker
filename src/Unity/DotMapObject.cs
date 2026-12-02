using UnityEngine;

// One building or tree of a generated map (see DotMapLayers). `foot` is where it stands, in the map's local units,
// for sorting characters against it or for placing colliders. Move or hide it and DotMapLights recomputes the lights.
public class DotMapObject : MonoBehaviour
{
    public string kind;        // building / tree
    public string group;       // manor (a building of the manor) / house / tree; walkers live in the houses
    public string spriteName;  // pack sprite, e.g. buildings/cottage_front
    public int angle;          // pack angle 0..315 (0 = facing the camera)
    public int order;          // the generator's draw order (kept by z inside a row)
    public int row;            // foot row, top to bottom (sortingOrder = row * 2 + 2; the odd numbers between are for walkers)
    public Vector2 foot;
    public int village;        // the village it belongs to (1-based, DotMapVillage.number); -1 = the castle's (the houses outside its gate); 0 = none

    // box on the map as generated (native px) and where in it the object stands; atlas box of its pixels
    [HideInInspector] public Vector2Int boxSize, footInBox, atlasPos;
}
