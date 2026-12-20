using System;
using System.IO;
using System.Collections.Generic;

namespace Game.Editor.WorldEditorV2.Data
{
    // Only ResampledHeightfields.Build owns this session-local worker.
    internal sealed class PreHydrologyRelief
    {
        private const byte LAND = CoastlineConditionedFields.LAND;
        private readonly Settings _settings;
        private readonly float _sea;
        private readonly float[] _secondaryWeight;
        private readonly int _width, _depth;
        private readonly float[] _weight, _axisX, _axisZ;
        private readonly float[] _coastalRidge;
        private readonly int[] _islandAt;
        private readonly IslandProfile[] _islands;

        internal readonly struct Settings : IEquatable<Settings>
        {
            internal readonly float PrimaryRelief, SecondaryRelief, RollingRelief,
                LowlandRelief, SecondaryScale, RollingScale, CoastalFade;

            internal static Settings Default => new(80f, 25f, 7f, 12f,
                360f, 140f, 96f);

            internal Settings(float primary, float secondary, float rolling,
                float lowland, float secondaryScale, float rollingScale,
                float coastalFade)
            {
                if (!Range(primary, 0f, 120f)
                    || !Range(secondary, 0f, 40f)
                    || !Range(rolling, 0f, 15f)
                    || !Range(lowland, 0f, 24f)
                    || !Range(secondaryScale, 150f, 900f)
                    || !Range(rollingScale, 64f, 320f)
                    || !Range(coastalFade, 48f, 192f))
                    throw new ArgumentOutOfRangeException(nameof(primary),
                        "Invalid landform enhancement settings.");
                PrimaryRelief = primary; SecondaryRelief = secondary;
                RollingRelief = rolling; LowlandRelief = lowland;
                SecondaryScale = secondaryScale; RollingScale = rollingScale;
                CoastalFade = coastalFade;
            }

            private static bool Range(float value, float min, float max)
                => float.IsFinite(value) && value >= min && value <= max;

            internal void WriteCheckpoint(BinaryWriter writer)
            {
                writer.Write(PrimaryRelief); writer.Write(SecondaryRelief);
                writer.Write(RollingRelief); writer.Write(LowlandRelief);
                writer.Write(SecondaryScale); writer.Write(RollingScale);
                writer.Write(CoastalFade);
            }

            internal static Settings ReadCheckpoint(BinaryReader reader)
                => new(reader.ReadSingle(), reader.ReadSingle(),
                    reader.ReadSingle(), reader.ReadSingle(),
                    reader.ReadSingle(), reader.ReadSingle(),
                    reader.ReadSingle());

            public bool Equals(Settings other)
                => PrimaryRelief == other.PrimaryRelief
                    && SecondaryRelief == other.SecondaryRelief
                    && RollingRelief == other.RollingRelief
                    && LowlandRelief == other.LowlandRelief
                    && SecondaryScale == other.SecondaryScale
                    && RollingScale == other.RollingScale
                    && CoastalFade == other.CoastalFade;

            public override bool Equals(object obj)
                => obj is Settings other && Equals(other);

            public override int GetHashCode()
                => HashCode.Combine(PrimaryRelief, SecondaryRelief,
                    RollingRelief, LowlandRelief, SecondaryScale,
                    RollingScale, CoastalFade);
        }

        private readonly struct IslandProfile
        {
            internal readonly bool Eligible;
            internal readonly double CenterX, CenterZ;
            internal readonly double AxisX, AxisZ;
            internal readonly double LongRadius, ShortRadius;
            internal readonly double Amplitude;

            internal IslandProfile(bool eligible, double cx, double cz,
                double ax, double az, double longRadius, double shortRadius,
                double amplitude)
            {
                Eligible = eligible;
                CenterX = cx; CenterZ = cz;
                AxisX = ax; AxisZ = az;
                LongRadius = longRadius; ShortRadius = shortRadius;
                Amplitude = amplitude;
            }
        }

