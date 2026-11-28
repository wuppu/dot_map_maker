using UnityEngine;

// One building or tree of a generated map (see DotMapLayers). `foot` is where it stands, in the map's local units,
// for sorting characters against it or for placing colliders.
public class DotMapObject : MonoBehaviour
{
    public string kind;        // building / tree
    public string spriteName;  // pack sprite, e.g. buildings/cottage_front
    public int angle;          // pack angle 0..315 (0 = facing the camera)
    public int order;          // draw order (= sortingOrder)
    public Vector2 foot;
}
