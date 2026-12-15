using System.Numerics;

namespace LumiBar;

internal static class LyricHdrPolicy
{
    // Linear scRGB maps 1.0 to 80 nits. Respect Windows' SDR content slider
    // and the display's peak, with the same relative headroom as the Mac app.
    internal static float White(bool enabled,bool dark,bool highContrast,bool hdr,double paper,double peak)
    {
        if(!enabled||!dark||highContrast||!hdr||!double.IsFinite(paper)||paper<=0||
            !double.IsFinite(peak)||peak<=paper)return 0;
        return (float)(Math.Min(Math.Min(paper*1.4,peak),10000)/80);
    }

    internal static Vector4 Ink(byte r,byte g,byte b,float white)
    {
        static float Linear(float v)=>v<=.04045f?v/12.92f:MathF.Pow((v+.055f)/1.055f,2.4f);
        var rgb=new Vector3(Linear(r/255f),Linear(g/255f),Linear(b/255f));
        var max=Math.Max(rgb.X,Math.Max(rgb.Y,rgb.Z));
        return max>0&&white>0?new(rgb*(white/max),1):Vector4.Zero;
    }
}
