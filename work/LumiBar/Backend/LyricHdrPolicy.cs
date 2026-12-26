using System.Numerics;

namespace LumiBar;

internal static class LyricHdrPolicy
{
    internal const string Low="Low",High="High";

    // Windows maps 1.0 in linear scRGB to 80 nits. Both levels use the
    // monitor's current SDR white as their baseline, never the panel's peak.
    internal static float White(bool enabled,bool dark,bool highContrast,bool hdr,double paper,double peak,string brightness=High)
    {
        if(!enabled||!dark||highContrast||!hdr||!double.IsFinite(paper)||paper<=0||
            !double.IsFinite(peak)||peak<=paper||paper>=10000)return 0;
        var multiplier=brightness==Low?1.3:1.6;
        return (float)(Math.Min(paper*multiplier,Math.Min(peak,10000))/80);
    }

    internal static Vector4 Ink(byte r,byte g,byte b,float white)
    {
        static float Linear(float v)=>v<=.04045f?v/12.92f:MathF.Pow((v+.055f)/1.055f,2.4f);
        var rgb=new Vector3(Linear(r/255f),Linear(g/255f),Linear(b/255f));
        var max=Math.Max(rgb.X,Math.Max(rgb.Y,rgb.Z));
        return max>0&&white>0?new(rgb*(white/max),1):Vector4.Zero;
    }
}
