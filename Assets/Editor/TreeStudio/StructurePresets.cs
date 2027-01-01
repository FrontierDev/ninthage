using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Starting plans in the Eldani way (Ryan's eight target images of 1 Jan 2027): pale ashlar with gold trim, pointed lancets, slate
    /// roofs with flared eaves, half-timber over stone in the country. Each is a handful of blocks; Derive makes new buildings from them.
    /// </summary>
    internal static class StructurePresets
    {
        internal static readonly string[] Names = { "Farmhouse", "Tavern", "Country mansion", "Country tower", "Castle tower", "Castle wall", "Gatehouse", "Castle keep" };

        internal static StructurePlan Make(string name)
        {
            switch (name)
            {
                case "Farmhouse": return Farmhouse();
                case "Tavern": return Tavern();
                case "Country mansion": return Mansion();
                case "Country tower": return CountryTower();
                case "Castle tower": return CastleTower();
                case "Castle wall": return CastleWall();
                case "Gatehouse": return Gatehouse();
                case "Castle keep": return Keep();
                default: return Farmhouse();
            }
        }

        private static StructurePlan Plan(string name, params StructureBlock[] blocks) => new StructurePlan { Name = name, Blocks = new List<StructureBlock>(blocks) };

        // A stone ground floor under a jettied half-timbered one.
        private static StructureBlock Country(string name, float w, float d) => new StructureBlock
        {
            Name = name, Width = w, Depth = d, Storeys = 2, StoreyHeight = 2.8f, Plinth = 0.35f, Lower = WallFinish.Rubble, Upper = WallFinish.Timbered,
            LowerStoreys = 1, Jetty = 0.3f, Courses = false, Windows = WindowForm.Single, WindowSpacing = 2.8f, Top = BlockTop.Gable, Pitch = 52f, Overhang = 0.5f,
            DoorHead = WindowShape.Round,
        };

        private static StructureBlock Wing(string name, int parent, int face, float along, float width, float out_) => new StructureBlock
        {
            Name = name, Attach = Attach.Face, Parent = parent, Face = face, Along = along, Width = width, Out = out_,
            Top = BlockTop.Gable, RidgeAcross = true, Pitch = 54f, Overhang = 0.45f,
        };

        private static StructureBlock Castle(string name) => new StructureBlock
        {
            Name = name, Lower = WallFinish.Ashlar, Upper = WallFinish.Ashlar, LowerStoreys = 9, Courses = true, GoldBand = true, Arcade = true,
            Buttresses = true, Windows = WindowForm.Single, WindowSpacing = 3f, Top = BlockTop.Battlement, Batter = 3f, BatterOut = 0.85f, Plinth = 0.5f,
            Frame = WindowFrame.GoldSurround,
        };

        private static StructurePlan Farmhouse()
        {
            var house = Country("House", 10.5f, 6.2f);
            house.LowerStoreys = 0;
            house.Chimneys = 1;
            var wing = Wing("Cross wing", 0, 0, 0.68f, 4.6f, 1.1f);
            wing.Storeys = 2; wing.StoreyHeight = 2.8f; wing.Plinth = 0.35f; wing.Lower = WallFinish.Rubble; wing.Upper = WallFinish.Timbered; wing.LowerStoreys = 1;
            wing.Courses = false; wing.FeatureGable = true; wing.Windows = WindowForm.Single; wing.DoorFace = 0; wing.Door = DoorKind.Hood;
            var shed = new StructureBlock
            {
                Name = "Shed", Optional = true, Attach = Attach.Face, Parent = 0, Face = 1, Along = 0.55f, Out = 3.2f, Into = 0.05f, Width = 5f, Storeys = 1,
                StoreyHeight = 2.5f, Plinth = 0f, Open = true, Lower = WallFinish.Timbered, Upper = WallFinish.Timbered, Top = BlockTop.LeanTo, Pitch = 22f, Overhang = 0.3f,
                Windows = WindowForm.None, Courses = false,
            };
            return Plan("Farmhouse", house, wing, shed);
        }

        private static StructurePlan Tavern()
        {
            var house = Country("Tavern", 12f, 6.5f);
            house.StoreyHeight = 2.9f; house.Plinth = 0.45f; house.Lower = WallFinish.Ashlar; house.Jetty = 0.4f;
            house.Windows = WindowForm.Twin; house.WindowSpacing = 2.6f; house.Dormers = 2; house.Chimneys = 2;
            var wing = Wing("Cross wing", 0, 0, 0.74f, 5.2f, 1.0f);
            wing.Storeys = 2; wing.StoreyHeight = 2.9f; wing.Plinth = 0.45f; wing.Lower = WallFinish.Ashlar; wing.Upper = WallFinish.Timbered; wing.LowerStoreys = 1;
            wing.Jetty = 0.4f; wing.Courses = false; wing.Windows = WindowForm.Twin; wing.DoorFace = 0; wing.Door = DoorKind.Hood; wing.Pitch = 56f;
            return Plan("Tavern", house, wing);
        }

        private static StructurePlan Mansion()
        {
            var hall = new StructureBlock
            {
                Name = "Hall", Width = 16f, Depth = 9f, Storeys = 2, StoreyHeight = 3.4f, Plinth = 1.0f, LowerStoreys = 2, Top = BlockTop.Hip, Pitch = 48f,
                Overhang = 0.5f, Dormers = 2, Chimneys = 2, Windows = WindowForm.Single, WindowSpacing = 2.6f, Courses = true,
            };
            var centre = Wing("Centre", 0, 0, 0.6f, 6f, 1.6f);
            centre.Storeys = 2; centre.StoreyHeight = 3.4f; centre.Plinth = 1.0f; centre.LowerStoreys = 2; centre.FeatureGable = true;
            centre.Windows = WindowForm.Twin; centre.DoorFace = 0; centre.Door = DoorKind.Plain; centre.Pitch = 52f;
            var portico = new StructureBlock
            {
                Name = "Portico", Optional = true, Attach = Attach.Face, Parent = 1, Face = 0, Along = 0.5f, Out = 2.6f, Into = 0.05f, Width = 5.6f, Storeys = 1,
                StoreyHeight = 3.3f, Plinth = 1.0f, Open = true, Top = BlockTop.Balustrade, DoorFace = 0, GrandStair = true, Windows = WindowForm.None,
            };
            var turret = new StructureBlock
            {
                Name = "Turret", Attach = Attach.Corner, Parent = 0, Face = 0, Out = 0.35f, Shape = BlockShape.Polygon, Sides = 8, Width = 4.6f, Storeys = 2,
                StoreyHeight = 3.4f, Plinth = 0.9f, Batter = 1.5f, BatterOut = 0.35f, Top = BlockTop.Spire, Pitch = 60f, Overhang = 0.4f, Windows = WindowForm.Single,
            };
            var east = Wing("East wing", 0, 0, 0.9f, 4.4f, 0.9f);
            east.Optional = true; east.Storeys = 2; east.StoreyHeight = 3.4f; east.Plinth = 1.0f; east.LowerStoreys = 2; east.Pitch = 56f;
            var little = new StructureBlock
            {
                Name = "East turret", Optional = true, Attach = Attach.Corner, Parent = 4, Face = 1, Out = 0.2f, Shape = BlockShape.Polygon, Sides = 6, Width = 2.6f,
                Storeys = 2, StoreyHeight = 3.0f, Plinth = 0.9f, Top = BlockTop.Spire, Pitch = 62f, Overhang = 0.3f,
            };
            return Plan("Country mansion", hall, centre, portico, turret, east, little);
        }

        private static StructurePlan CountryTower()
        {
            var t = Castle("Tower");
            t.Width = 5.2f; t.Depth = 5.2f; t.Storeys = 3; t.StoreyHeight = 3.1f; t.DoorFace = 0; t.Door = DoorKind.Porch; t.Top = BlockTop.Belvedere; t.Pitch = 40f;
            return Plan("Country tower", t);
        }

        private static StructurePlan CastleTower()
        {
            var t = Castle("Tower");
            t.Shape = BlockShape.Polygon; t.Sides = 8; t.Width = 6.6f; t.Storeys = 3; t.StoreyHeight = 3.3f; t.Batter = 3.2f; t.BatterOut = 0.9f;
            t.DoorFace = 0; t.Door = DoorKind.Porch;
            return Plan("Castle tower", t);
        }

        private static StructurePlan CastleWall()
        {
            var w = Castle("Wall");
            w.Width = 11f; w.Depth = 2.4f; w.Storeys = 2; w.StoreyHeight = 2.7f; w.Batter = 0.85f; w.BatterOut = 0.3f; w.WindowSpacing = 5f; w.GoldBand = false;
            return Plan("Castle wall", w);
        }

        private static StructurePlan Gatehouse()
        {
            var g = Castle("Gate");
            g.Width = 6.4f; g.Depth = 4f; g.Storeys = 2; g.StoreyHeight = 3.2f; g.Batter = 0.85f; g.BatterOut = 0.3f; g.Buttresses = false; g.Windows = WindowForm.None;
            g.DoorFace = 0; g.Door = DoorKind.Passage; g.Plinth = 0.2f;
            var left = Castle("Left tower");
            left.Attach = Attach.Face; left.Parent = 0; left.Face = 3; left.Out = 5.1f; left.Shape = BlockShape.Polygon; left.Sides = 8; left.Width = 6.2f;
            left.Storeys = 3; left.StoreyHeight = 3.2f; left.Batter = 3.2f; left.BatterOut = 0.9f;
            var right = left.Clone();
            right.Name = "Right tower"; right.Face = 1;
            return Plan("Gatehouse", g, left, right);
        }

        private static StructurePlan Keep()
        {
            var keep = Castle("Keep");
            keep.Width = 10f; keep.Depth = 9f; keep.Storeys = 4; keep.StoreyHeight = 3.3f; keep.Plinth = 0.6f; keep.Batter = 2.6f; keep.BatterOut = 0.7f;
            keep.Windows = WindowForm.Twin; keep.WindowSpacing = 3.2f;
            var high = Castle("High tower");
            high.Attach = Attach.Top; high.Parent = 0; high.Centre = new Vector2(0f, 1.2f); high.Width = 5.4f; high.Depth = 5.4f; high.Storeys = 2;
            high.StoreyHeight = 3.3f; high.Plinth = 0f; high.Batter = 0f; high.Buttresses = false; high.Windows = WindowForm.Triple; high.Arcade = false; high.Spire = false;
            var hall = Wing("Great hall", 0, 0, 0.5f, 6.4f, 3.6f);
            hall.Storeys = 2; hall.StoreyHeight = 3.6f; hall.Plinth = 1.4f; hall.LowerStoreys = 2; hall.FeatureGable = true; hall.Windows = WindowForm.Twin;
            hall.DoorFace = 0; hall.Door = DoorKind.Plain; hall.GrandStair = true; hall.Pitch = 55f; hall.Buttresses = true; hall.GoldBand = true;
            var plan = Plan("Castle keep", keep, high, hall);
            for (var k = 0; k < 4; k++)
            {
                var t = Castle("Turret " + (k + 1));
                t.Attach = Attach.Corner; t.Parent = 0; t.Face = k; t.Out = 0.1f; t.Shape = BlockShape.Polygon; t.Sides = 8; t.Width = 2.8f; t.Storeys = 5;
                t.StoreyHeight = 3.0f; t.Plinth = 0.6f; t.Batter = 2.6f; t.BatterOut = 0.5f; t.Buttresses = false; t.Arcade = false; t.Spire = true; t.Pitch = 62f;
                t.Optional = k >= 2;
                plan.Blocks.Add(t);
            }

            foreach (var face in new[] { 1, 3 })
            {
                var wall = Castle(face == 1 ? "East curtain" : "West curtain");
                wall.Attach = Attach.Face; wall.Parent = 0; wall.Face = face; wall.Along = 0.35f; wall.Out = 8f; wall.Into = 0.6f; wall.Width = 2.6f;
                wall.Storeys = 2; wall.StoreyHeight = 3f; wall.Batter = 1.2f; wall.BatterOut = 0.35f; wall.Buttresses = false; wall.GoldBand = false; wall.WindowSpacing = 4f;
                plan.Blocks.Add(wall);
                var tower = Castle(face == 1 ? "East tower" : "West tower");
                tower.Attach = Attach.Face; tower.Parent = plan.Blocks.Count - 1; tower.Face = 0; tower.Out = 4.3f; tower.Shape = BlockShape.Polygon; tower.Sides = 10;
                tower.Width = 5.6f; tower.Storeys = 3; tower.StoreyHeight = 3.1f; tower.Batter = 3f; tower.BatterOut = 0.8f; tower.Buttresses = true;
                plan.Blocks.Add(tower);
            }

            return plan;
        }
    }
}
