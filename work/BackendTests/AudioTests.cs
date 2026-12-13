using LumiBar;

internal static class AudioTests
{
    internal static List<string> Run()
    {
        var result=new List<string>();void Check(bool value,string name)=>result.Add($"{(value?"PASS":"FAIL")} {name}");
        Check(AudioSamples.Read([0,0,128],24,false)==-1&&AudioSamples.Read([255,255,127],24,false)>.999f,"24-bit PCM sign extension handles full range");
        Check(AudioSamples.Read([0,128],16,false)==-1&&AudioSamples.Read([0,0],16,false)==0,"16-bit PCM silence and negative full scale decode correctly");
        Check(AudioSamples.Read([128],8,false)==0&&AudioSamples.Read([0],8,false)==-1,"Unsigned 8-bit PCM centers on 128");
        Check(AudioSamples.Read(BitConverter.GetBytes(float.NaN),32,true)==0&&AudioSamples.Read(BitConverter.GetBytes(double.PositiveInfinity),64,true)==0,"Non-finite audio input becomes silence");
        var tone=new SpectrumAnalyzer();float[]? levels=null;for(var i=0;i<2048;i++)levels=tone.Add((float)Math.Sin(2*Math.PI*1000*i/48000),48000);
        Check(levels!=null&&Array.IndexOf(levels,levels.Max())==10,"1 kHz tone peaks in the expected logarithmic frequency band");
        Check(levels!.All(x=>float.IsFinite(x)&&x>=0&&x<=1),"FFT returns twenty finite normalized magnitudes");
        foreach(var rate in new[]{48000,44100,16000}){
            var analyzer=new SpectrumAnalyzer();var frames=0;var valid=true;
            for(var i=0;i<rate;i++){var frame=analyzer.Add((float)Math.Sin(2*Math.PI*1000*i/rate),rate);if(frame!=null){frames++;valid&=frame.Length==20&&frame.All(x=>float.IsFinite(x)&&x>=0&&x<=1);}}
            Check(frames>=30&&valid,$"Overlapping FFT delivers 30+ fresh valid frames at {rate} Hz including warmup");
        }
        var silent=new SpectrumAnalyzer();for(var i=0;i<2048;i++)levels=silent.Add(0,48000);Check(levels!.All(x=>x==0),"Silent input does not fabricate spectrum activity");
        var half=new SpectrumAnalyzer();for(var i=0;i<1000;i++)half.Add(1,48000);var replacement=new SpectrumAnalyzer();for(var i=0;i<1048;i++)levels=replacement.Add(0,48000);Check(levels==null,"Replacement capture does not inherit a partial FFT frame");
        foreach(var rate in new[]{16000,44100,48000,96000,192000})
        {
            var fft=new SpectrumAnalyzer();
            for(var i=0;i<2048;i++)fft.Add(0,rate);
            var edges=fft.Edges.ToArray();
            Check(edges.Length==41&&edges.Zip(edges.Skip(1)).All(p=>p.First<p.Second)&&
                edges[0]==Math.Ceiling(45d*2048/rate)&&edges[^1]==Math.Min(1024,Math.Ceiling(16000d*2048/rate)),
                $"40 disjoint display bands cover the usable spectrum at {rate} Hz");
            var resolved=0;
            for(var band=0;band<40;band++)
            {
                var bin=(edges[band]+edges[band+1]-1)/2;
                var probe=new SpectrumAnalyzer();
                for(var i=0;i<2048;i++)probe.Add((float)(.2*Math.Sin(2*Math.PI*bin*i/2048)),rate);
                var bars=probe.Bars.ToArray();
                if(Array.IndexOf(bars,bars.Max())==band&&bars.Count(x=>x==bars.Max())==1)resolved++;
            }
            Check(resolved==40,$"Separate tones isolate {resolved}/40 spectrum peaks at {rate} Hz");
        }
        var bars40=Enumerable.Repeat(.8f,40).ToArray();
        var motion=new SpectrumMotion();
        motion.Update(bars40,true,1,1000);
        Check(motion.Levels.All(v=>v==.8f),"All 40 bars attack at full input on their first frame");
        motion.Update([],true,1,1020);
        Check(motion.Levels[0]<.8f&&motion.Levels.Any(v=>v==.8f),"Neighboring releases start at different times");
        motion.Update([],true,1,1100);
        var fall=motion.Levels.ToArray();
        Check(fall.Min()>.53&&fall.Max()<.70&&fall.Distinct().Count()==31,"Spectrum release carries weight with 31 staggered timings");
        var one=new float[40];one[7]=1;
        motion.Update(one,true,1,1101);
        Check(motion.Levels[7]==1&&motion.Levels[6]<=fall[6]&&motion.Levels[8]<=fall[8],"A second attack interrupts a fall without pulling neighboring bars up");
        motion.Update([],false,1,2101);
        Check(motion.Levels.All(v=>v==0),"Long gaps and pause clear old spectrum peaks");
        var slower=new SpectrumMotion();slower.Update(bars40,true,1,1000);slower.Update([],true,1,1100);
        Check(fall.SequenceEqual(slower.Levels),"Elapsed-time release is independent of redraw cadence");
        motion.Update([float.NaN,float.PositiveInfinity,.4f],true,2,2102);
        Check(motion.Levels[2]==.8f&&motion.Levels.Count(v=>v>0)==1,"Each bar applies gain once and ignores invalid samples");
        var state=new AudioCaptureState();var old=state.Begin();state.Publish(old,Enumerable.Repeat(.5f,20).ToArray(),1000,bars40);var current=state.Begin();state.Publish(current,Enumerable.Repeat(.8f,20).ToArray(),1100,bars40);
        Check(!state.Publish(old,new float[20],1200,new float[40])&&state.Read(1200)[0]==.8f,"Old capture callback cannot overwrite new device spectrum");
        Check(!state.End(old,"old stopped")&&state.Read(1200)[0]==.8f,"Late stopped event cannot clear new capture");
        bars40[0]=0;
        var displayed=state.ReadBars(1200);displayed[1]=0;
        Check(state.ReadBars(1200).All(x=>x==.8f)&&state.ReadBars(1500).All(x=>x==0),
            "Display snapshot is isolated from capture buffers, late callbacks and stale audio");
        Check(state.ReadBars(1201).All(x=>x==0)&&state.Read(1201)[0]==.8f,
            "Packet loss releases display peaks after 100 ms without changing the legacy meter lifetime");
        var copy=state.Read(1200);copy[0]=0;Check(state.Read(1200)[0]==.8f,"Clients cannot mutate shared audio state");
        Check(state.Read(1500).All(x=>x==0),"Stale capture fades to zero after 300 ms without data");
        Check(state.End(current,"stopped")&&state.Read(1200).All(x=>x==0)&&state.ReadBars(1200).All(x=>x==0),"Stopping active capture clears its spectrum");
        var prefs=new Preferences{FontFamily="https://example.invalid/font.ttf"};prefs.Normalize();Check(prefs.FontFamily==null,"Custom font setting cannot become a remote font URI");
        return result;
    }
}
