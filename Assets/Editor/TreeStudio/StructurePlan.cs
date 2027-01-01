using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    internal enum BlockShape { Box, Polygon }

    /// <summary>What a storey's walls are made of.</summary>
    internal enum WallFinish { Ashlar, Rubble, Plaster, Timbered }

    /// <summary>What stands on top of a block's walls.</summary>
    internal enum BlockTop { None, Gable, Hip, Spire, Battlement, Balustrade, Belvedere, LeanTo }

    /// <summary>How a block is placed: on its own, against a face of another block, at a corner of one, or on top of one.</summary>
    internal enum Attach { Free, Face, Corner, Top }

    internal enum WindowForm { None, Single, Twin, Triple }

    /// <summary>The outline of a window's or door's head (and for some, its whole shape).</summary>
    internal enum WindowShape { Flat, Pointed, Round, Segmental, Ogee, Horseshoe, Stepped, Tapered, Shouldered, Circle, Lozenge, Triangle, Leaf }

    /// <summary>What dresses an opening on the wall's face.</summary>
    internal enum WindowFrame { None, Surround, Hood, Shutters, GoldSurround }

    internal enum DoorKind { None, Plain, Hood, Porch, Passage }

    /// <summary>
    /// One mass of a building: a box or a regular polygon of walls with storeys, a top (roof, battlements, a belvedere), a door and
    /// windows. A building is a list of these; later blocks hang off earlier ones, so a change to the first carries the rest with it.
    /// All sizes are metres. Faces of a box are 0 front (-z), 1 right, 2 back, 3 left; of a polygon, counted the same way round from
    /// the front face.
    /// </summary>
    [Serializable]
    internal sealed class StructureBlock
    {
        public string Name = "Block";
        public bool Optional;                    // Derive may leave it out (or bring it back)

        // placing
        public Attach Attach = Attach.Free;
        public int Parent = -1;                  // index of an earlier block
        public int Face;                         // the parent's face (Face) or corner (Corner) it stands at
        public float Along = 0.5f;               // 0..1 along that face
        public float Out = 1.5f;                 // how far the block stands out from the parent's face
        public float Into = -1f;                 // how far a box reaches back into its parent: -1 = to just short of the parent's middle
        public Vector2 Centre;                   // Free: centre on the ground; others: an extra shift (x along the face, y outward)
        public float Yaw;                        // Free only, degrees
        public float Floor;                      // height of the block's foot above the ground (Free and Face; Top puts it on the parent)

        // mass
        public BlockShape Shape = BlockShape.Box;
        public int Sides = 8;
        public float Width = 8f, Depth = 6f;     // a polygon's Width is its diameter; a Face box's depth is Out + Into instead
        public int Storeys = 2;
        public float StoreyHeight = 3f;
        public float Plinth = 0.45f;             // the ground floor stands this high; steps climb it
        public WallFinish Lower = WallFinish.Ashlar, Upper = WallFinish.Ashlar;
        public int LowerStoreys = 1;             // storeys in the Lower finish; the rest are Upper
        public float Jetty;                      // upper storeys overhang the front and back of a box by this
        public bool Open;                        // an arcade (stone) or posts (timber) instead of walls: porticos, sheds

        // stonework
        public float Batter;                     // height of a splayed foot (0 = none)
        public float BatterOut = 0.8f;
        public bool Buttresses;
        public bool Courses = true;              // string courses between storeys
        public bool GoldBand;
        public bool Arcade;                      // blind pointed arches lined in gold below the top

        // openings
        public WindowForm Windows = WindowForm.Single;
        public WindowShape WindowHead = WindowShape.Pointed;
        public bool UpperDiffers;                // upper storeys (and dormers, gables) take UpperHead instead
        public WindowShape UpperHead = WindowShape.Pointed;
        public WindowShape DoorHead = WindowShape.Pointed;
        public WindowFrame Frame = WindowFrame.None;
        public float WindowSpacing = 2.6f;       // metres between window groups
        public float WindowSill = 0.8f;          // metres above each floor
        public float WindowHeight = 0.6f;        // of the storey's height (kept under courses, eaves and corbels)
        public float WindowWidth = 1f;           // scale of each lancet's width
        public float WindowMargin = 0.6f;        // metres kept clear at each end of a face
        public float WindowOffset;               // -0.5..0.5: slides each row along the face, in window spacings
        public int WindowFaces = -1;             // one bit per face: which faces have windows
        public int WindowStoreys = -1;           // one bit per storey: which storeys have windows
        public int DoorFace = -1;
        public float DoorAlong = 0.5f;
        public DoorKind Door = DoorKind.Plain;
        public bool GrandStair;                  // a wide flight with balustrades up to the door
        public bool FeatureGable;                // a big triple window in the front gable (Gable roof across the front)

        // top
        public BlockTop Top = BlockTop.Gable;
        public bool RidgeAcross;                 // Gable/Hip: ridge runs front to back instead of along the width
        public float Pitch = 50f;
        public float Overhang = 0.45f;
        public int Roof = StructureLayer.SLATE;
        public bool Spire;                       // Battlement: a pointed roof inside the merlons
        public int Dormers;
        public int Chimneys;
        public bool Finials = true;

        public StructureBlock Clone() => (StructureBlock)MemberwiseClone();
    }

    /// <summary>
    /// What a culture builds its openings with: the window heads, door heads, window groups and frames it uses. Derive picks from these.
    /// Only Eldani for now; each later culture gets a generator of its own (Ryan, 1 Jan), not just another palette here.
    /// </summary>
    internal sealed class StructureStyle
    {
        public string Name;
        public WindowShape[] Windows;
        public WindowShape[] Doors;
        public WindowForm[] Groups;
        public WindowFrame[] Frames;
        public float Width = 1f;                 // how wide this culture's windows are, against the default

        private static readonly StructureStyle[] All =
        {
            new StructureStyle { Name = "Eldani", Windows = new[] { WindowShape.Pointed, WindowShape.Ogee, WindowShape.Pointed }, Doors = new[] { WindowShape.Pointed, WindowShape.Round },
                Groups = new[] { WindowForm.Single, WindowForm.Twin, WindowForm.Triple }, Frames = new[] { WindowFrame.None, WindowFrame.Surround, WindowFrame.GoldSurround } },
        };

        public static IReadOnlyList<StructureStyle> Styles => All;

        public static StructureStyle Find(string name)
        {
            foreach (var s in All)
                if (s.Name == name) return s;
            return All[0];
        }
    }

    /// <summary>What a Derive may change. Locked parts keep the preset's values.</summary>
    [Flags]
    internal enum DeriveLock { None = 0, Size = 1, Layout = 2, Roofs = 4, Finish = 8, Openings = 16 }

    /// <summary>A whole building: blocks in a style. The studio keeps one of these per structure, with the seed it was derived with.</summary>
    [Serializable]
    internal sealed class StructurePlan
    {
        public string Name = "Structure";
        public string Style = "Eldani";
        public int Seed = 1;
        public StructureCondition Condition = StructureCondition.Standard;   // standard, weathered, damaged or ruined (StructureDecay.cs)
        public float GoldTrim = 1f;              // 0 leaves the gold off (plain stone trims)
        public List<StructureBlock> Blocks = new List<StructureBlock>();

        public StructurePlan Clone()
        {
            var p = (StructurePlan)MemberwiseClone();
            p.Blocks = new List<StructureBlock>();
            foreach (var b in Blocks) p.Blocks.Add(b.Clone());
            return p;
        }

        /// <summary>
        /// A new building from this one: sizes, storeys, roofs, windows, finishes and optional blocks vary by up to amount (0..1) from the
        /// seed, inside what the style allows, and blocks stay attached where they were. The same seed always gives the same building.
        /// </summary>
        public StructurePlan Derive(int seed, float amount = 0.5f, DeriveLock locks = DeriveLock.None)
        {
            var p = Clone();
            p.Seed = seed;
            var rng = new System.Random(seed * 7919 + 17);
            float R(float spread) => 1f + ((float)rng.NextDouble() * 2f - 1f) * spread * amount;
            bool Chance(float c) => rng.NextDouble() < c * amount;
            var flip = (locks & DeriveLock.Layout) == 0 && rng.NextDouble() < 0.5;
            for (var i = 0; i < p.Blocks.Count; i++)
            {
                var b = p.Blocks[i];
                if ((locks & DeriveLock.Size) == 0)
                {
                    b.Width = Mathf.Max(1.2f, b.Width * R(0.25f));
                    b.Depth = Mathf.Max(1.2f, b.Depth * R(0.25f));
                    b.StoreyHeight = Mathf.Clamp(b.StoreyHeight * R(0.08f), 2.3f, 4.5f);
                    if (b.Storeys > 1 || b.Top == BlockTop.Battlement)
                        if (Chance(0.5f)) b.Storeys = Mathf.Clamp(b.Storeys + (rng.Next(2) == 0 ? -1 : 1), 1, 6);
                    if (b.LowerStoreys > b.Storeys) b.LowerStoreys = b.Storeys;
                    if (b.Shape == BlockShape.Polygon && Chance(0.3f)) b.Sides = new[] { 4, 6, 8, 8, 12 }[rng.Next(5)];
                    if (b.Batter > 0.05f) { b.Batter = Mathf.Max(0.8f, b.Batter * R(0.35f)); b.BatterOut = Mathf.Clamp(b.BatterOut * R(0.35f), 0.2f, 1.2f); }
                }

                if ((locks & DeriveLock.Layout) == 0)
                {
                    if (b.Attach == Attach.Face) b.Along = Mathf.Clamp(b.Along + ((float)rng.NextDouble() - 0.5f) * 0.3f * amount, 0.15f, 0.85f);
                    if (b.Optional && i > 0) b.Storeys = Chance(0.4f) ? 0 : Mathf.Max(1, b.Storeys);   // 0 storeys = left out
                    if (flip && b.Attach != Attach.Free && b.Parent >= 0)
                    {
                        // mirror left for right: faces and corners of the parent count the other way round
                        var sides = p.Blocks[b.Parent].Shape == BlockShape.Box ? 4 : Mathf.Clamp(p.Blocks[b.Parent].Sides, 4, 16);
                        if (b.Attach == Attach.Face) { b.Face = ((sides - b.Face) % sides + sides) % sides; b.Along = 1f - b.Along; }
                        if (b.Attach == Attach.Corner) b.Face = ((1 - b.Face) % sides + sides) % sides;
                        b.Centre.x = -b.Centre.x;
                    }

                    if (flip && b.Attach == Attach.Free) { b.Centre.x = -b.Centre.x; b.Yaw = -b.Yaw; }
                    if (flip)
                    {
                        var own = b.Shape == BlockShape.Box ? 4 : Mathf.Clamp(b.Sides, 4, 16);
                        if (b.DoorFace >= 0) b.DoorFace = (own - b.DoorFace % own) % own;
                        if (b.WindowFaces != -1)
                        {
                            var mask = 0;
                            for (var f = 0; f < own; f++)
                                if ((b.WindowFaces & (1 << f)) != 0) mask |= 1 << ((own - f) % own);
                            b.WindowFaces = mask;
                        }
                    }

                    if (flip && b.DoorFace >= 0) b.DoorAlong = 1f - b.DoorAlong;
                }

                if ((locks & DeriveLock.Roofs) == 0)
                {
                    b.Pitch = Mathf.Clamp(b.Pitch * R(0.12f), 30f, 62f);
                    if (b.Shape == BlockShape.Box && (b.Top == BlockTop.Gable || b.Top == BlockTop.Hip) && b.Attach != Attach.Face && Chance(0.35f))
                        b.Top = b.Top == BlockTop.Gable ? BlockTop.Hip : BlockTop.Gable;
                    var squat = b.Shape == BlockShape.Polygon || (b.Width < b.Depth * 1.6f && b.Depth < b.Width * 1.6f);
                    if (b.Top == BlockTop.Battlement && squat && Chance(0.4f)) b.Spire = !b.Spire;
                    if (b.Top == BlockTop.Belvedere && Chance(0.3f)) { b.Top = BlockTop.Battlement; b.Spire = true; }
                    if (b.Top == BlockTop.Spire && b.Shape == BlockShape.Polygon && Chance(0.25f)) { b.Top = BlockTop.Battlement; b.Spire = true; }
                    if (b.Top == BlockTop.Gable || b.Top == BlockTop.Hip)
                    {
                        if (Chance(0.6f)) b.Dormers = Mathf.Clamp(b.Dormers + rng.Next(-1, 2), 0, 4);
                        if (Chance(0.5f)) b.Chimneys = Mathf.Clamp(b.Chimneys + rng.Next(-1, 2), 0, 2);
                    }
                }

                if ((locks & DeriveLock.Finish) == 0 && Chance(0.3f))
                {
                    if (b.Lower == WallFinish.Ashlar && b.Upper == WallFinish.Timbered) b.LowerStoreys = Mathf.Clamp(b.LowerStoreys + rng.Next(-1, 2), 0, b.Storeys);
                    else if (b.Lower == WallFinish.Ashlar && b.Upper == WallFinish.Ashlar && !b.Open && !b.Buttresses && b.Plinth < 0.8f && b.Top != BlockTop.Battlement && b.Storeys > 1) b.Upper = WallFinish.Timbered;
                    if (b.Upper == WallFinish.Timbered && b.Jetty > 0f) b.Jetty = Mathf.Clamp(b.Jetty * R(0.5f), 0.15f, 0.6f);
                }

                if ((locks & DeriveLock.Openings) == 0)
                {
                    b.WindowSpacing = Mathf.Clamp(b.WindowSpacing * R(0.25f), 1.8f, 5.5f);
                    b.WindowWidth = Mathf.Clamp(b.WindowWidth * R(0.15f), 0.7f, 1.5f);
                    b.WindowHeight = Mathf.Clamp(b.WindowHeight * R(0.12f), 0.35f, 0.75f);
                    var style = StructureStyle.Find(p.Style);
                    if (b.Windows != WindowForm.None && Chance(0.35f)) b.Windows = style.Groups[rng.Next(style.Groups.Length)];
                    if (Chance(0.4f)) b.WindowHead = style.Windows[rng.Next(style.Windows.Length)];
                    if (Chance(0.3f)) { b.UpperDiffers = !b.UpperDiffers; b.UpperHead = style.Windows[rng.Next(style.Windows.Length)]; }
                    if (Chance(0.3f)) b.DoorHead = style.Doors[rng.Next(style.Doors.Length)];
                    if (Chance(0.3f)) b.Frame = style.Frames[rng.Next(style.Frames.Length)];
                    if (b.Buttresses == false && b.Top == BlockTop.Battlement && Chance(0.3f)) b.Buttresses = true;
                    if (b.Courses && Chance(0.3f)) b.GoldBand = !b.GoldBand;
                    if (b.Top == BlockTop.Battlement || b.Top == BlockTop.Belvedere)
                        if (Chance(0.3f)) b.Arcade = !b.Arcade;
                }
            }

            return p;
        }
    }
}
