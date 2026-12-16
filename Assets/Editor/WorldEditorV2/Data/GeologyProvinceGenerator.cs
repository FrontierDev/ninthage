using System;

namespace Game.Editor.WorldEditorV2.Data
{
    internal static class GeologyProvinceGenerator
    {
        internal static GeologyDocument Generate(WorldAuthoringDefinition world, string sourceKey,
            GeologyDocument.Settings settings)
            => Generate(world, GeologyDocument.CreateDefault(world, sourceKey, settings), settings);

        internal static GeologyDocument Generate(WorldAuthoringDefinition world, GeologyDocument library,
            GeologyDocument.Settings settings)
        {
            if (world == null || library == null || library.MinX != world.MinX || library.MinZ != world.MinZ
                || library.Width != world.Width || library.Depth != world.Depth)
                throw new ArgumentException("Geology library footprint differs.");
            settings = new GeologyDocument.Settings(settings.Seed, settings.ProvinceSpacing,
                settings.Elongation, settings.Azimuth, settings.WarpAmplitude,
                settings.WarpWavelength, settings.TransitionWidth);
            var nx = Math.Ceiling(world.Width / settings.ProvinceSpacing);
            var nz = Math.Ceiling(world.Depth / settings.ProvinceSpacing);
            if (nx < 1d || nz < 1d || nx * nz > GeologyDocument.MAX_PROVINCES)
                throw new InvalidOperationException("Province spacing produces too many geological provinces.");
            var width = (int)nx;
            var depth = (int)nz;
            var dx = world.Width / width;
            var dz = world.Depth / depth;
            var rocks = new GeologyDocument.Rock[library.RockCount];
            var formations = new GeologyDocument.Formation[library.FormationCount];
            for (var i = 0; i < rocks.Length; i++)
                rocks[i] = library.GetRock(i);
            for (var i = 0; i < formations.Length; i++)
                formations[i] = library.GetFormation(i);
            var provinces = new GeologyDocument.Province[width * depth];
            for (var j = 0; j < depth; j++)
            for (var i = 0; i < width; i++)
            {
                var index = j * width + i;
                float U(int channel) => Unit(Hash(settings.Seed, index, channel));
                var x = world.MinX + (i + .15d + .70d * U(0)) * dx;
                var z = world.MinZ + (j + .15d + .70d * U(1)) * dz;
                var formationID = Math.Min(formations.Length - 1, (int)(U(2) * formations.Length));
                var formation = formations[formationID];
                var azimuth = WrapDegrees(settings.Azimuth + 90f + (U(3) - .5f) * 50f);
                var dip = formation.LayerCount == 1 ? 0f : 8f + 32f * U(4);
                var wavelength = 2500f + 5000f * U(5);
                var amplitude = formation.LayerCount == 1 ? 0f
                    : Math.Min(500f, wavelength * (.02f + .06f * U(6)) * formation.BeddingIntensity);
                var y = (U(7) - .5d) * formation.Period;
                provinces[index] = new GeologyDocument.Province(formationID, x, y, z,
                    azimuth, dip, amplitude, wavelength, U(8));
            }
            return new GeologyDocument(world, library.SourceKey, settings, rocks, formations, provinces);
        }

        internal static uint Hash(int seed, long index, int channel)
        {
            unchecked
            {
                var h = (uint)seed ^ (uint)index * 0x9E3779B9u
                    ^ (uint)(index >> 32) * 0x85EBCA6Bu ^ (uint)(channel + 1) * 0xC2B2AE35u;
                h ^= h >> 16;
                h *= 0x7FEB352Du;
                h ^= h >> 15;
                h *= 0x846CA68Bu;
                h ^= h >> 16;
                return h;
            }
        }

        internal static float Unit(uint hash) => (hash >> 8) * (1f / 16777216f);

        private static float WrapDegrees(float angle)
            => angle - 360f * (float)Math.Floor(angle / 360d);
    }
}