        internal PreHydrologyRelief(ReconstructedHeightfields input,
            GeologyField geology, Settings settings)
        {
            if (input == null || geology?.Document == null)
                throw new ArgumentException("Saved landform source and geology required.");
            var source = input.Source;
            var document = geology.Document;
            if (document.MinX != source.MinX || document.MinZ != source.MinZ
                || Math.Abs(document.Width - source.SpacingX * (source.Width - 1d)) > 1e-5
                || Math.Abs(document.Depth - source.SpacingZ * (source.Depth - 1d)) > 1e-5)
                throw new ArgumentException("Landform geology footprint differs.");

            _settings = settings;
            _width = source.Width;
            _depth = source.Depth;
            var n = checked(_width * _depth);
            _weight = new float[n];
            _secondaryWeight = new float[n];
            _axisX = new float[n];
            _axisZ = new float[n];
            var sea = input.Input.Input.Applied.Sea;
            _sea = sea;
            for (var z = 0; z < _depth; z++)
            for (var x = 0; x < _width; x++)
            {
                var i = z * _width + x;
                if (input.GetWaterClass(x, z) != LAND) continue;
                var h = input.GetElevation(x, z);
                var min = h;
                var max = h;
                for (var dz = -3; dz <= 3; dz++)
                for (var dx = -3; dx <= 3; dx++)
                {
                    var xx = x + dx;
                    var zz = z + dz;
                    if ((uint)xx >= (uint)_width || (uint)zz >= (uint)_depth
                        || input.GetWaterClass(xx, zz) != LAND) continue;
                    var other = input.GetElevation(xx, zz);
                    min = Math.Min(min, other);
                    max = Math.Max(max, other);
                }
                var altitude = (double)h - sea;
                var relief = (double)max - min;
                var altitudeWeight = Smooth((altitude - 4d) / 16d)
                    * (1d - Smooth((altitude - 180d) / 140d));
                var flatness = 1d - Smooth((relief - 10d) / 40d);
                var lowlandWeight = altitudeWeight * flatness;
                var secondaryWeight = Smooth((altitude - 4d) / 12d)
                    * (1d - Smooth((altitude - 220d) / 180d))
                    * (1d - Smooth((relief - 40d) / 120d));
                if (lowlandWeight <= 0d && secondaryWeight <= 0d) continue;

                var worldX = source.MinX + x * source.SpacingX;
                var worldZ = source.MinZ + z * source.SpacingZ;
                if (!geology.TrySampleAt(worldX, h, worldZ, out var rock))
                    throw new InvalidOperationException(
                        "Saved geology does not cover landform elevation.");
                var angle = rock.DipAzimuth * Math.PI / 180d;
                _axisX[i] = (float)Math.Cos(angle);
                _axisZ[i] = (float)Math.Sin(angle);
                var competence = .65d + .35d * rock.Material.Competence;
                _weight[i] = (float)(lowlandWeight
                    * (.7d + .3d * rock.Material.Competence));
                _secondaryWeight[i] = (float)(secondaryWeight * competence);
            }
            _islandAt = new int[n];
            _islands = IdentifyIslands(input, geology);
            _coastalRidge = BuildCoastalRidges(input, geology);
        }

        private static double FirstOcean(ReconstructedHeightfields input,
            int x, int z, int dx, int dz, double step)
        {
            var source = input.Source;
            var steps = (int)Math.Ceiling(768d / step);
            for (var k = 1; k <= steps; k++)
            {
                var xx = x + k * dx;
                var zz = z + k * dz;
                if ((uint)xx >= (uint)source.Width
                    || (uint)zz >= (uint)source.Depth)
                    return -1d;
                var type = input.GetWaterClass(xx, zz);
                if (type == CoastlineConditionedFields.OCEAN)
                    return (k - .5d) * step;
                if (type != LAND)
                    return -1d;
            }
            return -1d;
        }

