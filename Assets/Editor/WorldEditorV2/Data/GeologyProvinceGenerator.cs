using System;

namespace Game.Editor.WorldEditorV2.Data
{
    internal static class GeologyProvinceGenerator
    {
        internal static GeologyDocument Generate(WorldAuthoringDefinition world,string sourceKey,
            GeologyDocument.Settings settings,GeologyStructuralField guide)
            => Generate(world,GeologyDocument.CreateDefault(world,sourceKey,settings),settings,guide);
        
        internal static GeologyDocument Generate(WorldAuthoringDefinition world,GeologyDocument library,
            GeologyDocument.Settings settings,GeologyStructuralField guide)
        {
            if (world==null || library==null || guide==null
                || library.MinX!=world.MinX || library.MinZ!=world.MinZ
                || library.Width!=world.Width || library.Depth!=world.Depth
                || guide.SourceKey!=library.SourceKey || guide.MinX!=world.MinX || guide.MinZ!=world.MinZ
                || guide.ExtentX!=world.Width || guide.ExtentZ!=world.Depth)
                throw new ArgumentException("Geology guide, library or footprint differs.");
            settings=new GeologyDocument.Settings(settings.Seed,settings.ProvinceSpacing,
                settings.Elongation,settings.Azimuth,settings.WarpAmplitude,
                settings.WarpWavelength,settings.TransitionWidth);
            var nx=Math.Ceiling(world.Width/settings.ProvinceSpacing);
            var nz=Math.Ceiling(world.Depth/settings.ProvinceSpacing);
            if (nx<1d || nz<1d || nx*nz>GeologyDocument.MAX_PROVINCES)
                throw new InvalidOperationException("Province spacing produces too many geological provinces.");
            var width=(int)nx; var depth=(int)nz;
            var dx=world.Width/width; var dz=world.Depth/depth;
            var rocks=new GeologyDocument.Rock[library.RockCount];
            var formations=new GeologyDocument.Formation[library.FormationCount];
            for (var i=0;i<rocks.Length;i++) rocks[i]=library.GetRock(i);
            for (var i=0;i<formations.Length;i++) formations[i]=library.GetFormation(i);
            var provinces=new GeologyDocument.Province[width*depth];
            for (var j=0;j<depth;j++)
            for (var i=0;i<width;i++)
            {
                var index=j*width+i;
                float U(int channel)=>Unit(Hash(settings.Seed,index,channel));
                double x=0d,z=0d,best=double.NegativeInfinity;
                GeologyStructuralField.Sample local=default;
                for (var k=0;k<8;k++)
                {
                    var cx=world.MinX+(i+.12d+.76d*U(20+3*k))*dx;
                    var cz=world.MinZ+(j+.12d+.76d*U(21+3*k))*dz;
                    if (!guide.TrySampleAt(cx,cz,out var sample))
                        throw new InvalidOperationException("Geology seed outside structural guide.");
                    var score=.55d*Math.Max(sample.Belt,Math.Max(sample.Massif,sample.Basin))
                        +.45d*U(22+3*k);
                    if (score<=best) continue;
                    best=score; x=cx; z=cz; local=sample;
                }
        
                // Axial interpolation with fallback; blend axes, never azimuth angles.
                // Weakly structured terrain becomes compact rather than parallel ribbons.
                var fallback=WrapDegrees(settings.Azimuth+(U(2)-.5f)*90f);
                var fallbackAngle=2d*fallback*Math.PI/180d;
                var c=local.Coherence;
                var vx=local.AxisX+(1d-c)*Math.Cos(fallbackAngle);
                var vy=local.AxisY+(1d-c)*Math.Sin(fallbackAngle);
                var direction=vx*vx+vy*vy<1e-12d ? fallback
                    : WrapDegrees((float)(.5d*Math.Atan2(vy,vx)*180d/Math.PI));
                var elongation=1f+(settings.Elongation-1f)*(float)c;
        
                // Heightmap does not identify lithology. Retain deterministic variety;
                // very weak suitability-based preference for layered vs massive sequences.
                double Weight(int f)
                {
                    var bedding=formations[f].BeddingIntensity;
                    return 1d+.6d*(local.Belt+local.Basin)*bedding
                        +.6d*local.Massif*(1d-bedding);
                }
                double total=0d;
                for (var f=0;f<formations.Length;f++) total+=Weight(f);
                var target=U(1)*total;
                var formationID=formations.Length-1;
                for (var f=0;f<formations.Length;f++)
                {
                    target-=Weight(f);
                    if (target<0d) { formationID=f; break; }
                }
                var formation=formations[formationID];
                var azimuth=WrapDegrees(direction+90f+(U(3)<.5f?0f:180f)+(U(9)-.5f)*30f);
                var dip=formation.LayerCount==1 ? 0f : 8f+32f*U(4);
                var wavelength=2500f+5000f*U(5);
                var amplitude=formation.LayerCount==1 ? 0f
                    : Math.Min(500f,wavelength*(.02f+.06f*U(6))*formation.BeddingIntensity);
                var y=(U(7)-.5d)*formation.Period;
                provinces[index]=new GeologyDocument.Province(formationID,x,y,z,azimuth,dip,
                    amplitude,wavelength,U(8),direction,elongation);
            }
            return new GeologyDocument(world,library.SourceKey,settings,rocks,formations,provinces,.35f);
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
        {
            var wrapped = angle - 360d * Math.Floor(angle / 360d);
            return (float)wrapped >= 360f ? 0f : (float)wrapped;
        }
    }
}
