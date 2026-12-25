using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>What a water body is. Only lakes exist; rivers, oceans and marshes will be added here.</summary>
    internal enum WaterKind { Lake = 0 }

    /// <summary>One water body: a flat outline in world X/Z metres at one world height.</summary>
    [Serializable]
    internal sealed class WaterBody
    {
        public int ID;
        public string Name = "";
        public WaterKind Kind;
        /// <summary>World Y of the water surface.</summary>
        public float Level;
        /// <summary>Outline vertices: x = world X, y = world Z. Either winding; no repeated closing vertex.</summary>
        public List<Vector2> Outline = new();

        /// <summary>Average of the outline vertices.</summary>
        internal Vector2 Centre()
        {
            var sum = Vector2.zero;
            foreach (var point in Outline) sum += point;
            return sum / Outline.Count;
        }

        /// <summary>Smallest rectangle (x = X, y = Z) holding every outline vertex.</summary>
        internal Rect Bounds()
        {
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            foreach (var point in Outline)
            {
                minX = Mathf.Min(minX, point.x); maxX = Mathf.Max(maxX, point.x);
                minZ = Mathf.Min(minZ, point.y); maxZ = Mathf.Max(maxZ, point.y);
            }
            return Rect.MinMaxRect(minX, minZ, maxX, maxZ);
        }

        /// <summary>The inclusive range of chunk indices (the X and Y in <c>World_X_Y</c>) the outline's bounds touch.</summary>
        internal void ChunkRange(out int x0, out int z0, out int x1, out int z1)
        {
            var bounds = Bounds();
            x0 = ChunkIndex(bounds.xMin);
            x1 = ChunkIndex(bounds.xMax);
            z0 = ChunkIndex(bounds.yMin);
            z1 = ChunkIndex(bounds.yMax);
        }

        private static int ChunkIndex(float metres) => Mathf.FloorToInt(metres / TerrainChunkExport.CHUNK_METRES + 0.5f);
    }

    /// <summary>Every water body of the world, saved as one file by <see cref="WaterStore"/>.</summary>
    [Serializable]
    internal sealed class WaterDocument
    {
        internal const int FORMAT = 1;
        internal const int MAX_BODIES = 64;
        internal const int MIN_VERTICES = 3;
        internal const int MAX_VERTICES = 256;
        internal const int MAX_NAME_LENGTH = 48;

        public int Format = FORMAT;
        /// <summary>The ID the next body gets; IDs are never reused.</summary>
        public int NextID = 1;
        public List<WaterBody> Bodies = new();

        /// <summary>Incremented by every change; not saved.</summary>
        internal int Version { get; private set; }

        /// <summary>Call after any edit made directly to a body.</summary>
        internal void Touch() => Version++;

        /// <summary>The body with this ID, or null.</summary>
        internal WaterBody Find(int id)
        {
            foreach (var body in Bodies)
                if (body.ID == id) return body;
            return null;
        }

        /// <summary>Adds a square lake of side <paramref name="halfSize"/> * 2 centred on <paramref name="centre"/>; null when MAX_BODIES is reached.</summary>
        internal WaterBody AddLake(string name, Vector2 centre, float level, float halfSize)
        {
            if (Bodies.Count >= MAX_BODIES) return null;
            var body = new WaterBody { ID = NextID++, Name = CleanName(name), Kind = WaterKind.Lake, Level = level };
            body.Outline.Add(centre + new Vector2(-halfSize, -halfSize));
            body.Outline.Add(centre + new Vector2(-halfSize, halfSize));
            body.Outline.Add(centre + new Vector2(halfSize, halfSize));
            body.Outline.Add(centre + new Vector2(halfSize, -halfSize));
            Bodies.Add(body);
            Version++;
            return body;
        }

        /// <summary>Removes the body with this ID; false when there is none.</summary>
        internal bool Remove(int id)
        {
            var body = Find(id);
            if (body == null) return false;
            Bodies.Remove(body);
            Version++;
            return true;
        }

        /// <summary>Trims the name (null becomes empty) and cuts it to MAX_NAME_LENGTH characters.</summary>
        internal static string CleanName(string name)
        {
            name = (name ?? "").Trim();
            return name.Length > MAX_NAME_LENGTH ? name.Substring(0, MAX_NAME_LENGTH) : name;
        }
    }
}