        private float[] BuildCoastalRidges(
            ReconstructedHeightfields input, GeologyField geology)
        {
            var source = input.Source;
            var coast = input.Input.Input;
            var sea = coast.Applied.Sea;
            var ridge = new float[_width * _depth];

            for (var z = 0; z < _depth; z++)
            for (var x = 0; x < _width; x++)
            {
                if (input.GetWaterClass(x, z) != LAND) continue;
                var h = input.GetElevation(x, z);
                var offshore = (double)coast.GetCoastalDistance(x, z);
                if (h <= sea + 2f || offshore <= 24d || offshore > 768d)
                    continue;

                var minimum = h;
                var maximum = h;
                for (var dz = -3; dz <= 3; dz++)
                for (var dx = -3; dx <= 3; dx++)
                {
                    var xx = x + dx;
                    var zz = z + dz;
                    if ((uint)xx >= (uint)_width
                        || (uint)zz >= (uint)_depth
                        || input.GetWaterClass(xx, zz) != LAND) continue;
                    var other = input.GetElevation(xx, zz);
                    minimum = Math.Min(minimum, other);
                    maximum = Math.Max(maximum, other);
                }
                var flatness = 1d - Smooth(
                    ((double)maximum - minimum - 12d) / 48d);
                if (flatness <= 0d) continue;

                double best = 0d;
                void Consider(int dx, int dz)
                {
                    var step = Math.Sqrt(
                        dx * dx * source.SpacingX * source.SpacingX
                        + dz * dz * source.SpacingZ * source.SpacingZ);
                    var a = FirstOcean(input, x, z, dx, dz, step);
                    if (a < 0d) return;
                    var b = FirstOcean(input, x, z, -dx, -dz, step);
                    if (b < 0d) return;
                    var span = a + b;
                    if (span < 96d || span > 1536d) return;
                    var balance = 1d - Math.Abs(a - b) / span;
                    var proposed = Math.Min(80d, .18d * span)
                        * balance * balance;
                    best = Math.Max(best, proposed);
                }

                Consider(1, 0);
                Consider(0, 1);
                Consider(1, 1);
                Consider(1, -1);
                if (best <= 0d) continue;

                var worldX = source.MinX + x * source.SpacingX;
                var worldZ = source.MinZ + z * source.SpacingZ;
                if (!geology.TrySampleAt(worldX, h, worldZ, out var rock))
                    throw new InvalidOperationException(
                        "Saved geology does not cover coastal ridge.");
                var competence = .65d + .35d * rock.Material.Competence;
                var variation = .85d + .15d
                    * Noise(worldX, worldZ, 360d, 53UL);
                ridge[z * _width + x] = (float)(
                    best * flatness * competence * variation);
            }
            var taps = new[] { 1, 4, 6, 4, 1 };
            var horizontal = new float[ridge.Length];
            var filtered = new float[ridge.Length];

            // Zero beyond the raster and at water nodes; fixed denominator
            // ensures coastal candidate relief tapers rather than remaining flat.
            for (var z = 0; z < _depth; z++)
            for (var x = 0; x < _width; x++)
            {
                if (input.GetWaterClass(x, z) != LAND) continue;
                double sum = 0d;
                for (var k = -2; k <= 2; k++)
                {
                    var xx = x + k;
                    if ((uint)xx >= (uint)_width
                        || input.GetWaterClass(xx, z) != LAND) continue;
                    sum += taps[k + 2] * ridge[z * _width + xx];
                }
                horizontal[z * _width + x] = (float)(sum / 16d);
            }
            for (var z = 0; z < _depth; z++)
            for (var x = 0; x < _width; x++)
            {
                if (input.GetWaterClass(x, z) != LAND) continue;
                double sum = 0d;
                for (var k = -2; k <= 2; k++)
                {
                    var zz = z + k;
                    if ((uint)zz >= (uint)_depth
                        || input.GetWaterClass(x, zz) != LAND) continue;
                    sum += taps[k + 2] * horizontal[zz * _width + x];
                }
                filtered[z * _width + x] = (float)(sum / 16d);
            }

            // Separable min-plus envelope: no adjacent native LAND or water
            // samples can differ by more than 0.24 * their metric spacing.
            // Unlike an iterative blur, four passes suffice for this L1 bound.
            var stepX = (float)(.24d * source.SpacingX);
            var stepZ = (float)(.24d * source.SpacingZ);
            for (var z = 0; z < _depth; z++)
            {
                var row = z * _width;
                for (var x = 1; x < _width; x++)
                    filtered[row + x] = Math.Min(
                        filtered[row + x], filtered[row + x - 1] + stepX);
                for (var x = _width - 2; x >= 0; x--)
                    filtered[row + x] = Math.Min(
                        filtered[row + x], filtered[row + x + 1] + stepX);
            }
            for (var x = 0; x < _width; x++)
            {
                for (var z = 1; z < _depth; z++)
                {
                    var i = z * _width + x;
                    filtered[i] = Math.Min(
                        filtered[i], filtered[i - _width] + stepZ);
                }
                for (var z = _depth - 2; z >= 0; z--)
                {
                    var i = z * _width + x;
                    filtered[i] = Math.Min(
                        filtered[i], filtered[i + _width] + stepZ);
                }
            }
            return filtered;
        }

