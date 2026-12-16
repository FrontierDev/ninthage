using Game.Editor.WorldEditorV2.Heightmaps;
using System;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class GeologyStructuralField
    {
        internal const int SPACING = 512;
        internal const int MAX_AXIS = 513;
        // Gaussian standard deviations in metres, not support radii.
        private static readonly double[] ELEVATION_SIGMA = { 500d, 1500d, 3500d };
        private static readonly double[] TENSOR_SIGMA = { 1000d, 3000d, 6000d };
        private static readonly double[] SCALE_WEIGHT = { .20d, .50d, .30d };

        internal readonly struct Sample
        {
            // Axial vector: length = coherence, azimuth modulo 180 degrees.
            internal readonly double AxisX, AxisY, Relief, Position, Belt, Massif, Basin;
            internal double Coherence => Math.Clamp(Math.Sqrt(AxisX*AxisX+AxisY*AxisY),0d,1d);
            internal double Azimuth
            {
                get
                {
                    if (Coherence < 1e-8d) return 0d;
                    var a = .5d * Math.Atan2(AxisY,AxisX) * 180d / Math.PI;
                    return a < 0d ? a+180d : a;
                }
            }

            internal Sample(double axisX,double axisY,double relief,double position,
                double belt,double massif,double basin)
            {
                AxisX=axisX; AxisY=axisY; Relief=relief; Position=position;
                Belt=belt; Massif=massif; Basin=basin;
            }

            internal static Sample Lerp(Sample a,Sample b,double t)
                => new(a.AxisX+(b.AxisX-a.AxisX)*t,a.AxisY+(b.AxisY-a.AxisY)*t,
                    a.Relief+(b.Relief-a.Relief)*t,a.Position+(b.Position-a.Position)*t,
                    a.Belt+(b.Belt-a.Belt)*t,a.Massif+(b.Massif-a.Massif)*t,
                    a.Basin+(b.Basin-a.Basin)*t);
        }

        private readonly Sample[] _samples;
        private readonly double[] _fineElevation;
        internal string SourceKey { get; }
        internal double MinX { get; }
        internal double MinZ { get; }
        internal double ExtentX { get; }
        internal double ExtentZ { get; }
        internal int Width { get; }
        internal int Depth { get; }
        internal double SpacingX => ExtentX/(Width-1d);
        internal double SpacingZ => ExtentZ/(Depth-1d);

        private GeologyStructuralField(WorldAuthoringDefinition world,string key,
            int width,int depth,Sample[] samples,double[] fineElevation)
        {
            SourceKey=key; MinX=world.MinX; MinZ=world.MinZ;
            ExtentX=world.Width; ExtentZ=world.Depth;
            Width=width; Depth=depth; _samples=samples;
            _fineElevation=fineElevation;
        }

        internal Sample SampleAt(int x,int z) => _samples[z*Width+x];
        internal double ElevationAt(int x,int z) => _fineElevation[z*Width+x];

        internal bool TrySampleAt(double x,double z,out Sample sample)
        {
            sample=default;
            if (!double.IsFinite(x) || !double.IsFinite(z)
                || x<MinX || z<MinZ || x>MinX+ExtentX || z>MinZ+ExtentZ) return false;
            var u=Math.Clamp((x-MinX)/SpacingX,0d,Width-1d);
            var v=Math.Clamp((z-MinZ)/SpacingZ,0d,Depth-1d);
            var ix=(int)Math.Floor(u); var iz=(int)Math.Floor(v);
            var nx=Math.Min(ix+1,Width-1); var nz=Math.Min(iz+1,Depth-1);
            sample=Sample.Lerp(Sample.Lerp(_samples[iz*Width+ix],_samples[iz*Width+nx],u-ix),
                Sample.Lerp(_samples[nz*Width+ix],_samples[nz*Width+nx],u-ix),v-iz);
            return true;
        }

        private static double Smooth(double a,double b,double x)
        {
            var t=Math.Clamp((x-a)/(b-a),0d,1d);
            return t*t*(3d-2d*t);
        }

        private static double[] Kernel(double sigma,double spacing,int dimension)
        {
            // Bound support even for very small world extents.
            var radius=(int)Math.Clamp(Math.Ceiling(3d*sigma/spacing),1d,dimension-1d);
            var weights=new double[2*radius+1];
            double sum=0d;
            for (var k=-radius;k<=radius;k++)
            {
                var t=k*spacing/sigma;
                weights[k+radius]=Math.Exp(-.5d*t*t);
                sum+=weights[k+radius];
            }
            for (var i=0;i<weights.Length;i++) weights[i]/=sum;
            return weights;
        }

        private static void Blur(double[] input,double[] output,double[] scratch,
            int w,int d,double dx,double dz,double sigma,Action poll)
        {
            var kx=Kernel(sigma,dx,w); var kz=Kernel(sigma,dz,d);
            var rx=kx.Length/2; var rz=kz.Length/2;
            for (var z=0;z<d;z++)
            {
                if ((z&15)==0) poll?.Invoke();
                for (var x=0;x<w;x++)
                {
                    double sum=0d;
                    for (var k=-rx;k<=rx;k++)
                        sum+=input[z*w+Math.Clamp(x+k,0,w-1)]*kx[k+rx];
                    scratch[z*w+x]=sum;
                }
            }
            for (var z=0;z<d;z++)
            {
                if ((z&15)==0) poll?.Invoke();
                for (var x=0;x<w;x++)
                {
                    double sum=0d;
                    for (var k=-rz;k<=rz;k++)
                        sum+=scratch[Math.Clamp(z+k,0,d-1)*w+x]*kz[k+rz];
                    output[z*w+x]=sum;
                }
            }
        }

        internal static GeologyStructuralField Build(HeightmapTileProvider provider,
            string sourceKey,Action<string,float> progress)
        {
            if (provider==null) throw new ArgumentNullException(nameof(provider));
            if (!GeologyDocument.ValidSourceKey(sourceKey))
                throw new ArgumentException("Invalid structural source key.");
            var world=provider.Definition;
            if (!double.IsFinite(world.Width) || !double.IsFinite(world.Depth)
                || world.Width<=0d || world.Depth<=0d)
                throw new ArgumentException("Invalid structural footprint.");
            var w=(int)Math.Clamp(Math.Ceiling(world.Width/SPACING)+1d,2d,MAX_AXIS);
            var d=(int)Math.Clamp(Math.Ceiling(world.Depth/SPACING)+1d,2d,MAX_AXIS);
            var n=checked(w*d);
            var dx=world.Width/(w-1d); var dz=world.Depth/(d-1d);
            var raw=new double[n];
            for (var z=0;z<d;z++)
            {
                if ((z&15)==0) progress?.Invoke("Sample original heightmap",z/(float)d);
                for (var x=0;x<w;x++)
                {
                    var normalized=provider.Sample(world.MinX+x*dx,world.MinZ+z*dz);
                    if (!float.IsFinite(normalized) || normalized<0f || normalized>1f)
                        throw new InvalidOperationException("Invalid source elevation.");
                    raw[z*w+x]=world.MinHeight+normalized*((double)world.MaxHeight-world.MinHeight);
                }
            }
            var scratch=new double[n]; var smooth=new double[n];
            var fine=new double[n]; var xx=new double[n]; var xz=new double[n]; var zz=new double[n];
            var ax=new double[n]; var ay=new double[n];
            for (var scale=0;scale<3;scale++)
            {
                var label=$"Structural tensor {scale+1}/3";
                void Poll() => progress?.Invoke(label,scale/3f);
                Blur(raw,smooth,scratch,w,d,dx,dz,ELEVATION_SIGMA[scale],Poll);
                if (scale==0) Array.Copy(smooth,fine,n);
                for (var z=0;z<d;z++)
                {
                    if ((z&15)==0) Poll();
                    var loZ=Math.Max(0,z-1); var hiZ=Math.Min(d-1,z+1);
                    for (var x=0;x<w;x++)
                    {
                        var loX=Math.Max(0,x-1); var hiX=Math.Min(w-1,x+1);
                        var gx=(smooth[z*w+hiX]-smooth[z*w+loX])/((hiX-loX)*dx);
                        var gz=(smooth[hiZ*w+x]-smooth[loZ*w+x])/((hiZ-loZ)*dz);
                        var p=z*w+x;
                        xx[p]=gx*gx; xz[p]=gx*gz; zz[p]=gz*gz;
                    }
                }
                // Blur in place is safe: first pass reads input into distinct scratch,
                // second pass reads scratch only.
                Blur(xx,xx,scratch,w,d,dx,dz,TENSOR_SIGMA[scale],Poll);
                Blur(xz,xz,scratch,w,d,dx,dz,TENSOR_SIGMA[scale],Poll);
                Blur(zz,zz,scratch,w,d,dx,dz,TENSOR_SIGMA[scale],Poll);
                for (var p=0;p<n;p++)
                {
                    var trace=xx[p]+zz[p];
                    if (trace<=1e-14d) continue;
                    // Tangent doubled azimuth: (Jxx-Jzz,-2*Jxz)/trace.
                    // Attenuate low gradient energy even when perfectly directional.
                    var weight=SCALE_WEIGHT[scale]*Smooth(.005d,.04d,Math.Sqrt(trace));
                    ax[p]+=weight*(xx[p]-zz[p])/trace;
                    ay[p]-=weight*2d*xz[p]/trace;
                }
            }
            // smooth now holds broad-scale elevation; relief is RMS fine/broad
            // residual in a regional neighbourhood, not peak-to-trough range.
            for (var p=0;p<n;p++)
            {
                var h=fine[p]-smooth[p];
                xx[p]=h*h;
            }
            Blur(xx,xx,scratch,w,d,dx,dz,2000d,
                ()=>progress?.Invoke("Relief and position",0f));
            var samples=new Sample[n];
            for (var p=0;p<n;p++)
            {
                var coherence=Math.Clamp(Math.Sqrt(ax[p]*ax[p]+ay[p]*ay[p]),0d,1d);
                var relief=Math.Sqrt(Math.Max(0d,xx[p]));
                var position=fine[p]-smooth[p];
                var rugged=Smooth(30d,150d,relief);
                var upper=Smooth(-50d,100d,position);
                var belt=rugged*coherence;
                var massif=rugged*(1d-coherence)*upper;
                var basin=Smooth(20d,150d,-position)*(1d-.5d*rugged);
                samples[p]=new Sample(ax[p],ay[p],relief,position,belt,massif,basin);
            }
            progress?.Invoke("Structural analysis complete",1f);
            return new GeologyStructuralField(world,sourceKey,w,d,samples,fine);
        }
    }
}
