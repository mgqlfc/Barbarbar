namespace LumiBar;

// A peak changes the geometry on the current update. Only falling bars use
// elapsed time, so the feel is independent of the display's refresh rate.
internal sealed class SpectrumMotion
{
    internal const int Count=40;
    private const double FallMs=86;
    private readonly float[] _peaks=new float[Count];
    private readonly long[] _peakTime=new long[Count];
    internal readonly float[] Levels=new float[Count];

    internal void Update(ReadOnlySpan<float> bands,bool playing,double sensitivity,long now)
    {
        var gain=double.IsFinite(sensitivity)?(float)Math.Clamp(sensitivity,0,10):1;
        for(var i=0;i<Count;i++)
        {
            var input=playing&&i<bands.Length&&float.IsFinite(bands[i])?Math.Clamp(bands[i]*gain,0,1):0;
            if(input<Levels[i])
            {
                // Interleave the release times instead of sweeping across the row.
                // The critically damped response starts gently and never bounces.
                var delay=i*17%31;
                var t=Math.Max(0,now-_peakTime[i]-delay)/FallMs;
                var falling=(float)(_peaks[i]*(1+t)*Math.Exp(-t));
                if(falling>input&&falling>=.001f){Levels[i]=falling;continue;}
            }
            _peakTime[i]=now;
            _peaks[i]=Levels[i]=input;
        }
    }
}