        private IslandProfile[] IdentifyIslands(
            ReconstructedHeightfields input, GeologyField geology)
        {
            var source = input.Source;
            var total = _width * _depth;
            var queue = new int[total];
            var profiles = new List<IslandProfile> { default };
            const byte ocean = CoastlineConditionedFields.OCEAN;

            for (var seed = 0; seed < total; seed++)
            {
                var sx = seed % _width;
                var sz = seed / _width;
                if (input.GetWaterClass(sx, sz) != LAND
                    || _islandAt[seed] != 0) continue;

                var id = profiles.Count;
                var head = 0;
                var tail = 1;
                queue[0] = seed;
                _islandAt[seed] = id;
                var edge = false;
                var oceanShore = false;
                double sumX = 0d, sumZ = 0d;
                double sumXX = 0d, sumZZ = 0d, sumXZ = 0d;
                var min = float.PositiveInfinity;
                var max = float.NegativeInfinity;

                while (head < tail)
                {
                    var p = queue[head++];
                    var x = p % _width;
                    var z = p / _width;
                    var h = input.GetElevation(x, z);
                    sumX += x; sumZ += z;
                    sumXX += (double)x * x;
                    sumZZ += (double)z * z;
                    sumXZ += (double)x * z;
                    min = Math.Min(min, h);
                    max = Math.Max(max, h);
                    if (x == 0 || x == _width - 1
                        || z == 0 || z == _depth - 1) edge = true;

                    void Visit(int xx, int zz)
                    {
                        if ((uint)xx >= (uint)_width
                            || (uint)zz >= (uint)_depth) return;
                        var next = zz * _width + xx;
                        var type = input.GetWaterClass(xx, zz);
                        if (type == ocean) oceanShore = true;
                        if (type != LAND || _islandAt[next] != 0) return;
                        _islandAt[next] = id;
                        queue[tail++] = next;
                    }

                    Visit(x - 1, z);
                    Visit(x + 1, z);
                    Visit(x, z - 1);
                    Visit(x, z + 1);
                }

                var count = (double)tail;
                var area = count * source.SpacingX * source.SpacingZ;
                var radius = Math.Sqrt(area / Math.PI);
                var cx = sumX / count;
                var cz = sumZ / count;
                var vx = Math.Max(0d, sumXX / count - cx * cx)
                    * source.SpacingX * source.SpacingX;
                var vz = Math.Max(0d, sumZZ / count - cz * cz)
                    * source.SpacingZ * source.SpacingZ;
                var cov = (sumXZ / count - cx * cz)
                    * source.SpacingX * source.SpacingZ;
                var trace = vx + vz;
                var root = Math.Sqrt(Math.Max(0d,
                    (vx - vz) * (vx - vz) + 4d * cov * cov));
                var major = Math.Sqrt(Math.Max(0d, .5d * (trace + root)));
                var minor = Math.Sqrt(Math.Max(0d, .5d * (trace - root)));
                var angle = .5d * Math.Atan2(2d * cov, vx - vz);
                var worldX = source.MinX + cx * source.SpacingX;
                var worldZ = source.MinZ + cz * source.SpacingZ;
                var meanHeight = .5d * (min + max);

                // Candidate only when surrounded by ocean and deficient in relief.
                var eligible = !edge && oceanShore && radius >= 160d;
                var reliefWeight = 1d - Smooth(((double)max - min - 24d) / 96d);
                var competence = 1d;
                if (eligible)
                {
                    if (!geology.TrySampleAt(worldX, meanHeight, worldZ, out var rock))
                        throw new InvalidOperationException(
                            "Saved geology does not cover island summit.");
                    competence = .65d + .35d * rock.Material.Competence;
                    // Near-circular islands use the geological bedding orientation
                    // instead of an unstable covariance principal axis.
                    if (major <= minor * 1.15d)
                        angle = rock.DipAzimuth * Math.PI / 180d;
                }
                var amplitude = Math.Min(80d, .10d * radius)
                    * reliefWeight * competence;
                profiles.Add(new IslandProfile(
                    eligible && amplitude > 0d, worldX, worldZ,
                    Math.Cos(angle), Math.Sin(angle),
                    Math.Max(160d, 2d * major),
                    Math.Max(100d, 2d * minor), amplitude));
            }

            return profiles.ToArray();
        }

