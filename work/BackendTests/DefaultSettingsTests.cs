using System.Text.Json;
using LumiBar;
internal static class DefaultSettingsTests
{
    internal static List<string> Run()
    {
        var results=new List<string>();void Check(bool ok,string name)=>results.Add($"{(ok?"PASS":"FAIL")} {name}");
        var oldPath=Environment.GetEnvironmentVariable("LUMIBAR_DATA_DIR");
        var folder=Path.Combine(AppContext.BaseDirectory,"test-data","defaults-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);Environment.SetEnvironmentVariable("LUMIBAR_DATA_DIR",folder);
        try{
            var fresh=Preferences.Load();
            Check(fresh.GlassOpacity==.5&&fresh.Glow==.26&&fresh.CoverSaturation==.8&&fresh.Gap==4&&fresh.LyricsFontSize==22&&fresh.Sensitivity==1.2,"A fresh profile receives the captured visual, spacing and lyrics defaults");
            Check(fresh.Theme=="System"&&fresh.AutoLocateCity&&fresh.AutoStart&&fresh.Animations&&fresh.CoverGlow&&fresh.Spectrum&&fresh.AutoLyrics,"A fresh profile receives the captured feature switches");
            Check(fresh.FontFamily==null&&fresh.ChineseFontFamily==null&&fresh.WesternFontFamily==null&&fresh.WeatherRefreshMinutes==20&&fresh.MusicWidth==238&&!fresh.Fahrenheit&&!fresh.WindMetersPerSecond,"Bundled font selection, weather interval and units match the capture");
            Check(fresh.KaraokeHighlight&&!fresh.HdrLyricHighlights,"Word highlight defaults on, HDR defaults off");
            Check(fresh.HdrLyricBrightness==LyricHdrPolicy.High,"A fresh profile defaults to high intensity without enabling HDR");
            fresh.KaraokeHighlight=false;fresh.HdrLyricHighlights=true;fresh.HdrLyricBrightness=LyricHdrPolicy.Low;fresh.Save();
            var lyricOptions=Preferences.Load();
            Check(!lyricOptions.KaraokeHighlight&&lyricOptions.HdrLyricHighlights&&lyricOptions.HdrLyricBrightness==LyricHdrPolicy.Low,"Turning off karaoke preserves the saved HDR preference and low intensity");
            Check(!FrontendPortContract.LyricPolicyChanged(new Preferences(),lyricOptions),"Lyric lighting does not change source selection");
            var privateFields=new[]{"City","Favorites","LyricsOffsets","EnabledPlugins","ApiKey","Token","Password"};
            Check(PreferenceDefaults.Manifest.EnumerateObject().Count()==28&&fresh.TaskbarPosition=="Right"&&!PreferenceDefaults.Manifest.EnumerateObject().Any(p=>privateFields.Contains(p.Name))&&fresh.City==null&&fresh.Favorites.Count==0&&fresh.LyricsOffsets.Count==0&&fresh.EnabledPlugins.Count==0,"The shipping manifest excludes location, song adjustments, credentials and local plugin state");
            fresh.GlassOpacity=.83;fresh.Glow=.41;fresh.Gap=12;fresh.LyricsFontSize=28;fresh.AutoLocateCity=false;fresh.AutoStart=false;fresh.LyricsOffsets["saved-song"]=-.5;fresh.Save();
            var saved=Preferences.Load();
            Check(saved.GlassOpacity==.83&&saved.Glow==.41&&saved.Gap==12&&saved.LyricsFontSize==28&&!saved.AutoLocateCity&&!saved.AutoStart&&saved.LyricsOffsets["saved-song"]==-.5,"Existing preferences and per-song timing override shipping defaults after reload");
            File.WriteAllText(Path.Combine(folder,"settings.json"),"""{"GlassOpacity":0.88,"Glow":0.33,"AutoStart":false,"AutoLocateCity":false}""");
            var partial=Preferences.Load();
            Check(partial.GlassOpacity==.88&&partial.Glow==.33&&!partial.AutoStart&&!partial.AutoLocateCity&&partial.Gap==4&&partial.LyricsFontSize==22,"Older partial settings retain saved choices and use shipping defaults only for missing fields");
            Check(CapsuleLyricTimeline.SongProgress(15,60,true,false,false)==.25&&
                CapsuleLyricTimeline.SongProgress(61,60,true,false,false)==1,"Song title tracks elapsed time and clamps a late player update");
            Check(CapsuleLyricTimeline.SongProgress(3,0,true,false,false)==null&&
                CapsuleLyricTimeline.SongProgress(double.NaN,80,true,false,false)==null&&
                CapsuleLyricTimeline.SongProgress(3,80,false,false,false)==null&&
                CapsuleLyricTimeline.SongProgress(3,80,true,true,false)==null&&
                CapsuleLyricTimeline.SongProgress(3,80,true,false,true)==null,"Song title skips missing or untrusted clocks, loading and video");
            var introClock=new CapsuleLyricTimeline([new LyricLine(9,"A first vocal")]);
            Check(introClock.IntroProgress(4,1,60)==.5&&introClock.IntroProgress(8,1,60)==null&&
                introClock.IntroProgress(1,7,60)==null,"Title progress respects offsets and stops at vocals or a brief intro");
            Check(partial.KaraokeHighlight&&!partial.HdrLyricHighlights,"Existing profiles retain SDR karaoke");
            Check(partial.HdrLyricBrightness==LyricHdrPolicy.High,"Legacy settings without an HDR level default to high");
            var previous=JsonSerializer.Deserialize<Preferences>("""{"KaraokeHighlight":true,"HdrLyricHighlights":true}""")!;
            previous.Normalize();
            Check(previous.HdrLyricHighlights&&previous.HdrLyricBrightness==LyricHdrPolicy.High,"Existing HDR users keep the switch and get the default high level");
            previous.HdrLyricBrightness=" unknown ";previous.Normalize();
            Check(previous.HdrLyricBrightness==LyricHdrPolicy.High,"Invalid HDR levels normalize to high");
            previous.HdrLyricBrightness=" low ";previous.Normalize();
            Check(previous.HdrLyricBrightness==LyricHdrPolicy.Low,"Saved low level survives normalization");
            Check(LyricHdrPolicy.White(true,true,false,true,200,1000)==4f&&
                LyricHdrPolicy.White(true,true,false,true,200,1000,LyricHdrPolicy.High)==4f&&
                LyricHdrPolicy.White(true,true,false,true,200,1000,LyricHdrPolicy.Low)==3.25f,
                "HDR ink targets high 1.6 times or low 1.3 times SDR paper white");
            Check(LyricHdrPolicy.White(true,true,false,true,200,240,LyricHdrPolicy.High)==3f&&
                LyricHdrPolicy.White(true,true,false,true,200,240,LyricHdrPolicy.Low)==3f&&
                LyricHdrPolicy.White(true,true,false,true,200,280,LyricHdrPolicy.High)==3.5f&&
                LyricHdrPolicy.White(true,true,false,true,200,280,LyricHdrPolicy.Low)==3.25f,
                "Both HDR levels respect the monitor peak without overdriving the low setting");
            Check(LyricHdrPolicy.White(true,true,false,true,8000,15000,LyricHdrPolicy.Low)==125f&&
                LyricHdrPolicy.White(true,true,false,true,10000,15000)==0&&
                LyricHdrPolicy.White(true,true,false,true,240,240,LyricHdrPolicy.Low)==0&&
                LyricHdrPolicy.White(true,true,false,false,200,1000,LyricHdrPolicy.Low)==0,
                "HDR limits stay safe for invalid paper white, insufficient headroom and SDR");
            Check(LyricHdrPolicy.White(false,true,false,true,200,1000)==0&&
                LyricHdrPolicy.White(true,false,false,true,200,1000)==0&&LyricHdrPolicy.White(true,true,true,true,200,1000)==0&&
                LyricHdrPolicy.White(true,true,false,false,200,1000)==0,"Disabled, light theme, high contrast and SDR cannot request HDR");
            Check(new[]{double.NaN,0,-10,double.PositiveInfinity}.All(bad=>
                LyricHdrPolicy.White(true,true,false,true,bad,1000)==0&&LyricHdrPolicy.White(true,true,false,true,200,bad)==0)&&
                LyricHdrPolicy.White(true,true,false,true,200,180)==0,"Unsupported and invalid HDR luminance fall back to SDR");
            var ink=LyricHdrPolicy.Ink(255,128,0,3.5f);
            Check(ink.X==3.5f&&ink.Y is >.75f and <.76f&&ink.Z==0&&ink.W==1,"HDR ink uses extended linear sRGB and preserves the hue");
            var invalid=new Preferences{Glow=double.NaN,CoverSaturation=double.NaN,GlassOpacity=double.NaN,Sensitivity=double.NaN};invalid.Normalize();
            Check(invalid.Glow==.26&&invalid.CoverSaturation==.8&&invalid.GlassOpacity==.5&&invalid.Sensitivity==1.2,"Invalid saved numbers recover to the same shipping defaults");
        }finally{Environment.SetEnvironmentVariable("LUMIBAR_DATA_DIR",oldPath);}
        return results;
    }
}
