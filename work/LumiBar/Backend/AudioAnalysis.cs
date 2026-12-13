using System.Buffers.Binary;

namespace LumiBar;

internal static class AudioSamples
{
    internal static bool Supported(int bits,bool floating)=>floating?bits is 32 or 64:bits is 8 or 16 or 24 or 32;
    internal static float Read(ReadOnlySpan<byte> data,int bits,bool floating)
    {
        double sample;
        if(floating)sample=bits==32?BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data)):BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(data));
        else sample=bits switch{
            8=>(data[0]-128)/128d,
            16=>BinaryPrimitives.ReadInt16LittleEndian(data)/32768d,
            24=>((data[0]|data[1]<<8|data[2]<<16)<<8>>8)/8388608d,
            32=>BinaryPrimitives.ReadInt32LittleEndian(data)/2147483648d,
            _=>0
        };
        return double.IsFinite(sample)?(float)Math.Clamp(sample,-1,1):0;
    }
}

/// <summary>One analyzer per capture. Partial frames never survive a device replacement.</summary>
internal sealed class SpectrumAnalyzer
{
    private const int Size=2048;
    private readonly double[] _real=new double[Size],_imag=new double[Size];
    private readonly float[] _samples=new float[Size];
    private readonly int[] _edges=new int[SpectrumMotion.Count+1];
    private readonly float[] _bars=new float[SpectrumMotion.Count];
    private int _rate;
    internal ReadOnlySpan<float> Bars=>_bars;
    internal ReadOnlySpan<int> Edges=>_edges;

    private void ConfigureBars(int rate)
    {
        _rate=rate;
        var first=Math.Max(1,(int)Math.Ceiling(45d*Size/rate));
        var end=Math.Min(Size/2,(int)Math.Ceiling(16000d*Size/rate));
        // A pure logarithmic scale would reuse bass bins. Shift the origin and
        // reserve one distinct FFT bin per bar, including at high sample rates.
        var count=Math.Clamp(end-first,0,SpectrumMotion.Count);
        Array.Fill(_edges,end);
        if(count==0)return;
        _edges[0]=first;
        const double shift=5;
        for(var i=1;i<count;i++)
        {
            var edge=(first+shift)*Math.Pow((end+shift)/(first+shift),i/(double)count)-shift;
            _edges[i]=Math.Clamp((int)Math.Round(edge),_edges[i-1]+1,end-(count-i));
        }
    }