        private double IslandLift(int id, double worldX,
            double worldZ, double landDistance)
        {
            if (id <= 0 || id >= _islands.Length) return 0d;
            var island = _islands[id];
            if (!island.Eligible || landDistance <= 64d) return 0d;

            var dx = worldX - island.CenterX;
            var dz = worldZ - island.CenterZ;
            var along = dx * island.AxisX + dz * island.AxisZ;
            var across = -dx * island.AxisZ + dz * island.AxisX;
            var longR = island.LongRadius;
            var shortR = island.ShortRadius;

            // One summit on smaller islands, two offset ridge crests on larger
            // islands. Peaks form from the island's geometric principal axis,
            // not its global coordinate axes or a radial cone.
            double Peak(double offset)
            {
                var u = (along - offset) / (.48d * longR);
                var v = across / (.55d * shortR);
                return Math.Exp(-(u * u + v * v));
            }

            var ridge = longR < 600d
                ? Peak(0d)
                : Math.Max(Peak(-.34d * longR), Peak(.34d * longR));

            // EDEN SummitRegions.ReceiverWeight also uses Smooth01(inset)^5.
            // Here landDistance is from ResamplingSurface's existing water EDT,
            // so island cliffs, shorelines and lake edges remain fixed.
            var inset = Smooth((landDistance - 64d) / 128d);
            var crest = inset * inset * inset * inset * inset;
            return island.Amplitude * crest * ridge;
        }

        private static double Smooth(double t)
        {
            t = Math.Clamp(t, 0d, 1d);
            return t * t * (3d - 2d * t);
        }

        // One coordinate-stable 2D noise value, with C1 cell boundaries.
        private static double Value(long x, long z, ulong seed)
        {
            unchecked
            {
                var h = (ulong)x * 0x9E3779B185EBCA87UL
                    ^ (ulong)z * 0xC2B2AE3D27D4EB4FUL ^ seed;
                h ^= h >> 33;
                h *= 0xFF51AFD7ED558CCDUL;
                h ^= h >> 33;
                h *= 0xC4CEB9FE1A85EC53UL;
                h ^= h >> 33;
                return (h & 0xFFFFFFUL) / 8388607.5d - 1d;
            }
        }

        private static double Noise(double x, double z, double scale, ulong seed)
        {
            var fx = x / scale;
            var fz = z / scale;
            var ix = (long)Math.Floor(fx);
            var iz = (long)Math.Floor(fz);
            var tx = Smooth(fx - ix);
            var tz = Smooth(fz - iz);
            var a = Value(ix, iz, seed) * (1d - tx)
                + Value(ix + 1, iz, seed) * tx;
            var b = Value(ix, iz + 1, seed) * (1d - tx)
                + Value(ix + 1, iz + 1, seed) * tx;
            return a * (1d - tz) + b * tz;
        }

        private static double DirectionalNoise(double worldX,
            double worldZ, double scale, ulong seed,
            double xWeight, double crossScale)
        {
            var alongX = Noise(worldX, worldZ * crossScale,
                scale, seed);
            var alongZ = Noise(worldX * crossScale, worldZ,
                scale, seed);
            return xWeight * alongX + (1d - xWeight) * alongZ;
        }

        private static double Bilinear(float[] values, int width,
            int x, int z, double fx, double fz)
        {
            var a = values[z * width + x] * (1d - fx)
                + values[z * width + x + 1] * fx;
            var b = values[(z + 1) * width + x] * (1d - fx)
                + values[(z + 1) * width + x + 1] * fx;
            return a * (1d - fz) + b * fz;
        }

