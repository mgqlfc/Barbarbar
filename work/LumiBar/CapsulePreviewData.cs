using Microsoft.UI;

namespace LumiBar;

// Settings commands modify only this copy, never a GSMTC session or preferences.
internal sealed class CapsulePreviewData
{
    internal Track? Track {get;private set;}
    internal List<LyricLine> Lines {get;private set;}=[];
    internal double Offset {get;private set;}
    internal bool IsSample {get;private set;}
    private string? _sourceKey;
    private bool? _playing;
    private int _sample;
    private bool _forceSample;
    private byte[]? _sampleArt;private bool _artAttempted;
    private readonly float[] _bands=new float[SpectrumMotion.Count];
    internal event Action? Changed;
    internal void Sync()
    {
        var app=App.Instance;var source=app.Track;
        if(_sourceKey!=source?.Key){_sourceKey=source?.Key;_playing=null;_forceSample=false;}
        IsSample=source==null||_forceSample;
        if(!IsSample)
        {
            Track=source! with{Playing=_playing??source!.Playing,Controls=new(true,true,true,false)};
            Lines=app.Lines;Offset=app.CurrentLyricsOffset;return;
        }
        if(!_artAttempted)
        {
            _artAttempted=true;try{_sampleArt=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"Assets","LumiBar.png"));}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){ }
        }
        var playing=_playing??true;
        var seconds=Ui.SystemAnimationsEnabled&&app.Prefs.Animations?Environment.TickCount64/1000d%24:8;
        Track=new(_sample%2==0?"City Lights":"A Quiet Morning",Brand.Name,"预览样例",Brand.Name,playing,seconds,24,_sampleArt,
            ColorHelper.FromArgb(255,145,156,239),"settings-preview-"+_sample,new(true,true,true,false),SecondaryAccent:ColorHelper.FromArgb(255,210,165,227));
        if(Lines.Count!=3||!Lines[0].Text.StartsWith("The city",StringComparison.Ordinal))
            Lines=[new(0,"The city lights are calling",[new(0,3,"The city "),new(3,6,"lights "),new(6,8,"are calling")],8,"听见城市灯火的呼唤","预览样例"),new(8,"A little light along the way",VocalEnd:16,Translation:"点亮沿途的一点微光",TranslationSource:"预览样例"),new(16,"Stay here for a little while",VocalEnd:24,Translation:"在这里再停留片刻",TranslationSource:"预览样例")];
        Offset=0;
    }
    internal void Toggle(){_playing=!(Track?.Playing??true);Sync();Changed?.Invoke();}
    internal void FollowCurrent()
    {
        _forceSample=false;
        _playing=null;
        Sync();
        Changed?.Invoke();
    }
    internal void Step(int direction){_forceSample=true;_sample=Math.Max(0,_sample+direction);Sync();Changed?.Invoke();}
    internal float[] Bands()
    {
        if(!IsSample)return App.Instance.Spectrum.DisplayLevels();
        var time=Ui.SystemAnimationsEnabled&&App.Instance.Prefs.Animations?Environment.TickCount64/900d:0;
        for(var i=0;i<_bands.Length;i++)_bands[i]=(float)(.13+.48*Math.Abs(Math.Sin(time+i*.41))*Math.Exp(-i*.0175));
        return _bands;
    }
}
