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
            fresh.KaraokeHighlight=false;fresh.HdrLyricHighlights=true;fresh.Save();
            var lyricOptions=Preferences.Load();
            Check(!lyricOptions.KaraokeHighlight&&lyricOptions.HdrLyricHighlights,"Turning off karaoke preserves the saved HDR preference");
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
            Check(LyricHdrPolicy.White(true,true,false,true,200,1000)==3.5f&&
                LyricHdrPolicy.White(true,true,false,true,200,240)==3f,"HDR ink targets 1.4 times SDR paper white up to panel peak");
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
