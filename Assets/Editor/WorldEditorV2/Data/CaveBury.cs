using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Keeps a cave under the ground: lowers every chamber and passage section that comes nearer the ground above it than
    /// <see cref="CaveField.COVER"/> metres of rock (with room for the walls' noise and the rounded joins), so the cave never
    /// breaks back out of the land away from its mouth, and the bake never has to press a roof down to keep it in. It only ever
    /// lowers, and it keeps the cave walkable from the mouth, which stays where it is: no stretch of a passage may climb more
    /// steeply than <see cref="GRADE"/> (or than it did before, if that was more), and the end of a passage stays at the same height
    /// over the chamber or passage it opens into. So a piece goes down only as far as the pieces it joins let it; where that is
    /// not deep enough (the entrance cannot climb to the mouth from any deeper), it says so.
    /// </summary>
    internal static class CaveBury
    {
        private const float GRADE = 0.28f;        // the steepest a passage may climb after lowering, as the layouts climb between chambers: where
                                                  // a passage bends, the rounded end of one stretch reaches about 3 m past the bend at the
                                                  // bend's level, so a steeper climb leaves a step there too high to walk up
        private const float JOIN = 1f;            // metres more, for the rounded creases where pieces meet
        private const float SAMPLE = 3f;          // metres between the ground samples over a chamber
        private const float TIE = 0.3f;           // metres a passage's end may come to differ from what it opens into
        private const float RAMP_SLACK = 0.5f;    // metres a section of the ramp down a shaft may lie off the ramp's round
        private const int ROUNDS = 3000;          // the most rounds; each lowers something or the work is done

        // One chamber or section: how high its floor is, how high it may stay, and what holds it up.
        private sealed class Piece
        {
            internal float Y, Was, Most;
            internal bool Fixed;
            internal bool Mouth;                  // near the ground on purpose: the entrance's first stretch from the mouth
            internal readonly List<(int Other, float Offset, float Slack)> Held = new();   // Y >= other's Y + Offset - Slack
        }

        /// <summary>
        /// Lowers what lies too near the ground, and says what it lowered, or could not, one line for each chamber or passage.
        /// Nothing is done, and nothing said, where no ground is exported.
        /// </summary>
        internal static List<string> Bury(Cave cave, GroundAt ground)
        {
            var notes = new List<string>();
            if (ground == null || cave.Chambers.Count + cave.Passages.Count == 0) return notes;
            var cover = CaveField.COVER + Mathf.Max(0f, cave.Roughness) + JOIN;

            // The pieces: the chambers, then every passage's sections in order.
            var pieces = new List<Piece>();
            foreach (var chamber in cave.Chambers)
                pieces.Add(new Piece { Y = chamber.Floor.y, Was = chamber.Floor.y, Most = Lowest(ground, chamber) - cover - chamber.Size.y });
            var first = new int[cave.Passages.Count];
            for (var p = 0; p < cave.Passages.Count; p++)
            {
                first[p] = pieces.Count;
                foreach (var section in cave.Passages[p].Sections)
                    pieces.Add(new Piece { Y = section.Floor.y, Was = section.Floor.y, Most = Lowest(ground, section.Floor, section.Width * 0.5f + 2f) - cover - section.Height });
            }
            void Hold(int a, int b, float offset, float slack)
            {
                pieces[a].Held.Add((b, offset, slack));
                pieces[b].Held.Add((a, -offset, slack));
            }
            for (var p = 0; p < cave.Passages.Count; p++)
            {
                var sections = cave.Passages[p].Sections;
                if (sections.Count == 0) continue;
                // Each stretch climbs no more steeply than GRADE, or than it did.
                for (var j = 0; j + 1 < sections.Count; j++)
                {
                    var run = Mathf.Max(0.5f, new Vector2(sections[j + 1].Floor.x - sections[j].Floor.x, sections[j + 1].Floor.z - sections[j].Floor.z).magnitude);
                    Hold(first[p] + j, first[p] + j + 1, 0f, Mathf.Max(GRADE * run, Mathf.Abs(sections[j + 1].Floor.y - sections[j].Floor.y)));
                }
                // Each end stays at its height over the chamber or passage it opens into.
                foreach (var j in new[] { 0, sections.Count - 1 })
                {
                    var host = HostOf(cave, p, sections[j].Floor);
                    var other = host.Chamber >= 0 ? host.Chamber : host.Passage >= 0 ? first[host.Passage] + host.Section : -1;
                    if (other >= 0) Hold(first[p] + j, other, sections[j].Floor.y - pieces[other].Y, TIE);
                }
            }
            if (cave.Entrance >= 0 && cave.Entrance < cave.Passages.Count && cave.Passages[cave.Entrance].Sections.Count > 0)
            {
                var sections = cave.Passages[cave.Entrance].Sections;
                var mouth = first[cave.Entrance] + sections.Count - 1;
                pieces[mouth].Fixed = true;
                // The ramp down a shaft's walls stays where it is: it comes up to the ground on purpose, and the shaft is built round
                // it. It is the sections from the mouth in that keep the mouth's distance from the shaft's middle.
                if (cave.Shaft.Any)
                {
                    float Ring(Vector3 floor)
                    {
                        var middle = cave.Shaft.Middle(floor.y);
                        return new Vector2(floor.x - middle.x, floor.z - middle.z).magnitude;
                    }
                    var ring = Ring(sections[sections.Count - 1].Floor);
                    for (var j = sections.Count - 1; j >= 0 && Mathf.Abs(Ring(sections[j].Floor) - ring) < RAMP_SLACK; j--)
                        pieces[first[cave.Entrance] + j].Fixed = true;
                }
                // From the mouth in, until the first section that is deep enough, it is near the ground on purpose.
                for (var i = mouth; i >= first[cave.Entrance] && pieces[i].Y > pieces[i].Most + 0.01f; i--) pieces[i].Mouth = true;
            }

            // Each piece goes down towards its limit, as far as the pieces that hold it let it; they go down in turn. Repeat until
            // nothing moves: everything only ever goes down, so this ends.
            for (var round = 0; round < ROUNDS; round++)
            {
                var moved = false;
                for (var k = 0; k < pieces.Count; k++)
                {
                    var piece = pieces[round % 2 == 0 ? k : pieces.Count - 1 - k];
                    if (piece.Fixed) continue;
                    var y = Mathf.Min(piece.Y, piece.Most);
                    foreach (var (other, offset, slack) in piece.Held) y = Mathf.Max(y, pieces[other].Y + offset - slack);
                    if (y >= piece.Y - 0.005f) continue;
                    piece.Y = y;
                    moved = true;
                }
                if (!moved) break;
            }

            // Write the heights back, and say what went down and what could not go down far enough.
            for (var i = 0; i < cave.Chambers.Count; i++)
            {
                var chamber = cave.Chambers[i];
                chamber.Floor = new Vector3(chamber.Floor.x, pieces[i].Y, chamber.Floor.z);
                Tell(notes, $"Chamber {i + 1}", new[] { pieces[i] });
            }
            for (var p = 0; p < cave.Passages.Count; p++)
            {
                var sections = cave.Passages[p].Sections;
                var own = new List<Piece>();
                for (var j = 0; j < sections.Count; j++)
                {
                    var piece = pieces[first[p] + j];
                    sections[j].Floor = new Vector3(sections[j].Floor.x, piece.Y, sections[j].Floor.z);
                    own.Add(piece);
                }
                Tell(notes, p == cave.Entrance ? $"Passage {p + 1}, the entrance," : $"Passage {p + 1}", own);
            }
            return notes;
        }

        // One line for a chamber or passage: how far it went down, and how much too near the ground it still is, if it is.
        private static void Tell(List<string> notes, string what, IEnumerable<Piece> pieces)
        {
            float drop = 0f, over = 0f;
            foreach (var piece in pieces)
            {
                drop = Mathf.Max(drop, piece.Was - piece.Y);
                if (!piece.Mouth) over = Mathf.Max(over, piece.Y - piece.Most);
            }
            if (over > 0.5f)
                notes.Add($"{what} lies up to {over:0.#} m too near the ground: any deeper and it could not be reached from the mouth. Turn the entrance, or lay the cave out deeper.");
            else if (drop > 0.05f)
                notes.Add($"{what} was lowered up to {drop:0.#} m to keep {CaveField.COVER:0} m of rock under the ground.");
        }

        // What a place at a passage's end lies in.
        private readonly struct Host
        {
            internal static readonly Host None = new(-1, -1, -1);
            internal readonly int Chamber, Passage, Section;
            internal Host(int chamber, int passage, int section)
            {
                Chamber = chamber;
                Passage = passage;
                Section = section;
            }
        }

        // The chamber a passage's end lies in, or else the nearest section of another passage whose open air it lies in.
        private static Host HostOf(Cave cave, int own, Vector3 floor)
        {
            var place = floor + Vector3.up;
            for (var i = 0; i < cave.Chambers.Count; i++)
                if (CaveShape.Chamber(cave.Chambers[i], place) < 0f) return new Host(i, -1, -1);
            for (var p = 0; p < cave.Passages.Count; p++)
            {
                if (p == own || CaveShape.Passage(cave.Passages[p], place) >= 0f) continue;
                var sections = cave.Passages[p].Sections;
                var nearest = 0;
                for (var j = 1; j < sections.Count; j++)
                    if ((sections[j].Floor - floor).sqrMagnitude < (sections[nearest].Floor - floor).sqrMagnitude) nearest = j;
                return new Host(-1, p, nearest);
            }
            return Host.None;
        }

        // The lowest ground over a chamber: its turned box, bowed out by Bulge, and 2 m round it.
        private static float Lowest(GroundAt ground, CaveChamber chamber)
        {
            var half = new Vector2(chamber.Size.x, chamber.Size.z) * (0.5f * (1f + chamber.Bulge)) + Vector2.one * 2f;
            var turn = chamber.Turn;
            var lowest = float.MaxValue;
            for (var x = -half.x; x <= half.x + 0.01f; x += Mathf.Min(SAMPLE, half.x))
                for (var z = -half.y; z <= half.y + 0.01f; z += Mathf.Min(SAMPLE, half.y))
                {
                    var place = chamber.Floor + turn * new Vector3(x, 0f, z);
                    if (ground(place.x, place.z, out var height)) lowest = Mathf.Min(lowest, height);
                }
            return lowest == float.MaxValue ? float.MaxValue / 4f : lowest;
        }

        // The lowest ground within a radius of a place: its middle and eight points round it.
        private static float Lowest(GroundAt ground, Vector3 place, float radius)
        {
            var lowest = float.MaxValue;
            for (var k = -1; k < 8; k++)
            {
                var angle = k * Mathf.PI / 4f;
                var at = k < 0 ? place : place + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius;
                if (ground(at.x, at.z, out var height)) lowest = Mathf.Min(lowest, height);
            }
            return lowest == float.MaxValue ? float.MaxValue / 4f : lowest;
        }
    }
}