    private float Peak(int start,int end)
    {
        double power=0;
        for(var i=start;i<end;i++)power=Math.Max(power,_real[i]*_real[i]+_imag[i]*_imag[i]);
        return (float)Math.Clamp((20*Math.Log10(Math.Sqrt(power)/Size+1e-9)+75)/65,0,1);
    }
    private readonly double[] _window=Enumerable.Range(0,Size).Select(i=>.5*(1-Math.Cos(2*Math.PI*i/(Size-1)))).ToArray();
    private int _count;
    internal float[]? Add(float sample,int sampleRate)
    {
        _samples[_count++]=float.IsFinite(sample)?sample:0;
        if(_count<Size)return null;
        for(var i=0;i<Size;i++){_real[i]=_samples[i]*_window[i];_imag[i]=0;}
        // Keep the 2048-sample frequency resolution, but use overlapping windows.
        // At 44.1/48 kHz this produces 86/94 analysis frames per second, leaving
        // headroom for packetized WASAPI callbacks and the 40 Hz IPC consumer.
        var hop=sampleRate>0?Math.Min(Size/4,Math.Max(1,sampleRate/60)):Size/4;
        Array.Copy(_samples,hop,_samples,0,Size-hop);_count=Size-hop;
        for(int i=1,j=0;i<Size;i++){
            var bit=Size>>1;for(; (j&bit)!=0;bit>>=1)j^=bit;j^=bit;
            if(i<j){(_real[i],_real[j])=(_real[j],_real[i]);(_imag[i],_imag[j])=(_imag[j],_imag[i]);}
        }
        for(var length=2;length<=Size;length<<=1){
            var angle=-2*Math.PI/length;var baseR=Math.Cos(angle);var baseI=Math.Sin(angle);
            for(var start=0;start<Size;start+=length){
                double wr=1,wi=0;
                for(var j=0;j<length/2;j++){
                    var a=start+j;var b=a+length/2;var vr=_real[b]*wr-_imag[b]*wi;var vi=_real[b]*wi+_imag[b]*wr;
                    _real[b]=_real[a]-vr;_imag[b]=_imag[a]-vi;_real[a]+=vr;_imag[a]+=vi;
                    (wr,wi)=(wr*baseR-wi*baseI,wr*baseI+wi*baseR);
                }
            }
        }
        var levels=new float[20];
        if(sampleRate<=0){Array.Clear(_bars);return levels;}
        if(_rate!=sampleRate)ConfigureBars(sampleRate);
        for(var i=0;i<_bars.Length;i++)_bars[i]=Peak(_edges[i],_edges[i+1]);
        // Preserve the v1 plug-in and library meter's original 20 log bands.
        for(var band=0;band<20;band++){
            var low=45*Math.Pow(16000d/45,band/20d);var high=45*Math.Pow(16000d/45,(band+1)/20d);if(low>=sampleRate/2d)continue;
            var start=Math.Clamp((int)Math.Ceiling(low*Size/sampleRate),1,Size/2-1);var end=Math.Clamp((int)Math.Ceiling(high*Size/sampleRate),start+1,Size/2);
            levels[band]=Peak(start,end);
        }
        return levels;
    }
}

internal sealed class AudioCaptureState
{
    private sealed record Frame(long Session,long At,float[] Levels,string Status,float[]? Bars=null);
    private readonly object _gate=new();
    private long _sequence;
    private Frame _frame=new(0,0,new float[20],"等待音频");
    internal string Status=>Volatile.Read(ref _frame).Status;
    internal long Begin()
    {
        lock(_gate)
        {
            var session=++_sequence;
            Volatile.Write(ref _frame,new(session,0,new float[20],"系统输出音频"));
            return session;
        }
    }
    internal bool Publish(long session,float[] levels,long monotonicMs,ReadOnlySpan<float> bars)
    {
        lock(_gate)
        {
            if(session==0||session!=_frame.Session||levels.Length!=20||bars.Length!=SpectrumMotion.Count)return false;
            Volatile.Write(ref _frame,_frame with{At=monotonicMs,Levels=Snapshot(levels),Bars=Snapshot(bars)});
            return true;
        }
        static float[] Snapshot(ReadOnlySpan<float> values)
        {
            var result=new float[values.Length];
            for(var i=0;i<values.Length;i++)result[i]=float.IsFinite(values[i])?Math.Clamp(values[i],0,1):0;
            return result;
        }
    }
    internal bool End(long session,string status)
    {
        lock(_gate)
        {
            if(session==0||session!=_frame.Session)return false;
            Volatile.Write(ref _frame,new(0,0,new float[20],status));
            return true;
        }
    }
    internal void Reset(string status){lock(_gate)Volatile.Write(ref _frame,new(0,0,new float[20],status));}
    internal float[] Read(long monotonicMs)
    {
        var frame=Volatile.Read(ref _frame);
        return frame.Session==0||monotonicMs-frame.At>300?new float[20]:(float[])frame.Levels.Clone();
    }
    internal float[] ReadBars(long monotonicMs)
    {
        var frame=Volatile.Read(ref _frame);
        // Loopback can stop sending packets altogether in silence. Give the
        // display a short grace period, then let its own motion handle decay.
        return frame.Session==0||monotonicMs-frame.At>100||frame.Bars==null
            ?new float[SpectrumMotion.Count]:(float[])frame.Bars.Clone();
    }
}
