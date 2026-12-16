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

        internal bool TryGetWeights(double worldX,double worldZ,Span<double> weights,out int dominantID)
        {
            dominantID=-1;
            var count=Document.ProvinceCount;
            if (weights.Length<count)
                throw new ArgumentException("Insufficient province weight storage.",nameof(weights));
            weights.Slice(0,count).Clear();
            if (!Document.Contains(worldX,worldZ)) return false;
            var u=Math.Clamp((worldX-Document.MinX)/_dx,0d,_regions.Width-1d);
            var v=Math.Clamp((worldZ-Document.MinZ)/_dz,0d,_regions.Depth-1d);
            var x=(int)Math.Floor(u); var z=(int)Math.Floor(v);
            var nx=Math.Min(x+1,_regions.Width-1); var nz=Math.Min(z+1,_regions.Depth-1);
            var a=Blend(u-x,_bandX); var b=Blend(v-z,_bandZ);
            weights[_regions.IDAt(x,z)]+=(1d-a)*(1d-b);
            weights[_regions.IDAt(nx,z)]+=a*(1d-b);
            weights[_regions.IDAt(x,nz)]+=(1d-a)*b;
            weights[_regions.IDAt(nx,nz)]+=a*b;
            var best=-1d;
            for (var i=0;i<count;i++)
                if (weights[i]>best) { best=weights[i]; dominantID=i; }
            return true;
        }

        internal int DominantAt(double worldX,double worldZ)
        {
            Span<double> weights=stackalloc double[GeologyDocument.MAX_PROVINCES];
            return TryGetWeights(worldX,worldZ,weights,out var id)?id:-1;
        }
    }
}
