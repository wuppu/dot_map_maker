using System.Collections.Generic;
using UnityEngine;

// One place of a generated map (DotMapLayers.Build): the castle, a village or a mine. Its buildings sit under this
// object (a village's houses, its inn / smithy / chapel / boathouse, a huge village's old manor; the castle's two
// pieces; a mine's entrance), so a place can be found, counted, hidden or moved as one. Villages are numbered in the
// generator's order (layer_objects.csv column `village`), mines in draw order; the names come from layer_villages.csv
// (random per map, no two alike).
public class DotMapVillage : MonoBehaviour
{
    public enum Kind { Castle, Village, Mine }
    public Kind kind = Kind.Village;
    public int number;                     // villages 1-based as in the layer table; mines 1-based in draw order; the castle 0
    public string placeName = "";          // e.g. ASHFORD (A-Z: the app writes it in its pixel letters)
    public bool ruined;                    // the ruined village (its buildings are layer group ruin)
    public Vector2 centre;                 // the middle of its buildings' feet (map local units)
    public float radius;                   // from the centre out past the farthest foot
    public List<DotMapObject> buildings = new List<DotMapObject>();

    public int HouseCount { get { int n = 0; foreach (var b in buildings) if (b != null && (b.group == "house" || b.group == "ruin")) n++; return n; } }
    public int LandmarkCount { get { int n = 0; foreach (var b in buildings) if (b != null && b.group == "special") n++; return n; } }

    /// <summary>What each building is, from its group and sprite (the app's pixel letters).</summary>
    public static string BuildingKind(DotMapObject b)
    {
        string n = b.spriteName ?? "";
        if (b.group == "ruin") return "RUIN";
        if (b.group == "mine") return "MINE";
        if (n.StartsWith("buildings/castle_", System.StringComparison.Ordinal)) return "CASTLE";
        if (b.group == "special")
        {
            if (n.Contains("inn")) return "INN";
            if (n.Contains("smithy")) return "SMITHY";
            if (n.Contains("chapel")) return "CHAPEL";
            if (n.Contains("boathouse")) return "BOATHOUSE";
            return "MANOR";   // a huge village's old manor: towers, keep and hall
        }
        return "HOUSE";   // (a house with an inn's or smithy's picture is still a home)
    }
    static readonly string[] KindOrder = { "HOUSE", "RUIN", "INN", "SMITHY", "CHAPEL", "BOATHOUSE", "MANOR", "CASTLE", "MINE" };
    /// <summary>How many buildings of each kind it has, in a fixed order, only kinds it has.</summary>
    public List<KeyValuePair<string, int>> BuildingKinds()
    {
        var counts = new Dictionary<string, int>();
        foreach (var b in buildings) if (b != null) { string k = BuildingKind(b); counts[k] = counts.TryGetValue(k, out int c) ? c + 1 : 1; }
        if (counts.ContainsKey("CASTLE")) counts["CASTLE"] = 1;   // its back and front are two pictures of one castle
        var list = new List<KeyValuePair<string, int>>();
        foreach (var k in KindOrder) if (counts.TryGetValue(k, out int c)) list.Add(new KeyValuePair<string, int>(k, c));
        return list;
    }

    /// <summary>How many buildings it has (the castle's two pictures count as one).</summary>
    public int BuildingCount { get { int n = 0; foreach (var k in BuildingKinds()) n += k.Value; return n; } }

    // after the buildings are in: the centre, the radius and whether it is the ruin
    public void Refresh()
    {
        buildings.RemoveAll(b => b == null);
        Vector2 sum = Vector2.zero; int ruins = 0;
        foreach (var b in buildings) { sum += b.foot; if (b.group == "ruin") ruins++; }
        centre = buildings.Count > 0 ? sum / buildings.Count : Vector2.zero;
        radius = 0; foreach (var b in buildings) radius = Mathf.Max(radius, Vector2.Distance(b.foot, centre));
        if (kind == Kind.Village) ruined = ruined || (buildings.Count > 0 && ruins * 2 > buildings.Count);
    }

    /// <summary>The middle of the place on the map, in world units (where the camera goes).</summary>
    public Vector3 WorldCentre
    {
        get
        {
            // the buildings' boxes, so a tall castle is centred on what you see, not on its feet
            if (buildings.Count == 0) return transform.position;
            var b = new Bounds(); bool any = false;
            foreach (var o in buildings)
            {
                if (o == null) continue; var sr = o.GetComponent<SpriteRenderer>(); if (sr == null) continue;
                if (!any) { b = sr.bounds; any = true; } else b.Encapsulate(sr.bounds);
            }
            return any ? b.center : transform.position;
        }
    }

    /// <summary>The place a building belongs to (null: none, or not under a place).</summary>
    public static DotMapVillage Of(DotMapObject o) { return o != null ? o.GetComponentInParent<DotMapVillage>() : null; }
}
