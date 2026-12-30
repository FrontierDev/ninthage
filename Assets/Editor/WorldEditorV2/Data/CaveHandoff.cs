using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Joins a cave's path and stream to the land's roads and rivers at the mouth. What was drawn outside runs into the cave: a road
    /// or river that ends at the mouth is taken up by the cave's path or stream. What was made inside runs out: the cave gives the
    /// land one road or river that starts at the mouth, and the Roads and Water tabs carry it on from there. Each is made once and
    /// then only moved with the mouth. A road drawn on the land up to a mouth (anywhere along a walked-in mouth's approach, or
    /// near a hole) has its end moved to the mouth's doorstep, so its level meets the cave's floor, and the cave's path takes its
    /// width; no road is then made for the cave. No road node is left over a hole.
    /// </summary>
    internal static class CaveHandoff
    {
        private const float REACH = 8f;       // metres from the node outside the mouth that a road's or river's end counts as at the mouth
        private const float ONWARD = 8f;      // metres on from that node to the second node a new road or river needs
        private const float SNAPPED = 0.5f;   // metres within which a road's end already lies at a mouth's doorstep

        /// <summary>
        /// Moves the end of each road drawn up to a mouth (<see cref="CaveMouth.Takes"/>) to the mouth's doorstep
        /// (<see cref="CaveMouth.Doorstep"/>), and any road node over a hole out to its rim. A moved road's course is worked out
        /// again in the Roads tab. Returns the widest of those roads' widths, or 0 when none is drawn up to a mouth.
        /// </summary>
        internal static float MeetRoads(Cave cave, CaveMouths mouths, List<string> notes)
        {
            var widest = 0f;
            if (mouths == null) return widest;
            try
            {
                var document = RoadStore.Open();
                foreach (var mouth in mouths.All) RoadStore.Load(document, RegionFiles.Of(new Vector2(mouth.Lip.x, mouth.Lip.z)));
                var changed = false;
                foreach (var road in document.Roads)
                {
                    if (road.Nodes.Count == 0) continue;
                    var moved = false;
                    foreach (var mouth in mouths.All)
                    {
                        if (road.ID != cave.HandoffRoad)
                            foreach (var end in new[] { 0, road.Nodes.Count - 1 })
                            {
                                var place = road.Nodes[end].Position;
                                if (!mouth.Takes(place)) continue;
                                widest = Mathf.Max(widest, road.Width);
                                var door = mouth.Doorstep(place);
                                if ((place - door).magnitude <= SNAPPED) continue;
                                road.Nodes[end].Position = door;
                                moved = true;
                                notes.Add($"Moved the end of road {road.ID} to the mouth at node {mouth.Node + 1}. Work out its course and apply it again in the Roads tab.");
                            }
                        if (!mouth.InGround) continue;
                        var middle = new Vector2(mouth.Lip.x, mouth.Lip.z);
                        foreach (var node in road.Nodes)
                        {
                            if ((node.Position - middle).magnitude >= mouth.RimRadius - SNAPPED) continue;
                            node.Position = mouth.Doorstep(node.Position);
                            moved = true;
                            notes.Add($"Moved a node of road {road.ID} out of the hole at node {mouth.Node + 1}, to its rim.");
                        }
                    }
                    if (!moved) continue;
                    road.Solver = 0;   // the Roads tab works out its course again
                    changed = true;
                }
                if (changed) RoadStore.Save(document);
            }
            catch (Exception exception) when (exception is IOException || exception is InvalidOperationException || exception is ArgumentException)
            {
                notes.Add($"The roads at the mouths could not be met: {exception.Message}");
            }
            return widest;
        }

        /// <summary>Whether a river drawn on the land ends at the mouth, so a stream can run in there.</summary>
        internal static bool RiverAt(CaveMouth mouth)
        {
            if (!WaterStore.Exists()) return false;
            foreach (var body in WaterStore.Open().Bodies)
                if (body.Kind == WaterKind.River && body.Nodes.Count > 0 && Near(body.Nodes[body.Nodes.Count - 1].Position, mouth)) return true;
            return false;
        }

        /// <summary>
        /// Gives the land a road from the mouth when the cave has paths and no road of the land ends there, and a river when the
        /// stream runs out of the mouth. Writes the cave's links to them. Returns what it did, one sentence each.
        /// </summary>
        internal static List<string> Join(Cave cave, CaveMouth mouth, bool paths, bool runsOut)
        {
            var notes = new List<string>();
            if (paths)
                try
                {
                    JoinRoad(cave, mouth, notes);
                }
                catch (Exception exception) when (exception is IOException || exception is InvalidOperationException || exception is ArgumentException)
                {
                    notes.Add($"The path could not be handed to the roads: {exception.Message}");
                }
            if (runsOut)
                try
                {
                    JoinRiver(cave, mouth, notes);
                }
                catch (Exception exception) when (exception is IOException || exception is InvalidOperationException || exception is ArgumentException)
                {
                    notes.Add($"The stream could not be handed to the rivers: {exception.Message}");
                }
            return notes;
        }

        /// <summary>
        /// Takes back the road and river the cave gave the land, each only while it is still as the cave made it, with the two nodes
        /// it was given. One that has been carried on since is the Roads or Water tab's now, and stays. Returns what it did, one
        /// sentence each.
        /// </summary>
        internal static List<string> Remove(Cave cave)
        {
            var notes = new List<string>();
            try
            {
                if (cave.HandoffRoad > 0)
                {
                    var document = RoadStore.Open();
                    var road = document.Find(cave.HandoffRoad);
                    if (road != null && road.Nodes.Count > 2) notes.Add($"Left road {road.ID} in place: it has been carried on.");
                    else if (road != null)
                    {
                        document.Remove(road);
                        RoadStore.Save(document);
                        notes.Add($"Removed road {road.ID}, which the cave made.");
                    }
                }
                if (cave.HandoffRiver > 0 && WaterStore.Exists())
                {
                    var document = WaterStore.Open();
                    var river = document.Find(cave.HandoffRiver);
                    if (river != null && river.Nodes.Count > 2) notes.Add($"Left river {river.ID} in place: it has been carried on.");
                    else if (river != null)
                    {
                        document.Remove(river.ID);
                        WaterStore.Save(document);
                        notes.Add($"Removed river {river.ID}, which the cave made.");
                    }
                }
            }
            catch (Exception exception) when (exception is IOException || exception is InvalidDataException || exception is InvalidOperationException || exception is ArgumentException)
            {
                notes.Add($"The road or river the cave made could not be taken back: {exception.Message}");
            }
            return notes;
        }

        private static void JoinRoad(Cave cave, CaveMouth mouth, List<string> notes)
        {
            var document = RoadStore.Open();
            var outside = new Vector2(mouth.Outside.x, mouth.Outside.z);
            var onward = outside + new Vector2(mouth.Outward.x, mouth.Outward.z) * ONWARD;
            var own = cave.HandoffRoad > 0 ? document.Find(cave.HandoffRoad) : null;
            foreach (var road in document.Roads)
            {
                if (road == own || road.Nodes.Count == 0) continue;
                if (!mouth.Takes(road.Nodes[0].Position) && !mouth.Takes(road.Nodes[road.Nodes.Count - 1].Position)) continue;
                // Drawn outside: it runs in. The road the cave made for itself goes, if it is still only as the cave made it.
                if (own != null && own.Nodes.Count <= 2)
                {
                    document.Remove(own);
                    cave.HandoffRoad = 0;
                    RoadStore.Save(document);
                    notes.Add($"Removed road {own.ID}, which the cave made: road {road.ID} runs in instead.");
                }
                return;
            }
            if (own != null)
            {
                if (own.Nodes[0].Position == outside) return;
                own.Nodes[0].Position = outside;
                own.Solver = 0;   // the Roads tab works out its course again
                notes.Add($"Moved the start of road {own.ID} to the mouth.");
            }
            else
            {
                RoadStore.Load(document, RegionFiles.Of(outside));
                own = document.Add(RoadKind.DirtPath, new[] { outside, onward });
                own.Name = $"{(string.IsNullOrWhiteSpace(cave.Name) ? cave.SceneName : cave.Name)} path";
                cave.HandoffRoad = own.ID;
                notes.Add($"Made road {own.ID}, a dirt path from the mouth. Carry it on in the Roads tab.");
            }
            RoadStore.Save(document);
        }

        private static void JoinRiver(Cave cave, CaveMouth mouth, List<string> notes)
        {
            var document = WaterStore.Exists() ? WaterStore.Open() : new WaterDocument();
            var outside = new Vector2(mouth.Outside.x, mouth.Outside.z);
            var onward = outside + new Vector2(mouth.Outward.x, mouth.Outward.z) * ONWARD;
            var own = cave.HandoffRiver > 0 ? document.Find(cave.HandoffRiver) : null;
            if (own != null && own.Kind == WaterKind.River && own.Nodes.Count > 0)
            {
                if (own.Nodes[0].Position == outside) return;
                own.Nodes[0].Position = outside;
                own.Stale = true;
                document.Touch();
                notes.Add($"Moved the start of river {own.ID} to the mouth.");
            }
            else
            {
                own = document.AddRiver($"{(string.IsNullOrWhiteSpace(cave.Name) ? cave.SceneName : cave.Name)} stream");
                own.Nodes.Add(new RiverNode { Position = outside });
                own.Nodes.Add(new RiverNode { Position = onward });
                cave.HandoffRiver = own.ID;
                notes.Add($"Made river {own.ID}, running out of the mouth. Carry it on in the Water tab.");
            }
            WaterStore.Save(document);
        }

        private static bool Near(Vector2 place, CaveMouth mouth) => (place - new Vector2(mouth.Outside.x, mouth.Outside.z)).magnitude <= REACH;
    }
}
