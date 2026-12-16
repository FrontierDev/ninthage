using System;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class GeologyProvinceField
    {
        internal GeologyDocument Document { get; }
        private readonly GeologyRegionGrid _regions;
        private readonly double _dx, _dz, _bandX, _bandZ;

        internal GeologyProvinceField(GeologyDocument document)
        {
            Document=document ?? throw new ArgumentNullException(nameof(document));
            _regions=document.Regions ?? throw new InvalidOperationException(
                "Regenerate terrain-constrained geological regions first.");
            _dx=document.Width/(_regions.Width-1d);
            _dz=document.Depth/(_regions.Depth-1d);
            _bandX=Math.Min(1d,document.Applied.TransitionWidth/_dx);
            _bandZ=Math.Min(1d,document.Applied.TransitionWidth/_dz);
        }

        private static double Blend(double fraction,double band)
        {
            var t=Math.Clamp((fraction-.5d+.5d*band)/band,0d,1d);
            return t*t*(3d-2d*t);
        }

        internal readonly struct Contribution
        {
            internal readonly int ID;
            internal readonly double Weight;
            internal Contribution(int id,double weight) { ID=id; Weight=weight; }
        }

        private static void Add(Span<Contribution> entries,ref int count,int id,double weight)
        {
            if (weight==0d) return;
            for (var i=0;i<count;i++)
            {
                if (entries[i].ID!=id) continue;
                entries[i]=new Contribution(id,entries[i].Weight+weight);
                return;
            }
            entries[count++]=new Contribution(id,weight);
        }

        internal bool TryGetContributions(double worldX,double worldZ,Span<Contribution> entries,
            out int count,out int dominantID)
        {
            count=0; dominantID=-1;
            if (entries.Length<4) throw new ArgumentException("Insufficient geological contribution storage.",nameof(entries));
            if (!Document.Contains(worldX,worldZ)) return false;
            var u=Math.Clamp((worldX-Document.MinX)/_dx,0d,_regions.Width-1d);
            var v=Math.Clamp((worldZ-Document.MinZ)/_dz,0d,_regions.Depth-1d);
            var x=(int)Math.Floor(u); var z=(int)Math.Floor(v);
            var nx=Math.Min(x+1,_regions.Width-1); var nz=Math.Min(z+1,_regions.Depth-1);
            var a=Blend(u-x,_bandX); var b=Blend(v-z,_bandZ);
            Add(entries,ref count,_regions.IDAt(x,z),(1d-a)*(1d-b));
            Add(entries,ref count,_regions.IDAt(nx,z),a*(1d-b));
            Add(entries,ref count,_regions.IDAt(x,nz),(1d-a)*b);
            Add(entries,ref count,_regions.IDAt(nx,nz),a*b);
            for (var i=1;i<count;i++)
            {
                var entry=entries[i];
                var j=i-1;
                while (j>=0 && entries[j].ID>entry.ID)
                {
                    entries[j+1]=entries[j]; j--;
                }
                entries[j+1]=entry;
            }
            var best=-1d;
            for (var i=0;i<count;i++)
                if (entries[i].Weight>best) { best=entries[i].Weight; dominantID=entries[i].ID; }
            return true;
        }

        internal int DominantAt(double worldX,double worldZ)
        {
            Span<Contribution> entries=stackalloc Contribution[4];
            return TryGetContributions(worldX,worldZ,entries,out _,out var id)?id:-1;
        }
    }
}
