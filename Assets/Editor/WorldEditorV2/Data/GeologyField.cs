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

        private sealed class DifferentialProfile
        {
            private readonly double[] _ends, _rates, _integral;
            private readonly double _period;

            internal DifferentialProfile(GeologyDocument document, GeologyDocument.Formation formation)
            {
                var count = formation.LayerCount;
                _period = formation.Period;
                _ends = new double[count + 1];
                _rates = new double[count];
                _integral = new double[count + 1];
                double mean = 0d;
                for (var i = 0; i < count; i++)
                {
                    var layer = formation.GetLayer(i);
                    var rock = document.GetRock(layer.RockID);
                    var resistance = .6d * rock.Competence + .4d * (1d - rock.Hydraulic);
                    _rates[i] = resistance;
                    _ends[i + 1] = _ends[i] + layer.Thickness;
                    mean += resistance * layer.Thickness;
                }
                mean /= _period;
                // Exact zero for mechanically uniform formations, including
                // repeated layers of the same rock.
                var uniform = true;
                for (var i = 1; i < count; i++)
                    if (_rates[i] != _rates[0]) { uniform = false; break; }
                for (var i = 0; i < count; i++)
                {
                    _rates[i] = uniform ? 0d : formation.BeddingIntensity
                        * Math.Clamp(2.5d * (mean - _rates[i]), 0d, 1d);
                    _integral[i + 1] = _integral[i] + _rates[i] * (_ends[i + 1] - _ends[i]);
                }
            }

            private double IntegralTo(double coordinate)
            {
                var cycles = Math.Floor(coordinate / _period);
                var phase = Math.Clamp(coordinate - cycles * _period, 0d, _period);
                var value = cycles * _integral[_rates.Length];
                for (var i = 0; i < _rates.Length; i++)
                    if (phase <= _ends[i + 1])
                        return value + _integral[i] + (phase - _ends[i]) * _rates[i];
                return value + _integral[_rates.Length];
            }

            internal double Average(double coordinate, double halfWidth)
            {
                if (_integral[_rates.Length] == 0d) return 0d;
                return Math.Clamp((IntegralTo(coordinate + halfWidth)
                    - IntegralTo(coordinate - halfWidth)) / (2d * halfWidth), 0d, 1d);
            }
        }

        private readonly DifferentialProfile[] _differentialProfiles;
        private readonly GeologyProvinceField _provinces;
        private readonly Structure[] _structures;
        internal GeologyDocument Document => _provinces.Document;

        internal GeologyField(GeologyDocument document)
        {
            _provinces = new GeologyProvinceField(document);
            _structures = new Structure[document.ProvinceCount];
            for (var i = 0; i < _structures.Length; i++)
                _structures[i] = new Structure(document.GetProvince(i));
            _differentialProfiles = new DifferentialProfile[document.FormationCount];
            for (var i = 0; i < _differentialProfiles.Length; i++)
                _differentialProfiles[i] = new DifferentialProfile(document, document.GetFormation(i));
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

        internal bool TrySampleDifferentialWeakness(double worldX, double worldY, double worldZ,
            double slopeX, double slopeZ, double spacing, out double weakness)
        {
            weakness = 0d;
            if (!double.IsFinite(worldY) || Math.Abs(worldY) > 1000000d
                || !double.IsFinite(slopeX) || !double.IsFinite(slopeZ)
                || !double.IsFinite(spacing) || spacing <= 0d) return false;
            Span<GeologyProvinceField.Contribution> entries = stackalloc GeologyProvinceField.Contribution[4];
            if (!_provinces.TryGetContributions(worldX, worldZ, entries, out var count, out _))
                return false;
            for (var i = 0; i < count; i++)
            {
                var entry = entries[i];
                var structure = _structures[entry.ID];
                var p = structure.Province;
                var q = (worldX - p.X) * structure.DirectionX + (worldZ - p.Z) * structure.DirectionZ;
                var angle = structure.Frequency * q + TAU * p.Phase;
                var coordinate = (worldY - p.Y) * structure.CosDip
                    + q * structure.SinDip + p.FoldAmplitude * Math.Sin(angle);
                var horizontal = structure.SinDip + p.FoldAmplitude * structure.Frequency * Math.Cos(angle);
                var sx = structure.CosDip * slopeX + horizontal * structure.DirectionX;
                var sz = structure.CosDip * slopeZ + horizontal * structure.DirectionZ;
                var halfWidth = .5d * spacing * Math.Max(1d, Math.Abs(sx) + Math.Abs(sz));
                weakness += entry.Weight * _differentialProfiles[p.FormationID].Average(coordinate, halfWidth);
            }
            weakness = Math.Clamp(weakness, 0d, 1d);
            return double.IsFinite(weakness);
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
                    Response.FromRock(Document.GetRock(first.RockID), 0f));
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
            var material = Response.FromRock(Document.GetRock(layer.RockID), formation.BeddingIntensity);
            var previous = formation.GetLayer((layerID + formation.LayerCount - 1) % formation.LayerCount);
            var next = formation.GetLayer((layerID + 1) % formation.LayerCount);
            var leftWidth = Math.Min(CONTACT_HALF_WIDTH,
                .25d * Math.Min(layer.Thickness, previous.Thickness));
            var rightWidth = Math.Min(CONTACT_HALF_WIDTH,
                .25d * Math.Min(layer.Thickness, next.Thickness));
            if (offset < leftWidth)
            {
                var weight = Smooth(.5d + .5d * offset / leftWidth);
                var other = Response.FromRock(Document.GetRock(previous.RockID), formation.BeddingIntensity);
                material = default(Response).AddScaled(other, 1d - weight).AddScaled(material, weight);
            }
            else if (layer.Thickness - offset < rightWidth)
            {
                var weight = Smooth(.5d + .5d * (layer.Thickness - offset) / rightWidth);
                var other = Response.FromRock(Document.GetRock(next.RockID), formation.BeddingIntensity);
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
