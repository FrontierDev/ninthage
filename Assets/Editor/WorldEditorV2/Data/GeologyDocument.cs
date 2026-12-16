using System;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class GeologyDocument
    {
        internal const int MAX_ROCKS = 64;
        internal const int MAX_FORMATIONS = 128;
        internal const int MAX_LAYERS = 32;
        internal const int MAX_PROVINCES = 256;

        internal readonly struct Rock
        {
            internal readonly string Name;
            internal readonly uint Colour; // 0xRRGGBB
            internal readonly float Hydraulic, Wind, Weathering, Competence, Fracture;

            internal Rock(string name, uint colour, float hydraulic, float wind,
                float weathering, float competence, float fracture)
            {
                ValidateName(name);
                if (colour > 0xFFFFFF || !Unit(hydraulic) || !Unit(wind)
                    || !Unit(weathering) || !Unit(competence) || !Unit(fracture))
                    throw new ArgumentException("Invalid rock properties.");
                Name = name;
                Colour = colour;
                Hydraulic = hydraulic;
                Wind = wind;
                Weathering = weathering;
                Competence = competence;
                Fracture = fracture;
            }
        }

        internal readonly struct Layer
        {
            internal readonly int RockID;
            internal readonly float Thickness;

            internal Layer(int rockID, float thickness)
            {
                if (rockID < 0 || !float.IsFinite(thickness) || thickness < 2f || thickness > 500f)
                    throw new ArgumentException("Invalid geological layer.");
                RockID = rockID;
                Thickness = thickness;
            }
        }

        internal sealed class Formation
        {
            private readonly Layer[] _layers;
            internal string Name { get; }
            internal int LayerCount => _layers.Length;
            internal double Period { get; }
            internal float BeddingIntensity { get; }

            internal Formation(string name, float beddingIntensity, Layer[] layers)
            {
                ValidateName(name);
                if (!Unit(beddingIntensity) || layers == null || layers.Length < 1
                    || layers.Length > MAX_LAYERS)
                    throw new ArgumentException("Invalid formation.");
                Name = name;
                BeddingIntensity = layers.Length == 1 ? 0f : beddingIntensity;
                _layers = (Layer[])layers.Clone();
                double period = 0d;
                foreach (var layer in _layers)
                {
                    _ = new Layer(layer.RockID, layer.Thickness);
                    period += layer.Thickness;
                }
                Period = period;
            }

            internal Layer GetLayer(int index) => _layers[index];
        }

        internal readonly struct Province
        {
            internal readonly int FormationID;
            internal readonly double X, Y, Z;
            internal readonly float DipAzimuth, Dip, FoldAmplitude, FoldWavelength, Phase;
            internal readonly float StructuralAzimuth, Elongation;

            internal Province(int formationID, double x, double y, double z, float dipAzimuth,
                float dip, float foldAmplitude, float foldWavelength, float phase,
                float structuralAzimuth, float elongation)
            {
                if (formationID < 0 || !double.IsFinite(x) || !double.IsFinite(y)
                    || !double.IsFinite(z) || Math.Abs(y) > 100000d
                    || !float.IsFinite(dipAzimuth) || dipAzimuth < 0f || dipAzimuth >= 360f
                    || !float.IsFinite(dip) || dip < 0f || dip > 80f
                    || !float.IsFinite(foldAmplitude) || foldAmplitude < 0f || foldAmplitude > 500f
                    || !float.IsFinite(foldWavelength) || foldWavelength < 250f || foldWavelength > 20000f
                    || !float.IsFinite(phase) || phase < 0f || phase >= 1f
                    || !float.IsFinite(structuralAzimuth) || structuralAzimuth < 0f || structuralAzimuth >= 360f
                    || !float.IsFinite(elongation) || elongation < 1f || elongation > 4f
                    || 2d * Math.PI * foldAmplitude / foldWavelength > 0.8d)
                    throw new ArgumentException("Invalid province structure.");
                FormationID = formationID;
                X = x; Y = y; Z = z;
                DipAzimuth = dipAzimuth; Dip = dip;
                FoldAmplitude = foldAmplitude; FoldWavelength = foldWavelength; Phase = phase;
                StructuralAzimuth = structuralAzimuth; Elongation = elongation;
            }
        }

        internal readonly struct Settings
        {
            internal readonly int Seed;
            internal readonly float ProvinceSpacing, Elongation, Azimuth, WarpAmplitude,
                WarpWavelength, TransitionWidth;

            internal Settings(int seed, float spacing, float elongation, float azimuth,
                float warpAmplitude, float warpWavelength, float transitionWidth)
            {
                if (!In(spacing, 5000f, 20000f) || !In(elongation, 1f, 4f)
                    || !float.IsFinite(azimuth) || azimuth < 0f || azimuth >= 360f
                    || !In(warpAmplitude, 0f, 2000f) || !In(warpWavelength, 2000f, 20000f)
                    || warpAmplitude > warpWavelength * .2f
                    || !In(transitionWidth, 128f, 512f))
                    throw new ArgumentException("Invalid geology generation settings.");
                Seed = seed;
                ProvinceSpacing = spacing; Elongation = elongation; Azimuth = azimuth;
                WarpAmplitude = warpAmplitude; WarpWavelength = warpWavelength;
                TransitionWidth = transitionWidth;
            }

            internal static Settings Default => new(42, 16000f, 2f, 35f, 1000f, 8000f, 256f);
        }

        private readonly Rock[] _rocks;
        private readonly Formation[] _formations;
        private readonly Province[] _provinces;

        internal string SourceKey { get; }
        internal double MinX { get; }
        internal double MinZ { get; }
        internal double Width { get; }
        internal double Depth { get; }
        internal Settings Applied { get; }
        internal float BoundaryDetail { get; }
        internal int RockCount => _rocks.Length;
        internal int FormationCount => _formations.Length;
        internal int ProvinceCount => _provinces.Length;

        internal GeologyDocument(WorldAuthoringDefinition world, string sourceKey, Settings settings,
            Rock[] rocks, Formation[] formations, Province[] provinces, float boundaryDetail)
        {
            if (world == null || !ValidSourceKey(sourceKey)
                || !double.IsFinite(world.MinX) || !double.IsFinite(world.MinZ)
                || !double.IsFinite(world.Width) || !double.IsFinite(world.Depth)
                || world.Width <= 0d || world.Depth <= 0d
                || !double.IsFinite(world.MinX + world.Width)
                || !double.IsFinite(world.MinZ + world.Depth))
                throw new ArgumentException("Invalid geology world registration.");
            if (rocks == null || rocks.Length < 1 || rocks.Length > MAX_ROCKS
                || formations == null || formations.Length < 1 || formations.Length > MAX_FORMATIONS
                || provinces == null || provinces.Length < 1 || provinces.Length > MAX_PROVINCES)
                throw new ArgumentException("Invalid geology document counts.");
            if (!In(boundaryDetail, 0f, .5f))
                throw new ArgumentException("Invalid geological boundary detail.");
            SourceKey = sourceKey;
            MinX = world.MinX; MinZ = world.MinZ; Width = world.Width; Depth = world.Depth;
            Applied = new Settings(settings.Seed, settings.ProvinceSpacing, settings.Elongation,
                settings.Azimuth, settings.WarpAmplitude, settings.WarpWavelength, settings.TransitionWidth);
            BoundaryDetail = boundaryDetail;
            _rocks = (Rock[])rocks.Clone();
            _formations = (Formation[])formations.Clone();
            _provinces = (Province[])provinces.Clone();
            foreach (var rock in _rocks)
                _ = new Rock(rock.Name, rock.Colour, rock.Hydraulic, rock.Wind,
                    rock.Weathering, rock.Competence, rock.Fracture);
            foreach (var formation in _formations)
            {
                if (formation == null) throw new ArgumentException("Missing formation.");
                for (var i = 0; i < formation.LayerCount; i++)
                    if (formation.GetLayer(i).RockID >= _rocks.Length)
                        throw new ArgumentException("Unknown rock reference.");
            }
            for (var i = 0; i < _provinces.Length; i++)
            {
                var p = _provinces[i];
                _ = new Province(p.FormationID, p.X, p.Y, p.Z, p.DipAzimuth, p.Dip,
                    p.FoldAmplitude, p.FoldWavelength, p.Phase, p.StructuralAzimuth, p.Elongation);
                if (p.FormationID >= _formations.Length || !Contains(p.X, p.Z))
                    throw new ArgumentException("Invalid province reference or anchor.");
                for (var j = 0; j < i; j++)
                    if (p.X == _provinces[j].X && p.Z == _provinces[j].Z)
                        throw new ArgumentException("Duplicate province anchors.");
            }
        }

        internal GeologyDocument WithProvince(WorldAuthoringDefinition world, int provinceID, Province province)
        {
            if (world == null || world.MinX != MinX || world.MinZ != MinZ
                || world.Width != Width || world.Depth != Depth)
                throw new ArgumentException("Geology world footprint differs.", nameof(world));
            if ((uint)provinceID >= (uint)_provinces.Length)
                throw new ArgumentOutOfRangeException(nameof(provinceID));
            if (_provinces[provinceID].Equals(province)) return this;
            var provinces = (Province[])_provinces.Clone();
            provinces[provinceID] = province;
            return new GeologyDocument(world, SourceKey, Applied, _rocks, _formations, provinces, BoundaryDetail);
        }

        internal Rock GetRock(int index) => _rocks[index];
        internal Formation GetFormation(int index) => _formations[index];
        internal Province GetProvince(int index) => _provinces[index];
        internal bool Contains(double x, double z)
            => x >= MinX && x <= MinX + Width && z >= MinZ && z <= MinZ + Depth;

        internal static bool ValidSourceKey(string key)
        {
            if (key == null || key.Length != 129 || key[64] != '-') return false;
            for (var i = 0; i < key.Length; i++)
            {
                if (i == 64) continue;
                var c = key[i];
                if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            }
            return true;
        }

        private static bool In(float value, float min, float max)
            => float.IsFinite(value) && value >= min && value <= max;
        private static bool Unit(float value) => In(value, 0f, 1f);
        private static void ValidateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 80)
                throw new ArgumentException("Invalid geology name.");
        }

        internal static GeologyDocument CreateDefault(WorldAuthoringDefinition world, string sourceKey,
            Settings settings)
        {
            Rock[] rocks =
            {
                new("Granite", 0x71899F, .25f, .20f, .35f, .90f, .55f),
                new("Basalt", 0x995F52, .30f, .25f, .40f, .85f, .70f),
                new("Gneiss", 0x9681A6, .35f, .30f, .45f, .80f, .55f),
                new("Schist", 0xB29AB7, .50f, .40f, .60f, .60f, .80f),
                new("Limestone", 0xCBC4A4, .55f, .45f, .60f, .65f, .50f),
                new("Sandstone", 0xB89A66, .65f, .65f, .65f, .55f, .40f),
                new("Shale", 0x747A87, .85f, .80f, .85f, .25f, .65f)
            };
            Formation[] formations =
            {
                new("Crystalline basement", 0f, new Layer[] { new(0, 100f) }),
                new("Volcanic sequence", .65f, new Layer[] { new(1, 60f), new(1, 20f), new(6, 8f) }),
                new("Metamorphic belt", .8f, new Layer[] { new(2, 45f), new(3, 20f) }),
                new("Carbonate sequence", .7f, new Layer[] { new(4, 55f), new(6, 10f) }),
                new("Sandstone-shale sequence", 1f, new Layer[] { new(5, 35f), new(6, 15f) })
            };
            Province[] provinces =
            {
                new(0, world.MinX + world.Width*.5d, 0d,
                    world.MinZ + world.Depth*.5d, settings.Azimuth, 0f, 0f, 4000f, 0f,
                    settings.Azimuth, settings.Elongation)
            };
            return new GeologyDocument(world, sourceKey, settings, rocks, formations, provinces, 0f);
        }
    }
}
