using System;

namespace Game.Editor.WorldEditorV2.Data
{
    internal static class GeologyProvinceGenerator
    {
        internal static GeologyDocument Generate(WorldAuthoringDefinition world,string sourceKey,
            GeologyDocument.Settings settings,GeologyStructuralField guide,Action<string,float> progress=null)
            => Generate(world,GeologyDocument.CreateDefault(world,sourceKey,settings),settings,guide,progress);
        
        internal static GeologyDocument Generate(WorldAuthoringDefinition world,GeologyDocument library,
            GeologyDocument.Settings settings,GeologyStructuralField guide,Action<string,float> progress=null)
        {
            if (world==null || library==null || guide==null
                || library.MinX!=world.MinX || library.MinZ!=world.MinZ
                || library.Width!=world.Width || library.Depth!=world.Depth
                || guide.SourceKey!=library.SourceKey || guide.MinX!=world.MinX || guide.MinZ!=world.MinZ
                || guide.ExtentX!=world.Width || guide.ExtentZ!=world.Depth)
                throw new ArgumentException("Geology guide, library or footprint differs.");
            settings = new GeologyDocument.Settings(settings.Seed,settings.ProvinceSpacing,
                settings.Elongation,settings.Azimuth,settings.TransitionWidth);
            var regions = GeologyRegionGrowth.Build(guide,settings,progress,out var seeds);
            var rocks = new GeologyDocument.Rock[library.RockCount];
            var formations = new GeologyDocument.Formation[library.FormationCount];
            for (var i=0;i<rocks.Length;i++) rocks[i]=library.GetRock(i);
            for (var i=0;i<formations.Length;i++) formations[i]=library.GetFormation(i);

            // An explicit geology regeneration may carry the old saved default
            // library forward. Replace only that exact volcanic preset; preserve
            // any intentionally customized formation or rock library.
            for (var i = 0; i < formations.Length; i++)
            {
                var formation = formations[i];
                if (formation.Name != "Volcanic sequence"
                    || formation.BeddingIntensity != .65f
                    || formation.LayerCount != 3
                    || rocks.Length <= 6
                    || rocks[1].Name != "Basalt"
                    || rocks[1].Colour != 0x995F52
                    || rocks[1].Hydraulic != .30f
                    || rocks[1].Wind != .25f
                    || rocks[1].Weathering != .40f
                    || rocks[1].Competence != .85f
                    || rocks[1].Fracture != .70f
                    || rocks[6].Name != "Shale"
                    || rocks[6].Colour != 0x747A87
                    || rocks[6].Hydraulic != .85f
                    || rocks[6].Wind != .80f
                    || rocks[6].Weathering != .85f
                    || rocks[6].Competence != .25f
                    || rocks[6].Fracture != .65f)
                    continue;

                var first = formation.GetLayer(0);
                var second = formation.GetLayer(1);
                var third = formation.GetLayer(2);
                if (first.RockID != 1 || first.Thickness != 60f
                    || second.RockID != 1 || second.Thickness != 20f
                    || third.RockID != 6 || third.Thickness != 8f)
                    continue;

                formations[i] = GeologyDocument.CreateDefault(
                    world, library.SourceKey, settings).GetFormation(1);
            }
            
            // Summarise the ENTIRE assigned region, not only its anchor.
            var relief = new double[seeds.Length];
            var position = new double[seeds.Length];
            var basin = new double[seeds.Length];
            var ax = new double[seeds.Length]; var ay = new double[seeds.Length];
            var counts = new int[seeds.Length];
            for (var z=0;z<regions.Depth;z++)
            for (var x=0;x<regions.Width;x++)
            {
                var id=regions.IDAt(x,z);
                var s=guide.SampleAt(x,z);
                relief[id]+=s.Relief; position[id]+=s.Position; basin[id]+=s.Basin;
                ax[id]+=s.AxisX; ay[id]+=s.AxisY; counts[id]++;
            }
            var provinces = new GeologyDocument.Province[seeds.Length];
            for (var id=0;id<seeds.Length;id++)
            {
                var seed=seeds[id];
                float U(int channel)=>Unit(Hash(settings.Seed,id,channel));
                var ix=seed.Node%regions.Width; var iz=seed.Node/regions.Width;
                var x=ix==regions.Width-1 ? world.MinX+world.Width : world.MinX+ix*guide.SpacingX;
                var z=iz==regions.Depth-1 ? world.MinZ+world.Depth : world.MinZ+iz*guide.SpacingZ;
                var local=guide.SampleAt(ix,iz);
                var c=counts[id];
                var b=basin[id]/c;
                var rugged=Math.Clamp(relief[id]/c/150d,0d,1d);
                var coherence=Math.Clamp(Math.Sqrt(ax[id]*ax[id]+ay[id]*ay[id])/c,0d,1d);
                // Initial game-geology preferences; not inferred actual lithology.
                double Weight(int f)
                {
                    var formation=formations[f];
                    if (seed.Mountain)
                    {
                        return formation.Name switch
                        {
                            "Crystalline basement" => 5d+3d*(1d-coherence),
                            "Metamorphic belt" => 5d+3d*coherence,
                            "Volcanic sequence" => 1.5d,
                            "Carbonate sequence" => .7d,
                            "Sandstone-shale sequence" => .7d,
                            _ => 1d
                        };
                    }
                    return formation.Name switch
                    {
                        "Crystalline basement" => 1d+2d*rugged,
                        "Metamorphic belt" => 1d+2d*rugged,
                        "Volcanic sequence" => 1d+Math.Clamp(position[id]/c/100d,0d,1d),
                        "Carbonate sequence" => 3d+3d*b,
                        "Sandstone-shale sequence" => 3d+5d*b,
                        _ => 1d
                    };
                }
                double total=0d;
                for (var f=0;f<formations.Length;f++) total+=Weight(f);
                var target=U(1)*total; var formationID=formations.Length-1;
                for (var f=0;f<formations.Length;f++)
                {
                    target-=Weight(f);
                    if (target<0d) { formationID=f; break; }
                }
                var selected=formations[formationID];
                var direction=local.Coherence>=.15d ? (float)local.Azimuth
                    : coherence>=.05d ? WrapDegrees((float)(.5d*Math.Atan2(ay[id],ax[id])*180d/Math.PI))
                    : WrapDegrees(settings.Azimuth+(U(2)-.5f)*60f);
                var azimuth=WrapDegrees(direction+90f+(U(3)<.5f?0f:180f)+(U(9)-.5f)*20f);
                var dip=selected.LayerCount==1 ? 0f : seed.Mountain ? 15f+25f*U(4) : 3f+12f*U(4);
                var wavelength=2500f+5000f*U(5);
                var amplitude=selected.LayerCount==1 ? 0f : Math.Min(500f,
                    wavelength*(.02f+.06f*U(6))*selected.BeddingIntensity);
                var y=Math.Clamp(guide.ElevationAt(ix,iz)+(U(7)-.5d)*selected.Period,-100000d,100000d);
                provinces[id]=new GeologyDocument.Province(formationID,x,y,z,azimuth,dip,
                    amplitude,wavelength,U(8));
            }
            return new GeologyDocument(world,library.SourceKey,settings,rocks,formations,provinces,regions);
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