        internal float Apply(double u, double v, double worldX,
            double worldZ, double landDistance, float height)
        {
            if (landDistance <= 24d) return height;
            var x = Math.Min(_width - 2, (int)Math.Floor(u));
            var z = Math.Min(_depth - 2, (int)Math.Floor(v));
            var fx = Math.Clamp(u - x, 0d, 1d);
            var fz = Math.Clamp(v - z, 0d, 1d);
            var nearestX = Math.Clamp((int)Math.Floor(u + .5d),
                0, _width - 1);
            var nearestZ = Math.Clamp((int)Math.Floor(v + .5d),
                0, _depth - 1);
            var region = _islandAt[nearestZ * _width + nearestX];
            var compactIsland = region > 0 && _islands[region].Eligible;

            // Preserve original whole-island and ocean-flanked summit geometry.
            var coastal = Bilinear(_coastalRidge, _width, x, z, fx, fz)
                * Smooth((landDistance - 24d) / _settings.CoastalFade);
            var summit = compactIsland
                ? IslandLift(region, worldX, worldZ, landDistance) : 0d;
            var primary = Math.Min(_settings.PrimaryRelief,
                Math.Max(summit, coastal) * _settings.PrimaryRelief / 80d);

            var lowland = 0d;
            var lowlandWeight = Bilinear(_weight, _width, x, z, fx, fz);
            var secondaryWeight = Bilinear(_secondaryWeight,
                _width, x, z, fx, fz);

            var ax = Bilinear(_axisX, _width, x, z, fx, fz);
            var az = Bilinear(_axisZ, _width, x, z, fx, fz);
            var length = Math.Sqrt(ax * ax + az * az);
            if (length < 1e-4d) { ax = 1d; az = 0d; }
            else { ax /= length; az /= length; }
            var xWeight = ax * ax;

            if (landDistance > 24d && lowlandWeight > 0d)
            {
                var broad = DirectionalNoise(worldX, worldZ,
                    900d, 19UL, xWeight, .7d);
                var medium = DirectionalNoise(worldX, worldZ,
                    320d, 37UL, xWeight, .8d);

                // Lowland shoulders should exist across most suitable terrain,
                // rather than only where the squared positive noise is large.
                var shape = Math.Clamp(
                    .20d + .50d * broad + .30d * medium, 0d, 1d);
                var fade = Smooth(
                    (landDistance - 24d) / _settings.CoastalFade);
                lowland = _settings.LowlandRelief
                    * lowlandWeight * fade * shape;
            }

            // Secondary and rolling relief depend on local geology and relief,
            // not arbitrary proximity to the ocean or island connectivity.
            // Shoreline attenuation remains independent below.
            var eligibility = Math.Clamp(secondaryWeight, 0d, 1d);
            var shore = Smooth((landDistance - 24d) / _settings.CoastalFade);
            var secondary = _settings.SecondaryRelief
                * eligibility * shore
                * (.65d * DirectionalNoise(worldX, worldZ,
                    _settings.SecondaryScale, 71UL, xWeight, .7d)
                + .35d * DirectionalNoise(worldX, worldZ,
                    _settings.SecondaryScale * .5d, 83UL,
                    xWeight, .85d));
            var rolling = _settings.RollingRelief * eligibility * shore
                * DirectionalNoise(worldX, worldZ,
                    _settings.RollingScale, 97UL, xWeight, .9d);

            // The primary summit or lowland lift is the BASE, not their sum.
            // Secondary/rolling noise can make saddles and shallow depressions.
            var delta = Math.Max(primary, lowland) + secondary + rolling;
            if (delta == 0d) return height;
            var maxUp = Math.Max(_settings.PrimaryRelief,
                _settings.LowlandRelief)
                + _settings.SecondaryRelief + _settings.RollingRelief;
            var maxDown = _settings.SecondaryRelief + _settings.RollingRelief;
            delta = Math.Clamp(delta, -maxDown, maxUp);
            // Bound only generated relief relative to the first protected
            // 24 m of LAND; retain all original cliffs and imported heights.
            var shoreLimit = .35d * (landDistance - 24d);
            delta = Math.Clamp(delta,
                -Math.Min(maxDown, shoreLimit),
                Math.Min(maxUp, shoreLimit));
            var sea = _sea; // new private readonly float _sea; assigned from input sea
            var floor = Math.Min((double)height, sea + .5d);
            return (float)Math.Max(floor, (double)height + delta);
        }
    }
}
