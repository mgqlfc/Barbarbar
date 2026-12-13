using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
namespace LumiBar;
public partial class App
{
    private async Task InspectLyricMatching()
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var ct=limit.Token;
        var results=new Dictionary<string,bool>();
        Track NewTrack(string key)=>new("Never Gonna Give You Up","Rick Astley","Whenever You Need Somebody","lyrics-qa",
            true,60,213,null,Windows.UI.Color.FromArgb(255,100,140,190),key,Kind:PlaybackKind.Music);
        try
        {
            var fresh=NewTrack("qa-fresh");
            var selected=await Lyrics.Get(fresh,ct);
            var saved=Lyrics.Library.Find(fresh.Key);
            results["New recording applied a qualified candidate without locking"]=saved is {HasLyrics:true,Locked:false,ManualSource:false}&&
                saved.AutomaticMatchRevision==LyricMatchScore.AutomaticMatchRevision&&selected.lines.Count==saved.Lines!.Length;

            var legacy=NewTrack("qa-legacy");
            var existing=Lyrics.Observe(legacy);
            var (lrclib,_,_)=await OnlineLyricCatalog.FindLrclib(existing,ct);
            if(lrclib==null||saved is not {HasWords:true,Source:{ } freshSource,Lines:{ } realWordLines})
                throw new InvalidOperationException("The real lyric sources could not provide both versions.");
            var wordSource=OnlineLyricCatalog.SourceName(freshSource)??throw new InvalidOperationException("Unknown word lyric source.");
            var wordCandidate=new LyricCandidate(existing.Title,existing.Artist,existing.Album,existing.Duration,wordSource,realWordLines);
            var oldLines=LyricTranslation.Fill(existing,lrclib,[wordCandidate],preserveLineBoundaries:true);
            var old=Lyrics.Library.Replace(existing,existing with
            {
                Source="同步歌词 · LRCLIB",Lines=oldLines,AutomaticMatchRevision=1
            });
            var initial=await Lyrics.Get(legacy,ct);
            var oldTranslated=oldLines.Count(line=>!string.IsNullOrWhiteSpace(line.Translation));
            results["Legacy lyrics remain available before validation"]=oldTranslated>0&&
                !old.HasWords&&initial.lines.SequenceEqual(old.Lines!);

            var candidateWithoutTranslations=wordCandidate with{Lines=realWordLines.Select(line=>
                line with{Translation=null,TranslationSource=null}).ToArray()};
            var carried=LyricTranslation.Fill(old,candidateWithoutTranslations,[lrclib with{Lines=oldLines}]);
            results["Missing translations can still be supplemented using aligned cached lyrics"]=
                LyricTranslation.HasTranslationCoverage(old,oldLines,wordCandidate with{Lines=carried});

            var refreshed=await Lyrics.UpgradeOnlineLyrics(legacy.Key,true,ct);
            var used=Lyrics.Library.Find(legacy.Key);
            var reopened=new LyricLibraryStore(Path.Combine(Preferences.DataPath,"lyric-library")).Find(legacy.Key);
            results["Revision-1 cache upgrades to higher quality word lyrics and persists its translation coverage"]=
                refreshed is {HasTranslation:true,HasWords:true,Locked:false,ManualSource:false,Lines:{ } currentLines}&&
                ReferenceEquals(used,refreshed)&&reopened is {HasWords:true,Lines:{ } disk}&&
                reopened.AutomaticMatchRevision==LyricMatchScore.AutomaticMatchRevision&&
                LyricTranslation.HasTranslationCoverage(old,oldLines,wordCandidate with{Lines=currentLines})&&
                LyricTranslation.HasTranslationCoverage(old,oldLines,wordCandidate with{Lines=disk})&&
                disk.Count(LyricMatchScore.HasWordTiming)==currentLines.Count(LyricMatchScore.HasWordTiming);
            File.WriteAllText(Path.Combine(Preferences.DataPath,"lyric-upgrade-coverage.json"),System.Text.Json.JsonSerializer.Serialize(new
            {
                OriginalLines=oldLines.Length,OriginalTranslated=oldTranslated,OriginalWords=oldLines.Count(LyricMatchScore.HasWordTiming),
                NewLines=refreshed?.Lines?.Length??0,NewTranslated=refreshed?.Lines?.Count(line=>!string.IsNullOrWhiteSpace(line.Translation))??0,
                NewWords=refreshed?.Lines?.Count(LyricMatchScore.HasWordTiming)??0,PrimarySource=refreshed?.Source
            }));

            var backfillTrack=NewTrack("qa-backfill");
            var backfillEntry=Lyrics.Observe(backfillTrack);
            if(lrclib!=null)
            {
                var input=Lyrics.Library.Replace(backfillEntry,backfillEntry with
                {
                    Source="同步歌词 · LRCLIB",Lines=lrclib.Lines,
                    AutomaticMatchRevision=LyricMatchScore.AutomaticMatchRevision
                });
                var enriched=await Lyrics.UpgradeOnlineLyrics(backfillTrack.Key,false,ct,preserveTiming:true);
                results["Existing LRCLIB recording acquired real cross-source translations without retiming"]=
                    enriched is {HasTranslation:true}&&enriched.Source==input.Source&&enriched.Lines!.Length==input.Lines!.Length&&
                    enriched.Lines.Zip(input.Lines).All(pair=>
                        (pair.First with{Translation=null,TranslationSource=null})==(pair.Second with{Translation=null,TranslationSource=null}))&&
                    enriched.Lines.Any(line=>line.TranslationSource is not (null or "LRCLIB"));
            }
            else results["Existing LRCLIB recording acquired real cross-source translations without retiming"]=false;

            var protectedTrack=NewTrack("qa-locked");
            var protectedEntry=Lyrics.Observe(protectedTrack);
            var locked=Lyrics.Library.Replace(protectedEntry,protectedEntry with{Source="同步歌词 · LRCLIB",Lines=oldLines,Locked=true});
            results["Locked recording stays unchanged"]=await Lyrics.UpgradeOnlineLyrics(protectedTrack.Key,true,ct)==null&&
                ReferenceEquals(locked,Lyrics.Library.Find(protectedTrack.Key));
        }
        catch(Exception ex){Log("lyric-match-probe",ex);results["Matching probe completed"]=false;}
        Directory.CreateDirectory(Preferences.DataPath);
        File.WriteAllText(Path.Combine(Preferences.DataPath,"lyric-match-qa.json"),
            System.Text.Json.JsonSerializer.Serialize(results));
        var success=results.Count==6&&results.Values.All(value=>value);
        Exit();Environment.Exit(success?0:1);
    }

    private void InitializeLyricLibraryPreview()
    {
        if(!FrontendBackend||string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LUMIBAR_DATA_DIR")))
            throw new InvalidOperationException("Library inspection requires isolated frontend-backend mode.");
        _timer?.Stop();_watcher?.Dispose();
        void Add(string key,string title,string artist,string album,LyricLine[]? lines,bool instrumental=false)
        {
            var entry=Lyrics.Library.Observe(key,title,artist,album,"visual-inspection",120);
            if(!entry.HasLyrics&&!entry.Instrumental&&entry.Source==null)
                Lyrics.Library.Replace(entry,entry with{Lines=lines,Instrumental=instrumental,Source=lines==null?null:"本地歌词 · 预览"});
        }
        const string ttml="""
            <tt xmlns="http://www.w3.org/ns/ttml" xmlns:m="http://www.w3.org/ns/ttml#metadata"><body><div>
            <p begin="5s" end="9s"><span begin="0s" end="2s">The city </span><span begin="2s" end="4s">leaves a light</span><span m:role="x-translation">城市留了一盏灯</span></p>
            <p begin="16s" end="20s"><span begin="0s" end="2s">Meet me </span><span begin="2s" end="4s">by the river</span><span m:role="x-translation">在河边等我</span></p>
            <p begin="23s" end="27s"><span begin="0s" end="2s">When night </span><span begin="2s" end="4s">settles in</span></p>
            </div></body></tt>
            """;
        Add("sample-1","City Lights","LumiBar Ensemble","Through the Glass",TimedLyrics.ParseTtml(ttml).ToArray());
        Add("sample-2","夜风","LumiBar Ensemble","夜间录音",Lrc.Parse("[00:04]街灯下\n[00:17]回声越过窗台").ToArray());
        Add("sample-3","Tidal Light","LumiBar Ensemble","Through the Glass",null);
        Add("sample-4","深蓝","LumiBar Ensemble","夜间录音",null,true);
        Track=new("City Lights","LumiBar Ensemble","Through the Glass","visual-inspection",false,17,120,null,
            Windows.UI.Color.FromArgb(255,104,151,205),"sample-1");
        if(Environment.GetCommandLineArgs().Contains("--inspect-lyric-source-entry"))
        {
            var selected=Lyrics.Library.Find(Track.Key)!;
            Lines=selected.Lines?.ToList()??[];
            LyricsStatus=selected.Source??"本地歌词";
            MusicWindow.RenderTrack(Track);
            OpenMusic();
        }
        else OpenLyricLibrary(true);
    }

    private void InitializeVisualPolishPreview(bool music)
    {
        if(!FrontendBackend||string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LUMIBAR_DATA_DIR")))throw new InvalidOperationException("Visual inspection requires isolated frontend-backend mode.");
        _timer?.Stop();_watcher?.Dispose();
        if(!music){
            var located=new City("武清区",39.38,117.04,"天津市","Asia/Shanghai");LocatedCity=located;Prefs.City=located;Prefs.AutoLocateCity=true;
            Prefs.Favorites=[new("奎文区",36.706,119.13,"山东省","Asia/Shanghai"),new("北京市",39.9,116.4,"北京市","Asia/Shanghai")];
            var now=DateTimeOffset.Now;
            var zone=WeatherClock.Zone(located.TimeZone);
            var localNow=WeatherClock.Local(now,zone);
            var today=localNow.Date;
            var hours=Enumerable.Range(1,24).Select(i=>new HourForecast(localNow.AddHours(i),8+3*Math.Sin(i/5d),i%4==0?61:3,20,
                FeelsLike:5+i*.12,Humidity:66+i%6,PressureHpa:1026-i*.12,DewPointC:1+i*.07,WindKmh:14+i*.2,
                WindGustKmh:20+i*.15,WindDirection:45+i*2,PrecipitationMm:i*.05,VisibilityKm:9-i*.11,
                UvIndex:Math.Max(0,4-i*.3),ForecastTime:now.AddHours(i))).ToList();
            var days=Enumerable.Range(0,10).Select(i=>
            {
                var date=today.AddDays(i);
                var code=i%3==0?61:3;
                var min=3-i*.2;
                var max=12-i*.3;
                var sunAndMoon=i<7?new WeatherAstro($"{date:yyyy-MM-dd}T07:09:00+08:00",$"{date:yyyy-MM-dd}T16:51:00+08:00",
                    $"{date:yyyy-MM-dd}T11:26:00+08:00",$"{date:yyyy-MM-dd}T20:04:00+08:00","娥眉月"):null;
                return new DayForecast(date,min,max,code,20+i*3,UvIndexMax:1.6+i*.2,WindGustMaxKmh:22+i,
                    Daytime:new(WeatherNames.Describe(code),min+3,max,66,14.1,45,20+i*3),
                    Nighttime:new(i%3==0?"阴":"晴",min,max-4,72,11.2,90,10+i*2),Astro:sunAndMoon);
            }).ToList();
            Forecast=new(8,5,3,66,14.1,45,20,hours,days,now.LocalDateTime,83,24,51,null,"界面预览",
                PressureHpa:1026,UvIndex:1.6,AqiStandard:"CN AQI",AqiCategory:"良",ObservedAt:now);
            WeatherStatus="上次更新："+DateTime.Now.ToString("HH:mm");WeatherWindow.KeepOpen=true;
            if(Environment.GetCommandLineArgs().Contains("--inspect-weather-center"))
            {
                WeatherWindow.AppWindow.IsShownInSwitchers=true;
                var handle=WinRT.Interop.WindowNative.GetWindowHandle(WeatherWindow);
                Native.SetWindowLong(handle,-20,(nint)((long)Native.GetWindowLong(handle,-20)&~0x80L));
            }
            WeatherWindow.Render();OpenWeather();
        }else{
            var paused=Environment.GetCommandLineArgs().Contains("--inspect-paused");
            Track=new("播放控件预览","LumiBar","播放、暂停与切歌","preview",!paused,36,155,File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"Assets","weather-icons-clean.png")),Windows.UI.Color.FromArgb(255,162,154,220),"visual-inspection",new(true,true,true,true),SecondaryAccent:Windows.UI.Color.FromArgb(255,189,168,214));
            var missingTimeline=Environment.GetCommandLineArgs().Contains("--inspect-missing-timeline");
            if(missingTimeline)Track=Track with{Position=0,Duration=0,TimelineVerified=false};
            LyricsStatus=missingTimeline?LyricsService.AwaitingDuration:"界面预览 · 控件不连接播放器";
            Lines=[];MusicWindow.KeepOpen=true;MusicWindow.RenderTrack(Track);OpenMusic();
            if(Environment.GetCommandLineArgs().Contains("--inspect-timed-lyrics"))
            {
                const string demo="""
                    <tt xmlns="http://www.w3.org/ns/ttml"><body><div>
                      <p begin="5s" end="8s"><span begin="5s" end="6s">夜色</span><span begin="6s" end="7s">落进</span><span begin="7s" end="8s">窗里</span></p>
                      <p begin="14s" end="17s"><span begin="14s" end="15s">街灯</span><span begin="15s" end="16s">慢慢</span><span begin="16s" end="17s">亮起来</span></p>
                      <p begin="18s" end="21s"><span begin="18s" end="19s">And </span><span begin="19s" end="20s">the city </span><span begin="20s" end="21s">sleeps</span></p>
                    </div></body></tt>
                    """;
                var sweep=Environment.GetCommandLineArgs().Contains("--inspect-karaoke-sweep");
                var start=Environment.GetCommandLineArgs().Contains("--inspect-interlude")?10d:
                    Environment.GetCommandLineArgs().Contains("--inspect-current-word")?6.5:2;
                Track=Track with{Position=start,Playing=sweep,PlaybackRate=sweep?.18:1,
                    PositionStamp=sweep?System.Diagnostics.Stopwatch.GetTimestamp():0};
                Lines=TimedLyrics.ParseTtml(demo);LyricsStatus="界面预览 · 本地 TTML";MusicWindow.RenderLyrics();
                if(sweep)
                {
                    var frame=MusicWindow.DispatcherQueue.CreateTimer();
                    frame.Interval=TimeSpan.FromMilliseconds(16);
                    frame.Tick+=(_,_)=>
                    {
                        if(!MusicWindow.IsOpen){frame.Stop();return;}
                        if(Track!.LivePosition>=8)Track=Track with{Position=5,PositionStamp=System.Diagnostics.Stopwatch.GetTimestamp()};
                        MusicWindow.UpdatePosition();
                    };
                    frame.Start();
                }
            }
            if(Environment.GetCommandLineArgs().Contains("--inspect-adjacent-translations"))
            {
                Track=Track with{Position=20.5,Playing=false,PositionStamp=0};
                Lines=
                [
                    new LyricLine(8,"Beyond the distant hill",Translation:"越过远处的山丘"),
                    new LyricLine(14,"The river carries every lantern",Translation:"河水托起每一盏灯"),
                    new LyricLine(20,"Here comes the quiet morning",Translation:"静谧的清晨来了"),
                    new LyricLine(26,"There is a place where the wind turns, where letters wait for a name to find them",
                        Translation:"有一处风回转的地方，信笺在那里等着它的名字"),
                    new LyricLine(33,"Leave the window open",Translation:"让窗户继续开着"),
                    new LyricLine(40,"Until the sky changes",Translation:"直到天色变换")
                ];
                LyricsStatus="界面预览 · 相邻译文";MusicWindow.RenderLyrics();
                if(Environment.GetCommandLineArgs().Contains("--inspect-flyout-spectrum"))
                {
                    MusicWindow.AppWindow.IsShownInSwitchers=true;
                    var handle=WinRT.Interop.WindowNative.GetWindowHandle(MusicWindow);
                    Native.SetWindowLong(handle,-20,(nint)((long)Native.GetWindowLong(handle,-20)&~0x80L));
                    Track=Track with{Playing=true};
                    var levels=new[]{.9f,.82f,.76f,.67f,.6f,.49f,.4f,.56f,.52f,.44f,.37f,.31f,.26f,.21f,.18f,.12f};
                    MusicWindow.UpdateSpectrum(Enumerable.Range(0,SpectrumMotion.Count).Select(i=>levels[i%levels.Length]).ToArray());
                }
            }
            // This static preview never forwards transport input to real audio.
            MusicWindow.Body.IsHitTestVisible=false;var seen=new HashSet<DependencyObject>();
            void DisableFocus(DependencyObject node){if(!seen.Add(node))return;if(node is Control control)control.IsTabStop=false;if(node is Panel panel)foreach(var child in panel.Children)DisableFocus(child);if(node is Border border&&border.Child!=null)DisableFocus(border.Child);if(node is ContentControl content&&content.Content is DependencyObject childContent)DisableFocus(childContent);for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)DisableFocus(VisualTreeHelper.GetChild(node,i));}
            DisableFocus(MusicWindow.Body);
            if(Environment.GetCommandLineArgs().Contains("--inspect-capsule-polish")){
                MusicCapsule.SetLite(false);MusicCapsule.Refresh();MusicCapsule.SetExtent(238,1);
                MusicCapsule.AppWindow.IsShownInSwitchers=true;
                var handle=WinRT.Interop.WindowNative.GetWindowHandle(MusicCapsule);Native.SetWindowLong(handle,-20,(nint)((long)Native.GetWindowLong(handle,-20)&~0x80L));
                Native.Place(MusicCapsule,300,300,258,54);MusicCapsule.KeepOpen=true;MusicCapsule.ShowSurface(false,false);MusicCapsule.SetPresent(true);
                // This fixture must never forward transport commands either.
                void DisableTransport(DependencyObject node){if(node is Button b){var name=Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b);if(name is "上一首" or "播放 / 暂停" or "下一首")b.IsEnabled=false;}for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)DisableTransport(VisualTreeHelper.GetChild(node,i));}
                DisableTransport(MusicCapsule.Body);
            }
        }
    }
}
