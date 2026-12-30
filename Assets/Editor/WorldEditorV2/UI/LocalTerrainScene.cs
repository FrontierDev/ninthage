using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>Finding places on the exported terrain from the Scene view, for tabs that put things on the ground.</summary>
    internal static class LocalTerrainScene
    {
        /// <summary>
        /// The place on the terrain under the mouse, whether its tile is open or only exported. Where there is neither, the place at
        /// the given height.
        /// </summary>
        internal static Vector3 OnGround(WaterGround ground, Vector2 mouse, float height)
        {
            var ray = HandleUtility.GUIPointToWorldRay(mouse);
            RaycastHit? nearest = null;
            foreach (var hit in Physics.RaycastAll(ray, 20000f))
                if (hit.collider is TerrainCollider && (nearest == null || hit.distance < nearest.Value.distance)) nearest = hit;
            if (nearest != null) return nearest.Value.point;
            if (ground != null && ground.Look(ray, out var place)) return place;
            return new Plane(Vector3.up, new Vector3(0f, height, 0f)).Raycast(ray, out var distance) ? ray.GetPoint(Mathf.Min(distance, 6000f)) : ray.GetPoint(100f);
        }

        /// <summary>A world X and Z (x, y) on the exported ground, lifted; at the fallback height where no tile is exported.</summary>
        internal static Vector3 Place(WaterGround ground, Vector2 place, float fallback, float lift = 0f)
        {
            var height = ground != null && ground.Height(place.x, place.y, out var found) ? found : fallback;
            return new Vector3(place.x, height + lift, place.y);
        }
    }
}
