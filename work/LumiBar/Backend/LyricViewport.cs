namespace LumiBar;

internal static class LyricViewport
{
    internal const double SpeedLimit=48; // DIP / second
    internal static bool TooFast(double overflow,double seconds)=>
        double.IsFinite(seconds)&&seconds>0&&overflow>Math.Max(1,seconds*SpeedLimit);

    internal static double KeepVisible(double offset,double edge,double natural,double visible,bool rtl)
    {
        var overflow=Math.Max(0,natural-visible);
        var headroom=Math.Min(36,visible*.2);
        var limit=rtl?edge-headroom:edge+headroom-visible;
        return Math.Clamp(rtl?Math.Min(offset,limit):Math.Max(offset,limit),0,overflow);
    }

    internal static double Travel(double progress,double overflow,double seconds,bool linear)
    {
        var p=double.IsFinite(progress)?Math.Clamp(progress,0,1):0;
        if(linear||seconds<=0||overflow<=1)return p;
        // Blend in a gentle start and finish only if there is time for both.
        var ease=Math.Clamp((SpeedLimit*seconds/overflow-1)*2,0,1);
        return p+ease*(p*p*(3-2*p)-p);
    }
}
