using UnityEngine;

// Put this on any sprite (a character, a cart, a new house) to make it block window light on a generated map, live.
// Its pixels (where the sprite is not transparent; the whole sprite box if the texture is not readable) stop light
// like a building, or like a tree crown.
[ExecuteAlways]   // so it also blocks light while editing the scene, not only in Play mode
[RequireComponent(typeof(SpriteRenderer))]
public class DotMapLightOccluder : MonoBehaviour
{
    public bool likeTree = false;   // trees block every ray through them; buildings let the first pixel by (their own wall)
    internal Vector3 lastPos; internal Sprite lastSprite; internal bool lastActive;

    void OnEnable() { DotMapLights.Register(this); }
    void OnDisable() { DotMapLights.Unregister(this); }
}
