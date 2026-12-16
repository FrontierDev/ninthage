using System;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class GeologyField
    {
        private const double CONTACT_HALF_WIDTH = 2d;
        private const double RADIANS = Math.PI / 180d;
        private const double TAU = 2d * Math.PI;

        internal readonly struct Response
        {
            internal readonly double Hydraulic, Wind, Weathering, Competence, Fracture, BeddingIntensity;

            internal Response(double hydraulic, double wind, double weathering,
                double competence, double fracture, double beddingIntensity)
            {
                Hydraulic = hydraulic; Wind = wind; Weathering = weathering;
                Competence = competence; Fracture = fracture; BeddingIntensity = beddingIntensity;
            }

            internal static Response FromRock(GeologyDocument.Rock rock, float bedding)
                => new(rock.Hydraulic, rock.Wind, rock.Weathering, rock.Competence, rock.Fracture, bedding);

            internal Response AddScaled(Response other, double weight)
                => new(Hydraulic + other.Hydraulic * weight,
                    Wind + other.Wind * weight,
                    Weathering + other.Weathering * weight,
                    Competence + other.Competence * weight,
                    Fracture + other.Fracture * weight,
                    BeddingIntensity + other.BeddingIntensity * weight);
        }

        internal readonly struct Sample
        {
            internal readonly int ProvinceID, FormationID, LayerID, RockID;
            internal readonly double StratigraphicCoordinate, LayerCoordinate,
                NominalThickness, EffectiveThickness, DipAzimuth, Dip;
            internal readonly Response Material;
            internal bool HasBedding { get; }

            internal Sample(int provinceID, int formationID, int layerID, int rockID,
                double coordinate, double layerCoordinate, double nominalThickness,
                double effectiveThickness, double dipAzimuth, double dip,
                bool hasBedding, Response material)
            {
                ProvinceID = provinceID; FormationID = formationID;
                LayerID = layerID; RockID = rockID;
                StratigraphicCoordinate = coordinate; LayerCoordinate = layerCoordinate;
                NominalThickness = nominalThickness; EffectiveThickness = effectiveThickness;
                DipAzimuth = dipAzimuth; Dip = dip;
                HasBedding = hasBedding; Material = material;
            }

            internal Sample WithMaterial(Response material)
                => new(ProvinceID, FormationID, LayerID, RockID, StratigraphicCoordinate,
                    LayerCoordinate, NominalThickness, EffectiveThickness, DipAzimuth,
                    Dip, HasBedding, material);
        }

        private readonly struct Structure
        {
            internal readonly GeologyDocument.Province Province;
            internal readonly double DirectionX, DirectionZ, SinDip, CosDip, Frequency;

            internal Structure(GeologyDocument.Province p)
            {
                Province = p;
                DirectionX = Math.Sin(p.DipAzimuth * RADIANS);
                DirectionZ = Math.Cos(p.DipAzimuth * RADIANS);
                SinDip = Math.Sin(p.Dip * RADIANS);
                CosDip = Math.Cos(p.Dip * RADIANS);
                Frequency = TAU / p.FoldWavelength;
            }
        }

        private readonly GeologyProvinceField _provinces;
        private readonly Structure[] _structures;
        private readonly GeologyDocument.Rock[] _erosionRocks;
        internal GeologyDocument Document => _provinces.Document;

        private static GeologyDocument.Rock CalibrateErosionRock(GeologyDocument.Rock rock)
        {
            var hydraulic = rock.Hydraulic;
            var wind = rock.Wind;
            var weathering = rock.Weathering;

            if (rock.Name == "Limestone" && hydraulic == .55f)
                hydraulic = .70f;
            if (rock.Name == "Sandstone" && wind == .65f)
                wind = .75f;
            if (rock.Name == "Shale" && weathering == .85f)
                weathering = .90f;

            return new GeologyDocument.Rock(rock.Name, rock.Colour, hydraulic,
                wind, weathering, rock.Competence, rock.Fracture);
        }

        private Response MaterialResponse(int rockID, float bedding)
            => Response.FromRock(_erosionRocks == null
                ? Document.GetRock(rockID)
                : _erosionRocks[rockID], bedding);

        internal GeologyField(GeologyDocument document, bool calibrateErosion = false)
        {
            _provinces = new GeologyProvinceField(document);
            _structures = new Structure[document.ProvinceCount];
            for (var i = 0; i < _structures.Length; i++)
                _structures[i] = new Structure(document.GetProvince(i));

            if (calibrateErosion)
            {
                _erosionRocks = new GeologyDocument.Rock[document.RockCount];
                for (var i = 0; i < _erosionRocks.Length; i++)
                    _erosionRocks[i] = CalibrateErosionRock(document.GetRock(i));
            }
        }

        internal int ProvinceAt(double worldX, double worldZ)
            => _provinces.DominantAt(worldX, worldZ);

        internal bool TrySampleAt(double worldX, double worldY, double worldZ, out Sample sample)
        {
            sample = default;
            if (!double.IsFinite(worldY) || Math.Abs(worldY) > 1000000d)
                return false;
            Span<GeologyProvinceField.Contribution> entries = stackalloc GeologyProvinceField.Contribution[4];
            if (!_provinces.TryGetContributions(worldX, worldZ, entries, out var count, out var dominantID))
                return false;
            Response material = default;
            for (var i = 0; i < count; i++)
            {
                var entry = entries[i];
                var local = SampleProvince(entry.ID, worldX, worldY, worldZ);
                if (entry.ID == dominantID)
                    sample = local;
                material = material.AddScaled(local.Material, entry.Weight);
            }
            sample = sample.WithMaterial(material);
            return true;
        }

        private static double PositiveModulo(double value, double period)
        {
            var remainder = value % period;
            if (remainder < 0d) remainder += period;
            return remainder >= period ? 0d : remainder;
        }

        private static double Smooth(double t)
        {
            t = Math.Clamp(t, 0d, 1d);
            return t * t * (3d - 2d * t);
        }

        private Sample SampleProvince(int provinceID, double x, double y, double z)
        {
            var structure = _structures[provinceID];
            var p = structure.Province;
            var formation = Document.GetFormation(p.FormationID);
            var first = formation.GetLayer(0);
            if (formation.LayerCount == 1)
            {
                return new Sample(provinceID, p.FormationID, 0, first.RockID,
                    0d, 0d, 0d, 0d, 0d, 0d, false,
                    MaterialResponse(first.RockID, 0f));
            }

            var q = (x - p.X) * structure.DirectionX + (z - p.Z) * structure.DirectionZ;
            var angle = structure.Frequency * q + TAU * p.Phase;
            var coordinate = (y - p.Y) * structure.CosDip
                + q * structure.SinDip + p.FoldAmplitude * Math.Sin(angle);
            var h = PositiveModulo(coordinate, formation.Period);
            var layerID = 0;
            double start = 0d;
            var layer = first;
            for (; layerID < formation.LayerCount - 1; layerID++)
            {
                if (h < start + layer.Thickness) break;
                start += layer.Thickness;
                layer = formation.GetLayer(layerID + 1);
            }

            var offset = h - start;
            var material = MaterialResponse(layer.RockID, formation.BeddingIntensity);
            var previous = formation.GetLayer((layerID + formation.LayerCount - 1) % formation.LayerCount);
            var next = formation.GetLayer((layerID + 1) % formation.LayerCount);
            var leftWidth = Math.Min(CONTACT_HALF_WIDTH,
                .25d * Math.Min(layer.Thickness, previous.Thickness));
            var rightWidth = Math.Min(CONTACT_HALF_WIDTH,
                .25d * Math.Min(layer.Thickness, next.Thickness));
            if (offset < leftWidth)
            {
                var weight = Smooth(.5d + .5d * offset / leftWidth);
                var other = MaterialResponse(previous.RockID, formation.BeddingIntensity);
                material = default(Response).AddScaled(other, 1d - weight).AddScaled(material, weight);
            }
            else if (layer.Thickness - offset < rightWidth)
            {
                var weight = Smooth(.5d + .5d * (layer.Thickness - offset) / rightWidth);
                var other = MaterialResponse(next.RockID, formation.BeddingIntensity);
                material = default(Response).AddScaled(material, weight).AddScaled(other, 1d - weight);
            }

            var horizontal = structure.SinDip
                + p.FoldAmplitude * structure.Frequency * Math.Cos(angle);
            var magnitude = Math.Sqrt(horizontal * horizontal + structure.CosDip * structure.CosDip);
            var localDip = Math.Atan2(Math.Abs(horizontal), structure.CosDip) / RADIANS;
            var azimuth = PositiveModulo(p.DipAzimuth + (horizontal < 0d ? 180d : 0d), 360d);
            return new Sample(provinceID, p.FormationID, layerID, layer.RockID,
                coordinate, offset, layer.Thickness, layer.Thickness / magnitude,
                azimuth, localDip, true, material);
        }
    }
}
