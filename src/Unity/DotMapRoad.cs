using UnityEngine;

// One road or bridge segment of a generated map (layer_roads.csv), in the map's local units. Invisible in the game;
// drawn as a line in the Scene view (selected: thicker, with its width). Segments sharing an end point are joined.
public class DotMapRoad : MonoBehaviour
{
    public bool bridge;
    public Vector2 start, end;   // centre line, local to the map root
    public float width;

    void OnDrawGizmos() { Draw(false); }
    void OnDrawGizmosSelected() { Draw(true); }

    void Draw(bool selected)
    {
        var p = transform.parent != null ? transform.parent : transform;
        Vector3 a = p.TransformPoint(start), b = p.TransformPoint(end);
        Gizmos.color = bridge ? new Color(0.95f, 0.75f, 0.35f) : new Color(1f, 0.95f, 0.6f);
        Gizmos.DrawLine(a, b);
        if (!selected) return;
        Vector3 d = (b - a).normalized, n = new Vector3(-d.y, d.x, 0) * (width * 0.5f);
        Gizmos.color = Color.cyan;
        Gizmos.DrawLine(a + n, b + n); Gizmos.DrawLine(a - n, b - n);
        Gizmos.DrawWireSphere(a, 1f); Gizmos.DrawWireSphere(b, 1f);
    }
}
