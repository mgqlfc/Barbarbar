using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace LumiBar;

public partial class App
{
    private sealed record InspectionText(string Tag,string Text,double FontSize,ushort Weight,string? Ink,
        double GlyphWidth,double ViewportWidth,double? Left,double? Top,double HighlightedWidth,string? SungInk,
        bool AutoScroll,double Progress,double Follow);

    private async Task InspectCapsuleLyrics()
    {
        if(!FrontendBackend||string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LUMIBAR_DATA_DIR")))
            throw new InvalidOperationException("Capsule lyric inspection requires isolated frontend-backend mode.");

        const string title="City Lights";
        const string artist="LumiBar Ensemble, Skylight Quartet and The Silver Lake Orchestra";
        const string translationFirst="灯光映照在夜色中静静的海面上";
        const string translationSecond="远处城市灯火星星点点渐渐朦胧";
        const string translation=translationFirst+translationSecond;
        const string interludeOriginal="Letters from the window drift across the rooftops and disappear into the evening";
        const string following="The stars stay above the oldest bridge while we wait for the tide to bring us home";
        var firstWords=new LyricWord[]
        {
            new(7,9,"街灯慢慢亮起来，"),
            new(9,11,"河面倒映着灯火，"),
            new(11,13,"城市听见我们的回声")
        };
        var firstText=string.Concat(firstWords.Select(word=>word.Text));
        var lines=new List<LyricLine>
        {
            new(0,$"{title} - {artist}"),
            new(.5,$"歌名：{title}"),
            new(1.2,"作曲：LumiBar Ensemble"),
            new(3.5,"Composed by: The Silver Lake Orchestra"),
            new(7,firstText,firstWords,13,translation),
            new(23,interludeOriginal,VocalEnd:27),
            new(31,following,Translation:"星光守在最古老的桥上")
        };
        var result=new List<object>();
        var passed=true;
        void Record(string name,bool ok,object snapshot){passed&=ok;result.Add(new{name,pass=ok,snapshot});}

        try
        {
            Prefs.Theme="Dark";
            Prefs.Animations=true;
            Prefs.CompactLyrics=true;
            Prefs.Spectrum=true;
            ApplyTheme(true);
            var cover=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"Assets","weather-icons-clean.png"));
            var track=new Track(title,artist,"Through the Glass","capsule-inspection",true,2,48,cover,
                Color.FromArgb(255,211,94,120),"capsule-inspection",SecondaryAccent:Color.FromArgb(255,62,177,211),Kind:PlaybackKind.Music);
            Lines=lines;
            Track=track;
            MusicCapsule.KeepOpen=true;
            var hold=Environment.GetCommandLineArgs().Contains("--hold-capsule-lyrics");
            MusicCapsule.Body.IsHitTestVisible=hold;
            var handle=WinRT.Interop.WindowNative.GetWindowHandle(MusicCapsule);
            if(hold)
            {
                MusicCapsule.Title=$"{Brand.Name} · 胶囊歌词验收";
                MusicCapsule.AppWindow.IsShownInSwitchers=true;
                Native.SetWindowLong(handle,-20,(nint)((long)Native.GetWindowLong(handle,-20)&~0x80L));
            }
            var scale=Math.Max(1,Native.GetDpiForWindow(handle)/96d);
            void SetWidth(bool compact,double fullWidth=238)
            {
                var width=compact?48:fullWidth;
                MusicCapsule.SetExtent(width,scale);
                Native.Place(MusicCapsule,280,220,(int)Math.Round((width+CapsuleGeometry.Gutter*2)*scale),
                    (int)Math.Round(CapsuleGeometry.OuterHeight*scale));
            }
            SetWidth(false);
            MusicCapsule.SetLite(false);
            MusicCapsule.ShowSurface(false,false);
            MusicCapsule.SetPresent(true);
            var spectrum=VisibleTree(MusicCapsule.Body).OfType<SpectrumBackdrop>().Single();
            var peaks=Enumerable.Range(0,SpectrumMotion.Count).Select(i=>i%3==0?1f:.65f).ToArray();
            double SpectrumOpacity()=>ElementCompositionPreview.GetElementVisual(spectrum).Opacity;
            void PlaySpectrum()=>spectrum.Update(peaks,Track?.Playing==true,1,
                Prefs.Theme=="Dark"?Color.FromArgb(255,240,221,236):track.Accent);

            if(hold)
            {
                // Isolated clickable capsule for the ordinary preview flow. Keep a deterministic player clock
                // with enough time in intro, singing, and interlude to observe each transition on the desktop.
                MusicWindow.KeepOpen=true;
                MusicWindow.RenderTrack(track);
                MusicCapsule.Refresh();
                var clock=System.Diagnostics.Stopwatch.StartNew();
                while(clock.Elapsed.TotalSeconds<95)
                {
                    var position=clock.Elapsed.TotalSeconds%36;
                    Track=track with{Position=position};
                    MusicCapsule.UpdateLyrics();
                    if(MusicWindow.IsOpen)MusicWindow.UpdatePosition();
                    PlaySpectrum();
                    await Task.Delay(33);
                }
                return;
            }

            async Task<(InspectionText[] Text,bool Dots,double? DotsLeft,double DotFill)> View(string name,double time,bool playing=true,
                bool lite=false,bool enabled=true)
            {
                Track=track with{Position=time,Playing=playing};
                Prefs.CompactLyrics=enabled;
                MusicCapsule.SetLite(lite);
                SetWidth(lite);
                MusicCapsule.Refresh();
                MusicCapsule.UpdateLyrics();
                PlaySpectrum();
                await Task.Delay(230);
                MusicCapsule.UpdateLyrics();
                await Task.Delay(60);
                return Snapshot(name);
            }

            (InspectionText[] Text,bool Dots,double? DotsLeft,double DotFill) Snapshot(string name)
            {
                var elements=VisibleTree(MusicCapsule.Body).ToArray();
                var snapshot=elements.OfType<TextBlock>().Where(text=>text.Tag is string tag&&
                        tag.StartsWith("capsule-",StringComparison.Ordinal)&&!string.IsNullOrWhiteSpace(text.Text))
                    .Select(text=>
                    {
                        var viewport=FindMarquee(text);
                        var overlays=viewport==null?Array.Empty<TextBlock>():VisibleTree(viewport).OfType<TextBlock>()
                            .Where(copy=>copy!=text&&copy.Text==text.Text&&copy.Opacity>0&&copy.Clip is RectangleGeometry)
                            .ToArray();
                        var highlighted=overlays.Sum(copy=>((RectangleGeometry)copy.Clip).Rect.Width);
                        var sungInk=(overlays.FirstOrDefault()?.Foreground as SolidColorBrush)?.Color.ToString();
                        var (running,progress,follow)=ReadMarqueeTravel(viewport);
                        return new InspectionText((string)text.Tag,text.Text,text.FontSize,text.FontWeight.Weight,
                            text.Foreground is SolidColorBrush ink?ink.Color.ToString():null,text.ActualWidth,viewport?.ActualWidth??0,
                            viewport?.TransformToVisual(MusicCapsule.Body).TransformPoint(new(0,0)).X,
                            viewport?.TransformToVisual(MusicCapsule.Body).TransformPoint(new(0,0)).Y,highlighted,sungInk,
                            running,progress,follow);
                    }).ToArray();
                var dots=elements.OfType<LyricCountdownView>().FirstOrDefault(d=>Equals(d.Tag,"capsule-countdown")&&d.Opacity>0);
                var fill=dots==null?0:dots.Children.OfType<Grid>().Select(cell=>(Microsoft.UI.Xaml.Shapes.Ellipse)cell.Children[1])
                    .Sum(dot=>dot.Clip is RectangleGeometry clip?clip.Rect.Width:0);
                Trace("capsule-lyric-probe",$"{name}: visible labels={snapshot.Length}; countdown={dots!=null}");
                return (snapshot,dots!=null,dots?.TransformToVisual(MusicCapsule.Body).TransformPoint(new(0,0)).X,fill);
            }

            async Task<(InspectionText[] Text,bool Dots,double? DotsLeft,double DotFill)> WaitInCountdown(
                string name,double start,double end)
            {
                // Advance through multiple frames past the original 1.8 s automatic scroll delay.
                for(var step=1;step<=12;step++)
                {
                    Track=track with{Position=start+(end-start)*step/12};
                    MusicCapsule.UpdateLyrics();
                    await Task.Delay(205);
                }
                return Snapshot(name);
            }

            static bool FrozenRows(InspectionText[] rows)=>rows.Count(row=>
                (row.Tag is "capsule-original" or "capsule-secondary")&&
                !row.AutoScroll&&Math.Abs(row.Progress)<.001&&Math.Abs(row.Follow)<.001)==2;
            static bool PagesFit(InspectionText[] rows)=>FrozenRows(rows)&&rows
                .Where(row=>row.Tag is "capsule-original" or "capsule-secondary")
                .All(row=>row.GlyphWidth<=row.ViewportWidth+.5);
            static string[] LyricTexts(InspectionText[] rows)=>rows.Where(row=>row.Tag is "capsule-original" or "capsule-secondary")
                .Select(row=>row.Text).ToArray();

            static bool Has(InspectionText[] texts,string tag,string value)=>
                texts.Any(item=>item.Tag=="capsule-"+tag&&item.Text==value);
            static InspectionText Row(InspectionText[] texts,string tag)=>texts.Single(item=>item.Tag=="capsule-"+tag);
            static bool Begins(InspectionText[] texts,string tag,string value)=>
                texts.Any(item=>item.Tag=="capsule-"+tag&&value.StartsWith(item.Text,StringComparison.Ordinal));
            static string? Ink(InspectionText[] texts,string tag)=>texts.FirstOrDefault(t=>t.Tag=="capsule-"+tag)?.Ink;
            static double Sweep(InspectionText[] texts)=>texts.FirstOrDefault(t=>t.Tag=="capsule-original")?.HighlightedWidth??0;
            Lines=[];
            LyricsMatching=true;
            var waitingForLyrics=await View("prelude while the lyric file loads",2);
            LyricsMatching=false;
            Lines=lines;
            var intro=await View("intro with title, artist, and credits in the lyric file",2);
            var introLater=await WaitInCountdown("late intro",2,6.95);
            static double TitleSweep(InspectionText[] rows)=>rows.FirstOrDefault(t=>t.Tag=="capsule-title")?.HighlightedWidth??0;
            Record("loading lyrics keeps the original metadata rows in place during the intro",
                IsMetadata(waitingForLyrics.Text)&&IsMetadata(intro.Text)&&!intro.Dots&&
                TitleSweep(waitingForLyrics.Text)==0&&TitleSweep(intro.Text)>0&&
                Row(waitingForLyrics.Text,"title").Top==Row(intro.Text,"title").Top&&
                Row(waitingForLyrics.Text,"artist").Left==Row(intro.Text,"artist").Left,
                new{waitingForLyrics,intro});
            Record("composer and song headers never replace the title and only its karaoke color advances",
                IsMetadata(introLater.Text)&&!introLater.Dots&&TitleSweep(introLater.Text)>TitleSweep(intro.Text)&&
                TitleSweep(introLater.Text)>=Row(introLater.Text,"title").GlyphWidth*.95&&
                Ink(intro.Text,"title")!=Row(intro.Text,"title").SungInk&&
                Row(intro.Text,"artist").HighlightedWidth==0&&Row(introLater.Text,"artist").HighlightedWidth==0,
                new{intro,introLater});

            var firstVocal=await View("exact first sung word start",7);
            Record("the first actual lyric replaces the nearly complete title at its timestamp",
                !firstVocal.Dots&&Begins(firstVocal.Text,"original",firstText)&&
                Begins(firstVocal.Text,"secondary",translation)&&!Has(firstVocal.Text,"title",title),firstVocal);
            var rewind=await View("rewind into intro",2.5);
            var pauseIntro=await View("paused during intro",2.5,playing:false);
            var liteIntro=await View("Lite during intro",2.5,lite:true);
            Record("seeking backwards restores the sweep and pause or Lite clears it",
                IsMetadata(rewind.Text)&&!rewind.Dots&&TitleSweep(rewind.Text)>0&&
                IsMetadata(pauseIntro.Text)&&TitleSweep(pauseIntro.Text)==0&&!pauseIntro.Dots&&
                !liteIntro.Dots&&liteIntro.Text.Length==0,new{rewind,pauseIntro,liteIntro});

            var originalTrack=track;
            const string longTitle="A very long opening title with 灯光穿过夜色 and several more words at the other end";
            track=track with{Title=longTitle};
            Lines=[];
            LyricsMatching=true;
            var unpaintedTitle=await View("overflowing title before lyrics are found",.6);
            await Task.Delay(2250);
            LyricsMatching=false;
            Lines=lines.Skip(4).ToList();
            MusicCapsule.UpdateLyrics();
            await Task.Delay(40);
            var paintedTitle=Snapshot("late lyrics take over an already moving title without a blank or reset");
            Record("late-arriving lyrics keep the moving title visible and ease into karaoke",
                Has(unpaintedTitle.Text,"title",longTitle)&&Has(paintedTitle.Text,"title",longTitle)&&
                TitleSweep(paintedTitle.Text)>0&&!paintedTitle.Dots&&
                (!Prefs.Animations||!Ui.SystemAnimationsEnabled||
                    Row(unpaintedTitle.Text,"title").AutoScroll&&Row(paintedTitle.Text,"title").Follow>.05),
                new{unpaintedTitle,paintedTitle});
            var longTitleStart=await View("long intro title as the sweep starts",.6);
            var longTitleEnd=await WaitInCountdown("long intro title follows the color fill",.6,6.5);
            var earlyTitle=Row(longTitleStart.Text,"title");
            var lateTitle=Row(longTitleEnd.Text,"title");
            Record("an overflowing title is continuous and follows the sung color toward the end",
                !longTitleStart.Dots&&!longTitleEnd.Dots&&earlyTitle.Text==longTitle&&lateTitle.Text==longTitle&&
                lateTitle.GlyphWidth>lateTitle.ViewportWidth&&TitleSweep(longTitleEnd.Text)>TitleSweep(longTitleStart.Text)&&
                (!Prefs.Animations||!Ui.SystemAnimationsEnabled||lateTitle.Follow>earlyTitle.Follow+5),
                new{longTitleStart,longTitleEnd});
            track=originalTrack;
            Lines=
            [
                new(0,"作曲：测试"),
                new(2,"Now we sing",[new(2,4,"Now we sing")]),
                new(6,"Next")
            ];
            var shortIntro=await View("two second intro",1);
            var shortFirstVocal=await View("two second intro at the first word",2);
            Record("a two second prelude keeps the regular title before switching directly to the first vocal",
                IsMetadata(shortIntro.Text)&&TitleSweep(shortIntro.Text)==0&&!shortIntro.Dots&&
                Has(shortFirstVocal.Text,"original","Now we sing")&&!shortFirstVocal.Dots,
                new{shortIntro,shortFirstVocal});
            Lines=lines;

            var singing=await View("singing",7.8);
            Record("the two rows use the music capsule typography and separate cover colors",
                !singing.Dots&&Row(singing.Text,"original") is {FontSize:13,Weight:600}&&
                Row(singing.Text,"secondary") is {FontSize:10,Weight:400}&&
                Ink(singing.Text,"original") is {} darkInk&&Ink(singing.Text,"secondary") is {} darkTranslation&&darkInk!=darkTranslation,singing);
            var lyricSpectrum=SpectrumOpacity();
            var peakBars=ElementCompositionPreview.GetElementChildVisual(spectrum) is ShapeVisual bars&&
                bars.Shapes.OfType<CompositionSpriteShape>().Any(bar=>
                    bar.Geometry is CompositionRoundedRectangleGeometry shape&&shape.Size.Y>0);
            Record("dark spectrum and waiting text gently recede while translated ink stays separate",
                spectrum.Visibility==Visibility.Visible&&peakBars&&lyricSpectrum is >.27 and <.29&&
                Ink(singing.Text,"original")=="#FFEDBBC6"&&Ink(singing.Text,"secondary")=="#FFD6EFF6",
                new{lyricSpectrum,peakBars,singing.Text});
            // Read the actual WinUI bar geometry during a silent, synthetic beat.
            var visualBars=(ShapeVisual)ElementCompositionPreview.GetElementChildVisual(spectrum);
            var shapes=visualBars.Shapes.OfType<CompositionSpriteShape>()
                .Select(s=>(CompositionRoundedRectangleGeometry)s.Geometry).ToArray();
            float[] Heights()=>shapes.Select(s=>s.Size.Y/visualBars.Size.Y).ToArray();
            var hit=Enumerable.Repeat(1f,SpectrumMotion.Count).ToArray();
            spectrum.Update(hit,true,1,track.Accent);
            var attack=Heights();
            var decayFrames=new List<(long At,float[] Heights)>();
            var releaseClock=System.Diagnostics.Stopwatch.StartNew();
            while(releaseClock.ElapsedMilliseconds<220)
            {
                await Task.Delay(15);
                spectrum.Update([],true,1,track.Accent);
                decayFrames.Add((releaseClock.ElapsedMilliseconds,Heights()));
            }
            var isolated=new float[SpectrumMotion.Count];isolated[17]=1;
            spectrum.Update(isolated,true,1,track.Accent);
            var again=Heights();
            var widest=decayFrames.Max(f=>f.Heights.Max()-f.Heights.Min());
            Record("All 40 composition bars rise immediately, fall independently and accept a new peak on the next update",
                attack.Length==40&&attack.All(v=>Math.Abs(v-1f)<.001f)&&decayFrames.Count>=4&&widest>.05f&&
                again[17]>.999f&&again[16]<.55f&&again[18]<.55f&&
                decayFrames.Zip(decayFrames.Skip(1)).All(f=>f.First.Heights.Zip(f.Second.Heights).All(p=>p.First>=p.Second)),
                new{attack,widest,frames=decayFrames.Select(f=>new{f.At,first=f.Heights[0],second=f.Heights[1],min=f.Heights.Min(),max=f.Heights.Max()}),again});
            PlaySpectrum();
            var laterInWord=await View("later in the same word",8.5);
            Record("the native highlight advances continuously within the same word",
                Sweep(intro.Text)==0&&Sweep(singing.Text)>0&&Sweep(laterInWord.Text)>Sweep(singing.Text)+1,
                new{start=Sweep(intro.Text),early=Sweep(singing.Text),late=Sweep(laterInWord.Text)});
            var lateSinging=await View("late in the overflowing sung line",12.65);
            Record("word timing moves to a natural original segment after the intro",
                !lateSinging.Dots&&lateSinging.Text.Any(t=>t.Tag=="capsule-original"&&t.HighlightedWidth>10&&
                    t.Text!=Row(singing.Text,"original").Text&&Math.Abs(t.Follow)<.001&&!t.AutoScroll),lateSinging);
            var nextOriginal=await View("next original clause, same translation",9.6);
            Record("an original segment switch keeps the translation in place",
                Has(nextOriginal.Text,"original",firstWords[1].Text)&&
                Has(nextOriginal.Text,"secondary",translation)&&Has(singing.Text,"secondary",translation)&&
                Math.Abs((Row(nextOriginal.Text,"secondary").Top??100)-(Row(singing.Text,"secondary").Top??-100))<.5,
                new{singing,nextOriginal});
            var translationEnd=await View("last translated word just before the interlude starts",12.999);
            var initialTranslation=Row(singing.Text,"secondary");
            var lateTranslation=Row(lateSinging.Text,"secondary");
            var endTranslation=Row(translationEnd.Text,"secondary");
            Record("a long one-to-one translation stays in place vertically and reaches its right edge at the final word",
                initialTranslation.Text==translation&&lateTranslation.Text==translation&&endTranslation.Text==translation&&
                lateTranslation.GlyphWidth>lateTranslation.ViewportWidth&&
                Math.Abs((lateTranslation.Top??100)-(initialTranslation.Top??-100))<.5&&
                !lateTranslation.AutoScroll&&
                (!Prefs.Animations||!Ui.SystemAnimationsEnabled||initialTranslation.Progress<.2&&
                    lateTranslation.Progress is >.90 and <.99&&endTranslation.Progress>=.999),
                new{initialTranslation,lateTranslation,endTranslation});
            Record("dark mode sung overlay is brighter than the previous cover blend",
                SungBrightness(singing.Text) is {} darkSung&&darkSung>Luma(245,220,225)+8,singing);

            int HdrRows()=>VisibleTree(MusicCapsule.Body).OfType<MarqueeTitle>().Count(row=>row.HdrVisible);
            Prefs.HdrLyricHighlights=true;
            var liveWhite=MusicCapsule.LyricDisplay.White(MusicCapsule);
            var actual=await View("actual monitor HDR detection",8.25);
            Record("Actual display selects HDR or preserves normal karaoke",Sweep(actual.Text)>0&&HdrRows()==(liveWhite>0?1:0),
                new{liveWhite,rows=HdrRows(),sweep=Sweep(actual.Text)});
            // Check the actual GPU surface format on SDR test hosts as well.
            using(var sample=new Microsoft.Graphics.Canvas.CanvasRenderTarget(
                Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice(),4,4,96,
                Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float,
                Microsoft.Graphics.Canvas.CanvasAlphaMode.Premultiplied))
            {
                foreach(var (level,expected) in new[]{(LyricHdrPolicy.High,4f),(LyricHdrPolicy.Low,3.25f)})
                {
                    var white=LyricHdrPolicy.White(true,true,false,true,200,1000,level);
                    using(var draw=sample.CreateDrawingSession())draw.Clear(LyricHdrPolicy.Ink(255,255,255,white));
                    var linear=(float)BitConverter.ToHalf(sample.GetPixelBytes(),0);
                    Record("FP16 surface retains the selected HDR level · "+level,Math.Abs(linear-expected)<.01f,new{linear});
                }
            }
            MusicCapsule.LyricDisplay.InspectionLimits=(200,1000);
            float CapsulePeak()=>VisibleTree(MusicCapsule.Body).OfType<MarqueeTitle>().Select(row=>row.InspectionHdrPeak).DefaultIfEmpty(0).Max();
            int Notes()=>VisibleTree(MusicCapsule.Body).OfType<TextBlock>().Count(t=>t.Text=="♪");
            var hdrIntro=await View("intro title with ordinary notes",3);
            Record("HDR intro illuminates only the title between two static notes",
                TitleSweep(hdrIntro.Text)>0&&Notes()==2&&HdrRows()==1&&Row(hdrIntro.Text,"artist").HighlightedWidth==0,
                new{notes=Notes(),rows=HdrRows(),hdrIntro});
            Lines=[];
            var songStart=await View("instrumental at quarter",12);
            var songEnd=await View("instrumental at three quarters",36);
            var songRewind=await View("rewind an instrumental",6);
            Record("Missing lyrics use track time, following seeks without moving notes or artist",HdrRows()==1&&Notes()==2&&
                TitleSweep(songStart.Text)>0&&TitleSweep(songEnd.Text)>TitleSweep(songStart.Text)*2&&
                TitleSweep(songRewind.Text)<TitleSweep(songStart.Text)&&Row(songEnd.Text,"artist").HighlightedWidth==0,
                new{songStart,songEnd,songRewind});
            using(var lookup=new CancellationTokenSource())
            {
                _lyricsCts=lookup;
                var waitingLocal=await View("reading local instrumental lyrics",12);
                _lyricsCts=null;
                Record("Local lookup also holds off on the sweep",TitleSweep(waitingLocal.Text)==0&&Notes()==0&&HdrRows()==0,waitingLocal);
            }
            var missingPause=await View("pause an instrumental",12,playing:false);
            Record("Pausing clears title progress, HDR and notes",HdrRows()==0&&Notes()==0&&TitleSweep(missingPause.Text)==0,missingPause);
            track=track with{TimelineVerified=false};
            var unverified=await View("unverified song clock",17);
            Record("Unverified playback leaves metadata untouched",TitleSweep(unverified.Text)==0&&HdrRows()==0&&Notes()==0,unverified);
            track=track with{TimelineVerified=true};
            Prefs.KaraokeHighlight=false;
            var noTitle=await View("title sweep off",12);
            Record("Master switch suppresses song-title progress",Notes()==0&&HdrRows()==0&&TitleSweep(noTitle.Text)==0,noTitle);
            Prefs.KaraokeHighlight=true;
            Lines=lines;
            var timedHdr=await View("simulated HDR word",8.3);
            Record("Simulated HDR uses one word mask and leaves the translation in SDR",HdrRows()==1&&Sweep(timedHdr.Text)>0,
                new{rows=HdrRows(),sweep=Sweep(timedHdr.Text)});
            var highPeak=CapsulePeak();
            Prefs.HdrLyricBrightness=LyricHdrPolicy.Low;
            await View("same lyric in low HDR",8.3);
            var lowPeak=CapsulePeak();
            Record("Capsule word levels change on the same line with the translation untouched",HdrRows()==1&&
                Math.Abs(highPeak-4)<.01&&Math.Abs(lowPeak-3.25)<.01,new{highPeak,lowPeak});
            var lineHdr=await View("simulated HDR line",31.4);
            Record("Simulated HDR highlights the active LRC line alone",HdrRows()==1&&Sweep(lineHdr.Text)==0,
                new{rows=HdrRows(),sweep=Sweep(lineHdr.Text)});
            var lowLinePeak=CapsulePeak();
            Prefs.HdrLyricBrightness=LyricHdrPolicy.High;
            await View("same whole LRC line in high HDR",31.4);
            Record("Whole LRC lines follow both HDR levels",HdrRows()==1&&Math.Abs(lowLinePeak-3.25)<.01&&Math.Abs(CapsulePeak()-4)<.01,
                new{lowLinePeak,highLinePeak=CapsulePeak()});
            Prefs.KaraokeHighlight=false;
            var off=await View("karaoke off with HDR preference retained",8.3);
            Record("Karaoke off clears both HDR and word clips",HdrRows()==0&&Sweep(off.Text)==0&&LyricTexts(off.Text).Length==2,off);
            Prefs.KaraokeHighlight=true;
            var interlude=await View("interlude",18);
            var activeDots=VisibleTree(MusicCapsule.Body).OfType<LyricCountdownView>().Single(d=>d.Opacity>0);
            var maskWidth=activeDots.FilledDots().Children.OfType<Microsoft.UI.Xaml.Shapes.Ellipse>().Sum(e=>e.Clip.Rect.Width);
            Record("HDR interlude lights the filled portions of three dots, leaving previews alone",
                HdrRows()==0&&activeDots.HdrVisible&&maskWidth>0&&maskWidth<15&&Math.Abs(maskWidth-interlude.DotFill)<.01,
                new{rows=HdrRows(),activeDots.HdrVisible,maskWidth,interlude.DotFill});
            MusicCapsule.LyricDisplay.InspectionLimits=null;
            Prefs.HdrLyricHighlights=false;
            Record("interlude shows the next lyric and following line with three dots",
                interlude.Dots&&Begins(interlude.Text,"original",interludeOriginal)&&
                interludeOriginal.StartsWith(string.Join(" ",LyricTexts(interlude.Text)),StringComparison.Ordinal),interlude);
            var interludeLater=await WaitInCountdown("late interlude",18,21.6);
            Record("both overflowing lyrics stay at the start in the interlude while the dots advance",
                interludeLater.Dots&&interlude.DotsLeft==interludeLater.DotsLeft&&interludeLater.DotFill>interlude.DotFill&&
                FrozenRows(interlude.Text)&&FrozenRows(interludeLater.Text)&&
                LyricTexts(interlude.Text).SequenceEqual(LyricTexts(interludeLater.Text)),
                new{interlude,interludeLater});
            (Color Track,Color Fill)[] ReadCapsuleDotColors()
            {
                var countdown=VisibleTree(MusicCapsule.Body).OfType<LyricCountdownView>()
                    .FirstOrDefault(d=>Equals(d.Tag,"capsule-countdown")&&d.Opacity>0);
                return countdown==null?[]:countdown.Children.OfType<Grid>()
                    .Select(g=>(
                        ((g.Children[0] as Microsoft.UI.Xaml.Shapes.Ellipse)?.Fill as SolidColorBrush)?.Color??default,
                        ((g.Children[1] as Microsoft.UI.Xaml.Shapes.Ellipse)?.Fill as SolidColorBrush)?.Color??default))
                    .ToArray();
            }
            var darkRedDots=ReadCapsuleDotColors();
            var lyricContent=VisibleTree(MusicCapsule.Body).OfType<CapsuleLyricContent>().Single();
            var pendingRed=(lyricContent.PendingInk as SolidColorBrush)?.Color??default;
            var sungRed=(lyricContent.SungInk as SolidColorBrush)?.Color??default;
            var darkRedDotOk=darkRedDots.Length==3&&darkRedDots.All(d=>
                d.Track==pendingRed&&d.Fill==sungRed&&d.Track!=d.Fill&&
                d.Track.A==255&&d.Fill.A==255&&
                d.Track.R>d.Track.G&&d.Track.R>d.Track.B&&d.Fill.R>d.Fill.G);
            var blueTrack=track with{Key="capsule-blue-dots",Accent=Color.FromArgb(255,45,130,235)};
            Track=blueTrack with{Position=18};
            MusicCapsule.Refresh();
            MusicCapsule.UpdateLyrics();
            await Task.Delay(120);
            var darkBlueDots=ReadCapsuleDotColors();
            var pendingDarkBlue=(lyricContent.PendingInk as SolidColorBrush)?.Color??default;
            var sungDarkBlue=(lyricContent.SungInk as SolidColorBrush)?.Color??default;
            var darkBlueDotOk=darkBlueDots.Length==3&&darkBlueDots.All(d=>
                d.Track==pendingDarkBlue&&d.Fill==sungDarkBlue&&d.Track!=d.Fill&&
                d.Track.A==255&&d.Fill.A==255&&
                d.Track.B>d.Track.R&&d.Track.B>d.Track.G&&d.Fill.B>d.Fill.R);
            Prefs.Theme="Light";
            ApplyTheme(true);
            await Task.Delay(150);
            var lightBlueDots=ReadCapsuleDotColors();
            var pendingLightBlue=(lyricContent.PendingInk as SolidColorBrush)?.Color??default;
            var sungLightBlue=(lyricContent.SungInk as SolidColorBrush)?.Color??default;
            var lightBlueDotOk=lightBlueDots.Length==3&&lightBlueDots.All(d=>
                d.Track==pendingLightBlue&&d.Fill==sungLightBlue&&d.Track!=d.Fill&&
                d.Track.A==255&&d.Fill.A==255&&
                d.Track.B>d.Track.R&&d.Track.B>d.Track.G&&d.Fill.B>d.Fill.R);
            Prefs.Theme="Dark";
            ApplyTheme(true);
            Track=track;
            MusicCapsule.Refresh();
            MusicCapsule.UpdateLyrics();
            await Task.Delay(120);
            Record("capsule interlude unplayed and played dots tint with cover accent in dark and light themes",
                darkRedDotOk&&darkBlueDotOk&&lightBlueDotOk,
                new
                {
                    darkRedDots=darkRedDots.Select(d=>new{Track=d.Track.ToString(),Fill=d.Fill.ToString()}).ToArray(),
                    darkBlueDots=darkBlueDots.Select(d=>new{Track=d.Track.ToString(),Fill=d.Fill.ToString()}).ToArray(),
                    lightBlueDots=lightBlueDots.Select(d=>new{Track=d.Track.ToString(),Fill=d.Fill.ToString()}).ToArray()
                });
            var next=await View("following",23.5);
            Record("the following row uses the waiting lyric color",
                !next.Dots&&Begins(next.Text,"original",interludeOriginal)&&
                Ink(next.Text,"secondary") is {} waitingInk&&waitingInk==Ink(singing.Text,"original"),next);
            Lines=
            [
                new(4,"First sung line",Words:[new(4,7,"First sung line")],VocalEnd:7,Translation:translation,TranslationSource:"fixture"),
                new(7,"Second sung line",Words:[new(7,12,"Second sung line")],VocalEnd:12,Translation:translation,TranslationSource:"fixture"),
                new(14,"Short translated line",VocalEnd:18,Translation:"短译文")
            ];
            var beforeSecond=await View("shared translation during its first original",6.8);
            TextBlock SharedTranslation()=>VisibleTree(MusicCapsule.Body).OfType<TextBlock>()
                .Single(text=>Equals(text.Tag,"capsule-secondary")&&text.Text==translation);
            var sharedRow=SharedTranslation();
            Track=track with{Position=7.2};
            MusicCapsule.UpdateLyrics();
            await Task.Delay(30);
            var sameTranslationRow=ReferenceEquals(sharedRow,SharedTranslation());
            var afterSecond=Snapshot("same translation surface while the second original appears");
            var beforeLastWord=await View("shared translation before the last word ends",11.75);
            var sharedEnd=await View("shared translation at the last word end",12);
            var shortEarly=await View("short translation early",14.25);
            var shortLate=await View("short translation late",17.75);
            Record("a shared translation keeps the same visible row and continues across both originals",
                sameTranslationRow&&Has(beforeSecond.Text,"original","First sung line")&&
                Has(afterSecond.Text,"original","Second sung line")&&Has(afterSecond.Text,"secondary",translation)&&
                (!Prefs.Animations||!Ui.SystemAnimationsEnabled||
                    Row(afterSecond.Text,"secondary").Progress>Row(beforeSecond.Text,"secondary").Progress&&
                    Row(beforeLastWord.Text,"secondary").Progress is >.94 and <.99&&
                    Row(sharedEnd.Text,"secondary").Progress>=.999),
                new{beforeSecond,afterSecond,beforeLastWord,sharedEnd,sameTranslationRow});
            Record("a translation that fits the capsule never slides",
                Has(shortEarly.Text,"secondary","短译文")&&Has(shortLate.Text,"secondary","短译文")&&
                Row(shortEarly.Text,"secondary") is {Progress:0,AutoScroll:false}&&
                Row(shortLate.Text,"secondary") is {Progress:0,AutoScroll:false},new{shortEarly,shortLate});
            Lines=lines;
            var seekBack=await View("backward seek",7.4);
            Record("seeking backward returns to the earlier translated lyric",
                !seekBack.Dots&&Begins(seekBack.Text,"original",firstText)&&Begins(seekBack.Text,"secondary",translation),seekBack);

            var paused=await View("paused",24,false);
            Record("pausing restores title and long artist name",
                !paused.Dots&&Has(paused.Text,"title",title)&&Has(paused.Text,"artist",artist)&&
                !paused.Text.Any(t=>t.Tag is "capsule-original" or "capsule-secondary"),paused);
            var pausedSpectrum=SpectrumOpacity();
            Record("dark spectrum uses the same tone when playback pauses",
                pausedSpectrum is >.27 and <.29,new{pausedSpectrum});
            Record("long lyrics fit their viewport while metadata retains its normal marquee",
                Row(singing.Text,"original").GlyphWidth<=Row(singing.Text,"original").ViewportWidth+.5&&
                paused.Text.Any(t=>t.Tag=="capsule-artist"&&t.ViewportWidth>0&&t.GlyphWidth>t.ViewportWidth),
                new{singing=singing.Text,paused=paused.Text});
            var lite=await View("lite",24,lite:true);
            Record("Lite hides lyric labels, countdown and spectrum",
                !lite.Dots&&lite.Text.Length==0&&spectrum.Visibility==Visibility.Collapsed,lite);
            var disabled=await View("disabled",8,enabled:false);
            Record("turning lyrics off restores the normal labels",
                !disabled.Dots&&Has(disabled.Text,"title",title)&&Has(disabled.Text,"artist",artist)&&!Has(disabled.Text,"original",firstText),disabled);
            var resumed=await View("resumed",8.5);
            Record("resuming in the full capsule restores the current lyric",
                Begins(resumed.Text,"original",firstText)&&Begins(resumed.Text,"secondary",translation)&&!Has(resumed.Text,"title",title),resumed);
            MusicWindow.KeepOpen=true;
            MusicWindow.RenderTrack(Track);
            OpenMusic();
            var withDetails=await View("music detail opened",8.75);
            var detailHwnd=WinRT.Interop.WindowNative.GetWindowHandle(MusicWindow);
            Record("opening the normal music detail brings the title and artist back",
                MusicWindow.IsOpen&&Native.IsWindowVisible(detailHwnd)&&IsMetadata(withDetails.Text),withDetails);
            var more=(Button)typeof(MusicWindow).GetField("_moreButton",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(MusicWindow)!;
            var options=(MenuFlyout)more.Flyout;
            options.ShowAt(more);
            await Task.Delay(320);
            static string MenuLabel(MenuFlyoutItemBase item)=>item switch
            {
                MenuFlyoutSubItem sub=>sub.Text,ToggleMenuFlyoutItem toggle=>toggle.Text,
                MenuFlyoutItem command=>command.Text,_=>"|"
            };
            var labels=options.Items.Select(MenuLabel).ToArray();
            var groups=options.Items.OfType<MenuFlyoutSubItem>().ToArray();
            var openMenu=VisualTreeHelper.GetOpenPopupsForXamlRoot(more.XamlRoot)
                .Where(p=>p.IsOpen).Select(p=>p.Child).OfType<FrameworkElement>()
                .FirstOrDefault(p=>VisibleTree(p).Any(item=>ReferenceEquals(item,options.Items[0])));
            Record("music flyout groups display, lyric sources, playback and close, with ellipses on all secondary surfaces",
                openMenu!=null&&labels.SequenceEqual(new[]{"显示全部歌词","歌词同步…","|","选择歌词来源…","导入歌词…","歌词管理…","|","播放选项…","音乐设置…","|","关闭音乐浮窗"})&&
                groups.Length==2&&groups[0].Items.Select(MenuLabel).Contains("输入偏移秒数…")&&
                groups[1].Items.Select(MenuLabel).SequenceEqual(new[]{"从头播放","系统音量…"})&&
                options.Items[^1].ActualHeight>0,new{labels,openMenu?.ActualHeight});
            if(openMenu!=null)await CaptureInspectionImage(openMenu,Path.Combine(Preferences.DataPath,"music-more.png"));
            options.Hide();await Task.Delay(180);
            var withDetailSeek=await View("track position changed while detail remains visible",31.4);
            Record("the capsule stays in metadata mode when position changes behind detail",
                IsMetadata(withDetailSeek.Text),withDetailSeek);

            MusicWindow.HideSurface();
            MusicCapsule.UpdateLyrics();
            var beforeReopen=Snapshot("detail closing before reopening");
            Record("the capsule keeps metadata during the detail fade",
                !Native.IsWindowVisible(detailHwnd)||IsMetadata(beforeReopen.Text),beforeReopen);
            OpenMusic();
            await Task.Delay(300);
            var reopened=await View("detail reopened before exit fade finished",31.6);
            Record("reopening the detail cancels the old close so the capsule remains metadata",
                MusicWindow.IsOpen&&Native.IsWindowVisible(detailHwnd)&&IsMetadata(reopened.Text),reopened);

            MusicWindow.HideSurface();
            var closeBy=Environment.TickCount64+2400;
            while(Native.IsWindowVisible(detailHwnd)&&Environment.TickCount64<closeBy)await Task.Delay(35);
            var afterDetail=await View("detail closed at new position",31.8);
            Record("closing music detail restores the current lyrics",
                !Native.IsWindowVisible(detailHwnd)&&!afterDetail.Dots&&
                Begins(afterDetail.Text,"original",following)&&Has(afterDetail.Text,"secondary","星光守在最古老的桥上")&&
                !afterDetail.Text.Any(t=>t.Tag is "capsule-title" or "capsule-artist"),afterDetail);

            bool IsMetadata(InspectionText[] rows)=>Has(rows,"title",title)&&Has(rows,"artist",artist)&&
                !rows.Any(t=>t.Tag is "capsule-original" or "capsule-secondary");

            var focusRows=Enumerable.Range(0,7).Select(i=>
            {
                double start=i*6;
                var text=$"Test line {i+1}";
                return new LyricLine(start,text,[new(start,start+5,text)],start+5,Translation:i==4?null:$"测试译文 {i+1}");
            }).ToList();
            Lines=focusRows;
            Track=track with{Position=18.5};
            var userMotion=Prefs.Animations;
            Prefs.Animations=false;
            MusicWindow.RenderTrack(Track);
            OpenMusic();
            await Task.Delay(150);
            var rowField=typeof(MusicWindow).GetField("_lineViews",BindingFlags.Instance|BindingFlags.NonPublic)
                ??throw new InvalidOperationException("Music flyout lyric rows unavailable");
            double[] RowOpacities()=>((List<FrameworkElement>)rowField.GetValue(MusicWindow)!)
                .Select(row=>(double)ElementCompositionPreview.GetElementVisual(VisibleTree(row).OfType<KaraokeLyricLine>().Single()).Opacity).ToArray();
            MusicWindow.UpdatePosition();
            var darkFocus=RowOpacities();
            bool NeutralInk(double opacity,int current=3)
            {
                var rows=(List<FrameworkElement>)rowField.GetValue(MusicWindow)!;
                var block=(int i)=>VisibleTree(rows[i]).OfType<KaraokeLyricLine>().First().Children.OfType<TextBlock>().First();
                var active=(block(current).Foreground as SolidColorBrush)?.Color;
                var next=(block(current+1).Foreground as SolidColorBrush)?.Color;
                return active is {} a&&next is {} b&&a.R==b.R&&a.G==b.G&&a.B==b.B&&Math.Abs(a.A-b.A*opacity)<1;
            }
            var neutralDark=NeutralInk(.61);
            var flyoutSpectrum=VisibleTree(MusicWindow.Body).OfType<SpectrumBackdrop>().Single();
            MusicWindow.UpdateSpectrum(peaks);
            var darkSpectrumOpacity=flyoutSpectrum.Opacity;
            var testDots=new[]{new LyricCountdownView(true),new LyricCountdownView(false)};
            foreach(var dot in testDots){MusicWindow.Body.Children.Add(dot);dot.SetProgress(.5);}
            bool NeutralDots(byte expected)=>testDots.All(view=>view.Children.OfType<Grid>().Count(g=>
                g.Children[1] is Microsoft.UI.Xaml.Shapes.Ellipse {Fill:SolidColorBrush b}&&
                b.Color.R==expected&&b.Color.G==expected&&b.Color.B==expected)==3);
            await Task.Delay(80);
            var whiteDots=NeutralDots(255);
            var hdrHost=VisibleTree(MusicWindow.Root).OfType<FadingLyricsHost>().Single();
            Prefs.HdrLyricHighlights=true;
            MusicWindow.LyricDisplay.InspectionLimits=(200,1000);
            MusicWindow.UpdatePosition();await Task.Delay(100);MusicWindow.UpdatePosition();
            Record("Expanded simulated HDR follows the active karaoke row",hdrHost.HdrVisible,new{hdrHost.HdrVisible});
            var highExpanded=hdrHost.InspectionHdrPeak;
            Prefs.HdrLyricBrightness=LyricHdrPolicy.Low;MusicWindow.UpdatePosition();
            var lowExpanded=hdrHost.InspectionHdrPeak;
            MusicWindow.LyricDisplay.InspectionLimits=(200,240);
            Prefs.HdrLyricBrightness=LyricHdrPolicy.High;MusicWindow.UpdatePosition();
            var cappedExpanded=hdrHost.InspectionHdrPeak;
            Record("Expanded lyrics switch immediately and respect panel peak",Math.Abs(highExpanded-4)<.01&&Math.Abs(lowExpanded-3.25)<.01&&Math.Abs(cappedExpanded-3)<.01,
                new{highExpanded,lowExpanded,cappedExpanded});
            MusicWindow.LyricDisplay.InspectionLimits=(200,1000);
            var savedFocus=Lines;
            var savedTrack=Track;
            Lines=[new(7,"A vocal",VocalEnd:13),new(23,"Following")];
            Track=track with{Position=3};
            MusicWindow.RenderLyrics();MusicWindow.UpdatePosition();await Task.Delay(160);MusicWindow.UpdatePosition();
            Record("Expanded intro uses HDR for title and countdown",MusicWindow.TitleHdrVisible&&hdrHost.HdrVisible,
                new{MusicWindow.TitleHdrVisible,hdrHost.HdrVisible});
            Track=track with{Position=18};
            MusicWindow.UpdatePosition();await Task.Delay(160);MusicWindow.UpdatePosition();
            Record("Expanded interlude uses HDR for dots without lighting the title",!MusicWindow.TitleHdrVisible&&hdrHost.HdrVisible&&
                VisibleTree(MusicWindow.Body).OfType<LyricCountdownView>().Any(d=>d.Opacity>0&&Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(d)=="间奏倒计时"&&!testDots.Contains(d)),
                new{MusicWindow.TitleHdrVisible,hdrHost.HdrVisible});
            Lines=[];
            MusicWindow.RenderLyrics();MusicWindow.UpdatePosition();await Task.Delay(160);MusicWindow.UpdatePosition();
            Record("Expanded instrumental uses only its title HDR layer",MusicWindow.TitleHdrVisible&&!hdrHost.HdrVisible,
                new{MusicWindow.TitleHdrVisible,hdrHost.HdrVisible});
            Track=savedTrack;
            Lines=[new(0,"Opening"),new(18,"Sung line",Translation:"译文"),new(25,"Next line")];
            MusicWindow.RenderLyrics();await Task.Delay(160);MusicWindow.UpdatePosition();
            Record("Expanded simulated HDR supports a timed line without word timing",hdrHost.HdrVisible,new{hdrHost.HdrVisible});
            Prefs.KaraokeHighlight=false;
            Lines=savedFocus;
            MusicWindow.RenderLyrics();await Task.Delay(140);MusicWindow.UpdatePosition();
            Record("Expanded karaoke off restores ordinary timed lines",!hdrHost.HdrVisible&&
                !VisibleTree(MusicWindow.Root).OfType<KaraokeLyricLine>().Any(),new{hdrHost.HdrVisible});
            Prefs.KaraokeHighlight=true;
            MusicWindow.RenderLyrics();await Task.Delay(150);MusicWindow.UpdatePosition();
            Prefs.Theme="Light";
            ApplyTheme(true);
            await Task.Delay(150);
            MusicWindow.UpdatePosition();
            Record("Light appearance drops the HDR layer",!hdrHost.HdrVisible,new{hdrHost.HdrVisible});
            MusicWindow.LyricDisplay.InspectionLimits=null;
            Prefs.HdrLyricHighlights=false;
            var lightFocus=RowOpacities();
            MusicWindow.UpdateSpectrum(peaks);
            var lightSpectrumOpacity=flyoutSpectrum.Opacity;
            Record("expanded intro and interlude dots follow neutral theme ink",whiteDots&&NeutralDots(0),new{whiteDots,blackDots=NeutralDots(0)});
            foreach(var dot in testDots)MusicWindow.Body.Children.Remove(dot);
            bool Near(double a,double b)=>Math.Abs(a-b)<.004;
            Record("expanded karaoke separates the sung row from its neighbors with a gentle falloff in both themes",
                darkFocus.Length==7&&lightFocus.Length==7&&Near(darkFocus[3],1)&&Near(lightFocus[3],1)&&
                neutralDark&&NeutralInk(.54)&&Near(darkFocus[2],.61)&&Near(lightFocus[2],.54)&&
                Near(lightFocus[2],lightFocus[4])&&Near(lightFocus[1],lightFocus[5])&&
                Near(lightFocus[0],.41)&&Near(lightFocus[6],lightFocus[0])&&Near(darkFocus[0],.48),
                new{darkFocus,lightFocus,neutralDark,neutralLight=NeutralInk(.54)});
            var host=VisibleTree(MusicWindow.Root).OfType<FadingLyricsHost>().Single();
            var mask=typeof(FadingLyricsHost).GetField("_mask",BindingFlags.Instance|BindingFlags.NonPublic)
                ?.GetValue(host) as CompositionLinearGradientBrush
                ??throw new InvalidOperationException("Music flyout lyric mask unavailable");
            var fade=mask.ColorStops.Select(stop=>new{stop.Offset,stop.Color.A}).ToArray();
            Record("only the top and bottom masks soften further while the clear center keeps its strength",
                fade.Length==14&&fade[0].A==0&&fade[^1].A==0&&fade[1].A==92&&fade[^2].A==92&&
                fade[2].A==125&&fade[^3].A==125&&fade[5].A==241&&fade[8].A==241&&
                fade[6].A==255&&fade[7].A==255&&fade[1].Offset*host.ActualHeight<=7.1&&
                (1-fade[^2].Offset)*host.ActualHeight<=7.1&&
                fade.Zip(fade.Skip(1),(a,b)=>a.Offset<=b.Offset).All(ordered=>ordered),
                new{host.ActualHeight,fade});
            var layers=MusicWindow.Body.Children.ToList();
            var hasFlyoutBars=ElementCompositionPreview.GetElementChildVisual(flyoutSpectrum) is ShapeVisual flyoutBars&&
                flyoutBars.Shapes.OfType<CompositionSpriteShape>().Any(bar=>
                    bar.Geometry is CompositionRoundedRectangleGeometry shape&&shape.Size.Y>0);
            Record("the stronger light theme spectrum paints over lyrics but stays behind the playback controls",
                Near(darkSpectrumOpacity,.60)&&Near(lightSpectrumOpacity,.70)&&hasFlyoutBars&&!flyoutSpectrum.IsHitTestVisible&&
                layers.IndexOf(flyoutSpectrum)==layers.IndexOf(host)+1&&
                Canvas.GetZIndex(flyoutSpectrum)>Canvas.GetZIndex(host)&&layers.IndexOf(flyoutSpectrum)<layers.Count-1,
                new{darkSpectrumOpacity,lightSpectrumOpacity,hasFlyoutBars,flyoutSpectrum.IsHitTestVisible,
                    spectrumIndex=layers.IndexOf(flyoutSpectrum),lyricsIndex=layers.IndexOf(host),spectrumZ=Canvas.GetZIndex(flyoutSpectrum),lyricsZ=Canvas.GetZIndex(host)});
            var messagePane=layers.OfType<ScrollViewer>().Single(item=>Grid.GetRow(item)==1);
            Record("retry controls paint above the spectrum and collapse for timed lyrics",
                Canvas.GetZIndex(messagePane)>Canvas.GetZIndex(flyoutSpectrum)&&messagePane.Visibility==Visibility.Collapsed&&
                Canvas.GetZIndex(layers.Last())>Canvas.GetZIndex(flyoutSpectrum),
                new{messageZ=Canvas.GetZIndex(messagePane),footerZ=Canvas.GetZIndex(layers.Last()),messagePane.Visibility});
            Prefs.Animations=true;
            bool stable=true;
            foreach(var at in new[]{24.01,30.01})
            {
                Track=track with{Position=at};
                MusicWindow.UpdatePosition();
                int activeIndex=(int)(at/6);
                foreach(var ms in new[]{0,80,160})
                {
                    if(ms!=0)await Task.Delay(ms);
                    stable&=NeutralInk(.54,activeIndex)&&Near(RowOpacities()[activeIndex],1);
                }
            }
            Record("animated handoff keeps pending letters neutral for single and bilingual rows",stable,new{stable});
            // Exercise real Windows file contention in the isolated profile. No online lyrics or user data.
            var retryTrack=track with{Key=Guid.NewGuid().ToString("N")};
            var sampleEntry=Lyrics.Observe(retryTrack);
            var path=Path.Combine(Preferences.DataPath,"lyric-library",LyricLibraryStore.FileToken(sampleEntry.Key)+".json");
            AtomicStore.Write(LyricLibraryStore.CacheFile(Preferences.DataPath,sampleEntry.Key),"[00:01]Local test line");
            Track=retryTrack;
            using(var locked=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var local=await Lyrics.Get(retryTrack,CancellationToken.None,allowOnline:false);
                PublishLyrics(local.lines,local.status);
                await RetryLyricSave();
                Record("isolated write failure keeps the lyrics and exposes retry",
                    Lines.Count==1&&Lyrics.Pending(sampleEntry.Key)!=null&&MediaStatus==LyricSaveError&&
                    VisibleTree(MusicWindow.Body).OfType<TextBlock>().Any(t=>t.Text=="重试保存"),new{count=Lines.Count});
            }
            await RetryLyricSave();
            Record("retry persists the lyrics and clears both save warnings",Lyrics.Pending(sampleEntry.Key)==null&&
                MediaStatus==""&&Lyrics.Library.Find(sampleEntry.Key)?.HasLyrics==true&&
                !VisibleTree(MusicWindow.Body).OfType<TextBlock>().Any(t=>t.Text=="重试保存"),new{count=Lines.Count});
            MusicWindow.HideImmediately();
            Lines=lines;
            Track=track;
            Prefs.Theme="Dark";
            Prefs.Animations=userMotion;
            ApplyTheme(true);

            var normalPalette=track;
            track=track with{Accent=Color.FromArgb(255,0,0,176),SecondaryAccent=Color.FromArgb(255,176,0,0)};
            var saturated=await View("dark saturated cover",8.5);
            Record("saturated cover keeps legible waiting ink and the original translation tint",
                Ink(saturated.Text,"original")=="#FFB2B2E7"&&Ink(saturated.Text,"secondary")=="#FFEEC9C9",saturated);
            track=normalPalette;
            Prefs.Theme="Light";
            ApplyTheme(true);
            var light=await View("light",8.9);
            Record("light mode keeps separate ink and adapts it to the brighter capsule",
                Ink(light.Text,"original") is {} lightInk&&Ink(light.Text,"secondary") is {} lightTranslation&&
                lightInk!=lightTranslation&&lightTranslation=="#FF1A3748"&&
                SpectrumOpacity() is >.31 and <.33,light);
            Record("light mode sung overlay is darker for contrast without dimming the translation",
                SungBrightness(light.Text) is {} lightSung&&lightSung<Luma(55,41,56)-3,light);
            track=track with{Accent=Color.FromArgb(255,3,8,28)};
            var darkCoverOnLight=await View("dark cover on the light capsule",8.9);
            Record("a dark cover in light mode preserves a tonal step between sung and waiting words",
                InkBrightness(Ink(darkCoverOnLight.Text,"original")) is {} waitingLuma&&
                SungBrightness(darkCoverOnLight.Text) is {} sungLuma&&waitingLuma>=sungLuma+28&&waitingLuma<=95,darkCoverOnLight);
            track=normalPalette;

            // A pair must remain together during the native crossfade even when
            // the second row changes from the next original to a translation.
            Lines=
            [
                new(1,"First original"),
                new(3,"Second original"),
                new(5,"Third original",Translation:"第三句译文"),
                new(7,"Fourth original",Translation:"第四句译文")
            ];
            void Jump(double time)
            {
                Track=track with{Position=time};
                MusicCapsule.UpdateLyrics();
            }
            bool CanAnimate()=>Prefs.Animations&&Ui.SystemAnimationsEnabled;
            (string Original,string Secondary)[] Pairs()=>VisibleTree(MusicCapsule.Body)
                .Where(item=>Equals(item.Tag,"capsule-lyric-pair"))
                .Select(group=>
                {
                    var rows=VisibleTree(group).OfType<TextBlock>().ToArray();
                    return (rows.Single(row=>Equals(row.Tag,"capsule-original")).Text,
                        rows.Single(row=>Equals(row.Tag,"capsule-secondary")).Text);
                }).ToArray();
            bool ShowsBoth((string Original,string Secondary)[] rows,
                (string Original,string Secondary) outgoing,(string Original,string Secondary) incoming)=>
                rows.Contains(incoming)&&(CanAnimate()?rows.Length==2&&rows.Contains(outgoing):rows.Length==1);

            await View("before unpaired lyric change",1.4);
            Jump(3.4);
            var adjacentPairs=Pairs();
            Record("untranslated lyrics crossfade two complete adjacent lines",
                ShowsBoth(adjacentPairs,("First original","Second original"),("Second original","Third original")),adjacentPairs);

            await View("before translated lyric change",5.4);
            Jump(7.4);
            var translatedPairs=Pairs();
            Record("translated lyrics crossfade the original and its translation as a single pair",
                ShowsBoth(translatedPairs,("Third original","第三句译文"),("Fourth original","第四句译文")),translatedPairs);
            Jump(5.4);
            Jump(1.4);
            await Task.Delay(270);
            var afterScrubbing=Pairs();
            Record("rapid seeks cancel stale layer completion and keep the final lyric pair",
                afterScrubbing.SequenceEqual(new[]{("First original","Second original")}),afterScrubbing);

            Jump(3.4);
            Prefs.Animations=false;
            Jump(5.4);
            var motionDisabled=Pairs();
            Record("disabling motion finishes a pending crossfade immediately",
                motionDisabled.SequenceEqual(new[]{("Third original","第三句译文")}),motionDisabled);
            Prefs.Animations=true;

            const string firstPhrase="Drive away it's the same,";
            const string followingPhrase="drive away it's the same";
            const string longMonolingual=firstPhrase+followingPhrase;
            Lines=[new(1,longMonolingual),new(11,"Back home tomorrow")];
            var longStart=await View("long line without translation",1.2);
            var firstPage=Row(longStart.Text,"original").Text;
            var nextPage=Row(longStart.Text,"secondary").Text;
            var lyricSurface=VisibleTree(MusicCapsule.Body).OfType<CapsuleLyricContent>().Single();
            lyricSurface.SetReserved(84,false);
            Jump(1.2);
            await Task.Delay(230);
            var controlsShown=Snapshot("long line with reserved playback controls");
            lyricSurface.SetReserved(0,false);
            Jump(1.2);
            Record("showing playback controls does not recut the active phrase or the next line",
                LyricTexts(controlsShown.Text).SequenceEqual(new[]{firstPage,nextPage}),controlsShown);
            var transition=1d+10d*longMonolingual.IndexOf(nextPage,StringComparison.Ordinal)/longMonolingual.Length+.05;
            Jump(transition);
            var during=Pairs();
            var after=await View("next phrase treated as another lyric line",transition);
            var newPreview=Row(after.Text,"secondary").Text;
            Record("without a translation the next segment previews below and advances as an ordinary lyric",
                firstPage==firstPhrase&&nextPage==followingPhrase&&
                Row(after.Text,"original").Text==nextPage&&ShowsBoth(during,(firstPage,nextPage),(nextPage,newPreview)),
                new{longStart,during,after});
            var last=await View("last phrase previews next independent lyric",10.99);
            Record("the last segment previews the next lyric",
                Has(last.Text,"secondary","Back home tomorrow")&&PagesFit(last.Text),last);
            SetWidth(false,160);
            Jump(1.3);
            await Task.Delay(350);
            var narrowStart=Snapshot("first complete clause in a narrow capsule");
            Jump(8.5);
            await Task.Delay(260);
            var narrow=Snapshot("same lyric after narrowing until each phrase is too wide");
            Record("a narrow capsule retains each complete clause with its own travel time",
                LyricTexts(narrowStart.Text).SequenceEqual(new[]{firstPhrase,followingPhrase})&&
                LyricTexts(narrow.Text).SequenceEqual(new[]{followingPhrase,"Back home tomorrow"})&&
                Row(narrow.Text,"original").ViewportWidth<Row(longStart.Text,"original").ViewportWidth-40&&
                Row(narrow.Text,"original").GlyphWidth>Row(narrow.Text,"original").ViewportWidth&&
                (!CanAnimate()||Row(narrow.Text,"original").Progress>.3),narrow);

            const string ChineseFallback="中间没有标点也要让这整句话完整留在原位慢慢滚动过去";
            const string EngLead="“Walking through the dark past the empty railway to";
            const string EngTail=" the only light that still shines on the hill”";
            const string EngFallback=EngLead+EngTail;
            Lines=[new(3,EngFallback,[new(3,8,EngLead),new(8,13,EngTail)],13,ChineseFallback),
                new(17,"Waiting for sunrise")];
            var fallStart=await View("whole unpunctuated English and Chinese rows near their start",3.5);
            var movingRows=VisibleTree(MusicCapsule.Body).OfType<TextBlock>()
                .Where(t=>t.Tag as string is "capsule-original" or "capsule-secondary")
                .Select(t=>FindMarquee(t)!).ToArray();
            double[] scales=[1,1.25,1.5,1.65625,1.75,2,2.25,2.5,3];
            var gridCases=from factor in scales
                from x in new[]{-2.25,0,51,83.125}
                from y in new[]{12.367924,28.367924,15.5,32}
                let shift=MarqueeTitle.PixelCorrection(new(x,y),factor)
                select new{factor,x,y,error=Math.Max(
                    Math.Abs((x+shift.X)*factor-Math.Round(x*factor)),
                    Math.Abs((y+shift.Y)*factor-Math.Round(y*factor)))};
            var worst=gridCases.Max(c=>c.error);
            Record("Both axes snap to the nearest physical pixel at integer and fractional scales",
                worst<.0001,new{scales,count=gridCases.Count(),worst});
            var samples=new List<(double Time,double First,double Second,double Error)>();
            double GridError(MarqueeTitle row)
            {
                var pt=row.TransformToVisual(null).TransformPoint(new(0,0));
                var offset=ElementCompositionPreview.GetElementChildVisual(row).Offset;
                var dpi=row.XamlRoot.RasterizationScale;
                double Residual(double v)=>Math.Abs(v*dpi-Math.Round(v*dpi));
                return Math.Max(Residual(pt.X+offset.X),Residual(pt.Y+offset.Y));
            }
            var playback=System.Diagnostics.Stopwatch.StartNew();
            while(playback.Elapsed.TotalSeconds<1.5&&movingRows.Length==2)
            {
                var seconds=playback.Elapsed.TotalSeconds;
                Jump(6.75+seconds);
                var first=ReadMarqueeTravel(movingRows[0]).Follow;
                var second=ReadMarqueeTravel(movingRows[1]).Progress*
                    (movingRows[1].NaturalWidth-movingRows[1].ActualWidth);
                samples.Add((seconds,first*scale,second*scale,movingRows.Max(GridError)));
                await Task.Delay(16);
            }
            bool Smooth(double[] positions)=>positions.Distinct().Count()>8&&
                positions.Count(p=>Math.Abs(p-Math.Round(p))>.02)>5&&
                positions.Zip(positions.Skip(1)).All(pair=>pair.Second>=pair.First-.01);
            Record("Both lyric origins stay on device pixels while words and translation travel continuously",
                samples.Count>10&&samples.All(f=>f.Error<.001)&&(!CanAnimate()||
                    Smooth(samples.Select(f=>f.First).ToArray())&&Smooth(samples.Select(f=>f.Second).ToArray())),
                new{scale,samples=samples.Select(f=>new{f.Time,f.First,f.Second,f.Error})});
            var fallEnd=await View("whole unpunctuated English and Chinese rows late in the line",11.8);
            Record("an unsplittable English original follows the sung text and the Chinese translation scrolls in place",
                LyricTexts(fallStart.Text).SequenceEqual(new[]{EngFallback,ChineseFallback})&&
                LyricTexts(fallEnd.Text).SequenceEqual(LyricTexts(fallStart.Text))&&
                Math.Abs((Row(fallEnd.Text,"secondary").Top??100)-(Row(fallStart.Text,"secondary").Top??-100))<.5&&
                Math.Abs((Row(fallEnd.Text,"original").Top??100)-(Row(fallStart.Text,"original").Top??-100))<.5&&
                (!CanAnimate()||Row(fallEnd.Text,"original").Follow>Row(fallStart.Text,"original").Follow+5&&
                    Row(fallEnd.Text,"secondary").Progress>Row(fallStart.Text,"secondary").Progress+.25),new{fallStart,fallEnd});

            var endOfRun=Row((await View("last syllables of an indivisible phrase",12.8)).Text,"original");
            Record("a long unsplittable run reveals its tail before the next lyric",
                !CanAnimate()||endOfRun.GlyphWidth+8-endOfRun.Follow<=endOfRun.ViewportWidth,endOfRun);

            async Task CheckEnglish(string line,double[] beats,string meaning)
            {
                var tokens=line.Split(' ');
                var words=tokens.Select((t,i)=>new LyricWord(beats[i],beats[i+1],t+(i+1<tokens.Length?" ":""))).ToArray();
                Lines=[new(beats[0],line,words,beats[^1],meaning),new(beats[^1],"A new line")];
                var shown=new List<InspectionText>();
                foreach(var beat in beats.SkipLast(1))
                {
                    var sample=await View("English phrase at word onset",beat+.015);
                    var row=Row(sample.Text,"original");
                    if(shown.LastOrDefault()?.Text!=row.Text)shown.Add(row);
                }
                var tail=Row((await View("before line change",beats[^1]-.28)).Text,"original");
                var rewind=Row((await View("return to first phrase",beats[0]+.05)).Text,"original");
                Record("English word breaks preserve every word and reveal the final phrase before the next line",
                    shown.Count is 2 or 3&&string.Join(" ",shown.Select(r=>r.Text))==line&&
                    shown.All(r=>r.GlyphWidth+8<=r.ViewportWidth)&&tail.Text==shown[^1].Text&&
                    tail.HighlightedWidth>0&&rewind.Text==shown[0].Text,new{shown,tail,rewind});
            }
            await CheckEnglish("Now you're so confident you cannot recognize dawn from the shore",
                [2.96,3.35,3.59,4.13,5,5.18,5.87,6.71,7.34,7.58,7.82,9.08],"每当晨雾从水面升起，就能看见海岸");
            await CheckEnglish("Yet not everything that you are recalling is as it started",
                [17.28,17.52,17.84,18.71,18.8,18.92,19.22,20.21,20.63,20.96,21.17,22.22],"有些回忆里的场景早已悄悄改变模样");

            const string fastWords="Letters from the window drift across the rooftops and disappear into the evening";
            const string fastMeaning="远方的灯火在窗外渐渐熄灭我们沿着寂静的河岸走过熟悉的路口走向远处的星光";
            Lines=[new(3,fastWords,[new(3,5,fastWords)],5,fastMeaning),new(5,"Next line")];
            await View("fast bilingual start",3);
            var views=new List<(double Time,string First,string Second)>();
            var songClock=System.Diagnostics.Stopwatch.StartNew();
            while(songClock.Elapsed.TotalSeconds<2)
            {
                var time=songClock.Elapsed.TotalSeconds;
                Jump(3+time);
                var snapshot=Snapshot("fast lyric");
                views.Add((time,Row(snapshot.Text,"original").Text,Row(snapshot.Text,"secondary").Text));
                await Task.Delay(28);
            }
            var sung=views.Select(v=>v.First).Distinct().ToArray();
            Record("fast karaoke splits into complete phrases and translation keeps independent phrasing",
                views.Count>15&&sung.Length is 2 or 3&&string.Join(" ",sung)==fastWords&&
                string.Concat(views.Select(v=>v.Second).Distinct())==fastMeaning,new{frames=views.Count,sung,translated=views.Select(v=>v.Second).Distinct()});
            Jump(3.01);await Task.Delay(175);
            var rewound=Snapshot("fast lyric after rewind");
            Record("rewind starts both views at the first word",Row(rewound.Text,"original").Follow<1&&
                Row(rewound.Text,"secondary").Progress<.01,rewound);
            const string slowWords="落日悄悄越过安静山岗照亮晚风和小舟";
            Lines=[new(2,slowWords,[new(2,8,slowWords)],8),new(8,"Next line")];
            var slowEnd=await View("gentle karaoke near the end",7.98);
            Jump(2.001);await Task.Delay(175);
            var slowBack=Snapshot("slow karaoke rewind to the first glyph");
            Record("slow lyrics rewind to the start without sliding back for a second",
                !CanAnimate()||Row(slowEnd.Text,"original").Follow>3&&Row(slowBack.Text,"original").Follow<1,
                new{slowEnd,slowBack});
            Lines=[new(3,fastWords,VocalEnd:5,Translation:fastMeaning),new(5,"Next line")];
            var rapidStart=await View("untimed words in a rapid line",3.02);
            var rapidEnd=await View("end of a rapid translated LRC",4.99);
            Record("fast LRC completes both independent phrase sequences",
                Begins(rapidStart.Text,"original",fastWords)&&fastWords.EndsWith(Row(rapidEnd.Text,"original").Text)&&
                Row(rapidEnd.Text,"original").Text!=fastWords&&fastMeaning.EndsWith(Row(rapidEnd.Text,"secondary").Text),new{rapidStart,rapidEnd});
            Lines=[new(3,"Come home",VocalEnd:5,Translation:fastMeaning),new(5,"Next line")];
            var cnStart=await View("only translation needs phrases",3.01);
            var cnMid=await View("middle Chinese phrase",3.98);
            var cnEnd=await View("final Chinese phrase",4.96);
            Record("a short original stays still when a Chinese translation has natural phrases",
                Has(cnStart.Text,"original","Come home")&&Has(cnEnd.Text,"original","Come home")&&
                Row(cnStart.Text,"secondary").Text=="远方的灯火在窗外渐渐熄灭"&&
                Row(cnMid.Text,"secondary").Text=="我们沿着寂静的河岸"&&
                Row(cnEnd.Text,"secondary").Text=="走过熟悉的路口走向远处的星光"&&
                new[]{cnStart,cnMid,cnEnd}.All(v=>PagesFit(v.Text)),new{cnStart,cnMid,cnEnd});
            const string cnLead="當清晨的第一班列車離開車站";
            const string cnTail="窗外的雲跟著我們去旅行";
            Lines=[new(1,cnLead+" "+cnTail),new(9.1,"下一句歌詞")];
            var cnLeadView=await View("slow spaced LRC first phrase and preview",2);
            var cnTailView=await View("slow spaced LRC second phrase",7.6);
            var cnReturn=await View("return to the first Chinese phrase",1.1);
            Record("Slow Chinese LRC gives two complete phrases with preview, advance and rewind",
                LyricTexts(cnLeadView.Text).SequenceEqual(new[]{cnLead,cnTail})&&
                LyricTexts(cnTailView.Text).SequenceEqual(new[]{cnTail,"下一句歌詞"})&&
                LyricTexts(cnReturn.Text).SequenceEqual(new[]{cnLead,cnTail})&&
                PagesFit(cnLeadView.Text)&&PagesFit(cnTailView.Text),new{cnLeadView,cnTailView,cnReturn});
            Lines=[new(1,cnLead+"　"+cnTail,[new(1,5.8,cnLead),new(6,6.5,"　"+cnTail[..1]),
                new(6.5,9,cnTail[1..])],9),new(9.1,"下一句歌詞")];
            var cnHeld=await View("spaced Chinese before the second onset",5.99);
            var cnOnset=await View("spaced Chinese on the second onset",6);
            Record("Word-synced Chinese switches on the first syllable after a full-width space",
                Has(cnHeld.Text,"original",cnLead)&&Has(cnOnset.Text,"original",cnTail),new{cnHeld,cnOnset});
            const string cnShortA="清早月台的人群漸漸散去";
            const string cnShortB="只剩遠方燈火";
            var slight=cnShortA+" "+cnShortB;
            const string middle="晚霞映在靜靜的海面";
            Lines=[new(1,slight),new(13,cnLead+" "+middle),new(21,"下一句歌詞")];
            var slightCn=await View("one slight and one large Chinese overflow",8.5);
            var content=VisibleTree(MusicCapsule.Body).OfType<CapsuleLyricContent>().Single();
            var readingWidth=MarqueeTitle.UnreservedReadableWidth(content.ActualWidth);
            var measureLine=VisibleTree(content).OfType<MarqueeTitle>().First().MeasureLyricPages();
            var measuredOverflow=(measureLine(slight)-readingWidth)*4/measureLine("汉字宽度");
            const string englishLine="Golden rain fills empty streets";
            var sixWidth=measureLine(englishLine[..^6]);
            var sevenWidth=measureLine(englishLine[..^7]);
            var six=CapsuleLyricPages.ForDisplay(englishLine,sixWidth,9,false,measureLine);
            var seven=CapsuleLyricPages.ForDisplay(englishLine,sevenWidth,9,false,measureLine);
            Record("Capsule typography keeps six extra letters and splits seven at a complete word",
                six.Length==1&&seven.Length==2&&seven.All(p=>measureLine(p.Text)<=sevenWidth)&&
                string.Join(" ",seven.Select(p=>p.Text))==englishLine,new{sixWidth,sevenWidth,six,seven});
            var nextCn=await View("the long preview becomes the active row",13.2);
            Record("A small overflow stays intact while a long upcoming line previews only its first phrase",
                LyricTexts(slightCn.Text).SequenceEqual(new[]{slight,cnLead})&&
                Row(slightCn.Text,"secondary") is {AutoScroll:false,Progress:0,Follow:0}&&
                LyricTexts(nextCn.Text).SequenceEqual(new[]{cnLead,middle})&&PagesFit(nextCn.Text),new{slightCn,nextCn,readingWidth,measuredOverflow});
            const string longA="清早月台的人群終於漸漸散去";
            Lines=[new(1,longA+" "+middle),new(13,cnLead+" "+cnTail),new(21,"下一句歌詞")];
            var twoRows=await View("two consecutive long Chinese rows",1.3);
            var transitionCn=await View("upcoming long Chinese row already phrased",12.5);
            var promotedCn=await View("preview becomes the sung phrase",13.2);
            Record("Consecutive long Chinese rows stay still and promote precisely the previewed text",
                LyricTexts(twoRows.Text).SequenceEqual(new[]{longA,middle})&&
                LyricTexts(transitionCn.Text).SequenceEqual(new[]{middle,cnLead})&&
                LyricTexts(promotedCn.Text).SequenceEqual(new[]{cnLead,cnTail})&&
                PagesFit(twoRows.Text)&&PagesFit(transitionCn.Text)&&PagesFit(promotedCn.Text),
                new{twoRows,transitionCn,promotedCn});
            Lines=[new(1,ChineseFallback),new(10,ChineseFallback+"在远方"),new(20,"下一句歌詞")];
            await View("two long rows with no usable boundary",2);
            await Task.Delay(1950);
            Jump(7.5);await Task.Delay(120);
            var steadyPreview=Snapshot("unbreakable preview stays at its opening");
            var previewErrors=VisibleTree(MusicCapsule.Body).OfType<TextBlock>()
                .Where(t=>t.Tag as string is "capsule-original" or "capsule-secondary")
                .Select(t=>GridError(FindMarquee(t)!)).ToArray();
            Record("Without translation the current and upcoming lyrics both align to the screen",
                previewErrors.Length==2&&previewErrors.All(error=>error<.001)&&
                Row(steadyPreview.Text,"secondary").Text==ChineseFallback+"在远方",new{scale,previewErrors});
            Record("An unbreakable next lyric never auto-scrolls under a moving sung line",
                Row(steadyPreview.Text,"secondary") is {AutoScroll:false,Follow:0,Progress:0} nextFixed&&
                nextFixed.GlyphWidth>nextFixed.ViewportWidth&&(!CanAnimate()||Row(steadyPreview.Text,"original").Progress>.5),
                steadyPreview);
            const string jpA="海の見える小道を歩いていた";
            const string jpB="遠くに広がる夕暮れの空";
            const string zhA="沿着能看见大海的小路走";
            const string zhB="远方铺开黄昏时的天空";
            Lines=[new(3,jpA+" "+jpB,[new(3,7.01,jpA[..^1]),new(7.01,8.70,jpA[^1]+" "),
                new(8.70,8.86,jpB[..1]),new(8.86,12.314,jpB[1..])],12.314,zhA+" "+zhB),new(12.32,"Next line")];
            var holdJp=await View("held Japanese syllable before the space",8.699);
            await CaptureInspectionImage(MusicCapsule.Body,Path.Combine(Preferences.DataPath,"jp-before.png"));
            var onsetJp=await View("Japanese second clause onset",8.70);
            var pauseJp=await View("Japanese second clause paused",11.797,playing:false);
            var lateJp=await View("Japanese second clause resumed",11.797);
            await CaptureInspectionImage(MusicCapsule.Body,Path.Combine(Preferences.DataPath,"jp-after.png"));
            var backJp=await View("Japanese paired rewind",6.5);
            var restored=VisibleTree(MusicCapsule.Body).OfType<TextBlock>()
                .Where(t=>t.Tag as string is "capsule-original" or "capsule-secondary")
                .Select(t=>GridError(FindMarquee(t)!)).ToArray();
            Record("Static bilingual rows align after a pause, page change and rewind",
                restored.Length==2&&restored.All(error=>error<.001),new{scale,restored});
            Record("Japanese spacing holds both first phrases until the second onset",
                LyricTexts(holdJp.Text).SequenceEqual(new[]{jpA,zhA})&&
                LyricTexts(onsetJp.Text).SequenceEqual(new[]{jpB,zhB}),new{holdJp,onsetJp});
            Record("Japanese paired phrases follow a pause and backward seek",
                Has(pauseJp.Text,"title",track.Title)&&
                LyricTexts(lateJp.Text).SequenceEqual(new[]{jpB,zhB})&&
                LyricTexts(backJp.Text).SequenceEqual(new[]{jpA,zhA}),new{lateJp,backJp});
            var animationsForJp=Prefs.Animations;
            Prefs.Animations=false;
            var stillJpA=await View("static Japanese held syllable",8.699);
            var stillJpB=await View("static Japanese second onset",8.70);
            Record("Reduced motion keeps fitting Japanese and Chinese phrases on the same onset",
                LyricTexts(stillJpA.Text).SequenceEqual(new[]{jpA,zhA})&&
                LyricTexts(stillJpB.Text).SequenceEqual(new[]{jpB,zhB}),new{stillJpA,stillJpB});
            lyricSurface.SetReserved(84,false);
            var narrowJp=await View("static bilingual under transport controls",9.25);
            lyricSurface.SetReserved(0,false);
            var fullJp=await View("static bilingual after transport controls",9.25);
            Record("Reduced motion adapts to transport controls and restores paired text on exit",
                LyricTexts(narrowJp.Text).Count()==2&&
                LyricTexts(fullJp.Text).SequenceEqual(new[]{jpB,zhB}),new{narrowJp,fullJp});
            Prefs.Animations=animationsForJp;
            Lines=[new(3,jpA+"　"+jpB,[new(3,8.5,jpA),new(8.7,8.86,"　"+jpB[..1]),
                new(8.86,12.314,jpB[1..])],12.314,zhA+"  "+zhB),new(12.32,"Next line")];
            var stillJp=await View("Japanese gap after completed word",8.65);
            var leadingJp=await View("Japanese leading full-width space on sung word",8.70);
            Record("Japanese leading spaces neither advance a silent gap nor delay the next note",
                LyricTexts(stillJp.Text).SequenceEqual(new[]{jpA,zhA})&&
                LyricTexts(leadingJp.Text).SequenceEqual(new[]{jpB,zhB}),new{stillJp,leadingJp});
            const string lineA="We met in Paris in the rain,";
            const string lineB="we left London on a train";
            const string transA="我们初次在雨中的Paris相遇，";
            const string transB="随后坐上列车告别了熟悉的London";
            Lines=[new(3,lineA+lineB,[new(3,4.0,lineA),new(4.4,5,lineB)],5,transA+transB),new(5,"Next line")];
            var pairA=await View("late in the first bilingual phrase",4.32);
            var pairB=await View("at the next real vocal onset",4.46);
            Record("verified bilingual phrases switch together on the singer's timing",
                LyricTexts(pairA.Text).SequenceEqual(new[]{lineA,transA})&&
                LyricTexts(pairB.Text).SequenceEqual(new[]{lineB,transB}),new{pairA,pairB});
            Lines=[new(3,lineA+lineB,VocalEnd:5,Translation:transB+"，"+transA),new(5,"Next line")];
            var reversed=await View("inverted translation order",4.8);
            Record("inverted bilingual order never pairs the wrong half",Has(reversed.Text,"secondary",transB+"，"+transA),reversed);
            const string opaque="永不消逝的天际线旁那座沉默无声的小小车站映入朦胧夜色中";
            Lines=[new(3,opaque,VocalEnd:5,Translation:fastMeaning),new(5,"Next line")];
            var intact=await View("unbreakable original",4.7);
            Record("a long unbroken original remains intact during independent translation phrases",
                LyricTexts(intact.Text).SequenceEqual(new[]{opaque,"走过熟悉的路口走向远处的星光"}),intact);
            const string head="Nailed by something cute, ";
            const string tail="I tear it out with microsurgical precision.";
            const string one="可爱如你 牢牢地吸引着我，";
            const string two="我小心翼翼 用显微外科般的精准度";
            const string three="才将我与你剥离 才能侥幸挣脱";
            Lines=[new(48.13,head+tail,[new(48.13,48.67,"Nailed "),new(48.67,48.88,"by "),new(48.88,49.36,"something "),
                new(49.36,49.66,"cute"),new(double.NaN,double.NaN,", "),new(49.66,49.81,"I "),
                new(49.81,50.14,"tear "),new(50.14,50.26,"it "),new(50.26,50.56,"out "),
                new(50.56,50.77,"with "),new(50.77,51.91,"microsurgical "),new(51.91,55.84,"precision"),
                new(double.NaN,double.NaN,".")],55.84,one+two+" "+three),
                new(55.84,"Next song line")];
            var partA=await View("long translation before subject change",49.659);
            var partB=await View("long translation after subject change",49.8);
            var partC=await View("long final sustained word",54.9);
            Record("Long translated lyrics split even when a held final word lowers the average speed",
                LyricTexts(partA.Text).SequenceEqual(new[]{head.TrimEnd(),one})&&
                LyricTexts(partB.Text).SequenceEqual(new[]{tail,two})&&
                LyricTexts(partC.Text).SequenceEqual(new[]{tail,three}),new{partA,partB,partC});
            var sought=Row(partC.Text,"original");
            Record("A forward seek exposes the sung word inside the viewport",
                !CanAnimate()||sought.HighlightedWidth-sought.Follow<=sought.ViewportWidth,sought);
            await View("replay long translation from vocal start",48.13);
            var continuous=new List<string>();
            var replay=System.Diagnostics.Stopwatch.StartNew();
            var replayFrames=0;
            while(replay.Elapsed.TotalSeconds<7.7)
            {
                Jump(48.13+replay.Elapsed.TotalSeconds);
                var visibleMeaning=Snapshot("sustained vocal replay").Text.Where(t=>t.Tag=="capsule-secondary").ToArray();
                if(visibleMeaning.Length==1&&continuous.LastOrDefault()!=visibleMeaning[0].Text)continuous.Add(visibleMeaning[0].Text);
                replayFrames++;
                await Task.Delay(33);
            }
            Record("Continuous replay stays in order through a sustained ending",
                replayFrames>90&&continuous.SequenceEqual(new[]{one,two,three}),new{replayFrames,continuous});
            Lines=[];
            var unavailable=await View("no available lyrics",9);
            Record("lyrics loading or empty data keep title and artist visible",
                Has(unavailable.Text,"title",title)&&Has(unavailable.Text,"artist",artist)&&!unavailable.Dots,unavailable);
            using var motion=new CapsuleMotion();
            var capsules=new[]{
                (Window:MusicCapsule,Full:Pixels(258),Lite:Pixels(68)),
                (Window:WeatherCapsule,Full:Pixels(132),Lite:Pixels(84))};
            int Pixels(double dip)=>(int)Math.Round(dip*scale);
            var height=Pixels(CapsuleGeometry.OuterHeight);
            var outerGap=Pixels(8-CapsuleGeometry.Gutter*2);
            const int right=790,top=300;
            void Place(bool lite,bool animate,bool followVertical=false,int topOffset=0)
            {
                var started=System.Diagnostics.Stopwatch.GetTimestamp();
                var weatherWidth=lite?capsules[1].Lite:capsules[1].Full;
                var anchor=right-weatherWidth-outerGap;
                foreach(var (window,full,compact) in capsules)
                {
                    var width=lite?compact:full;
                    var end=window==WeatherCapsule?right:anchor;
                    window.SetLite(lite);
                    motion.Target(window,new(end-width,top+topOffset,end,top+topOffset+height),scale,animate,followVertical,started);
                    window.ShowSurface(false,false);
                }
            }
            Native.Rect Bounds(CapsuleWindow capsule)
            {
                Native.GetWindowRect(WinRT.Interop.WindowNative.GetWindowHandle(capsule),out var rect);
                return rect;
            }
            bool HasOriginalShape(CapsuleWindow capsule,Native.Rect rect)
            {
                const double tolerance=.1;
                var origin=capsule.LightHost.TransformToVisual(capsule.Root).TransformPoint(new(0,0));
                return Math.Abs(capsule.Root.ActualWidth*scale-rect.Width)<tolerance&&
                    Math.Abs(capsule.Root.ActualHeight*scale-rect.Height)<tolerance&&
                    Math.Abs(capsule.LightHost.ActualHeight-CapsuleGeometry.Height)<tolerance&&
                    Math.Abs(capsule.LightHost.ActualWidth+CapsuleGeometry.Gutter*2-capsule.Root.ActualWidth)<tolerance&&
                    Math.Abs(origin.X-CapsuleGeometry.Gutter)<tolerance&&
                    Math.Abs(origin.Y-(capsule.Root.ActualHeight-CapsuleGeometry.Height)/2)<tolerance;
            }
            bool Resting(bool lite)=>capsules.All(c=>
            {
                var rect=Bounds(c.Window);
                return rect.Width==(lite?c.Lite:c.Full)&&HasOriginalShape(c.Window,rect);
            });
            Place(false,false);
            await Task.Delay(120);
            var fullShape=Resting(false);
            var frames=new List<(int Music,int Weather,int Gap,bool Aligned,double Time)>();
            Place(true,true);
            var phaseClock=System.Diagnostics.Stopwatch.StartNew();
            while(phaseClock.ElapsedMilliseconds<310)
            {
                await Task.Delay(12);
                var music=Bounds(MusicCapsule);
                var weather=Bounds(WeatherCapsule);
                frames.Add((music.Width,weather.Width,weather.Left-music.Right,
                    HasOriginalShape(MusicCapsule,music)&&HasOriginalShape(WeatherCapsule,weather),phaseClock.Elapsed.TotalMilliseconds));
            }
            var liteShape=Resting(true);
            var intermediate=capsules.All(c=>frames.Select(f=>c.Window==MusicCapsule?f.Music:f.Weather)
                .Distinct().Count(width=>width>c.Lite&&width<c.Full)>2);
            var steadyGap=frames.All(f=>Math.Abs(f.Gap-outerGap)<=1);
            Record("both capsules preserve their original outline and gap on intermediate native frames",
                fullShape&&liteShape&&intermediate&&steadyGap&&frames.All(f=>f.Aligned),
                new{fullShape,liteShape,intermediate,steadyGap,frames});
            Place(false,true);
            await Task.Delay(85);
            Place(true,true);
            await Task.Delay(85);
            Place(false,true,true,12);
            await Task.Delay(290);
            var restarted=Resting(false);
            var followed=capsules.All(c=>Bounds(c.Window).Top==top+12);
            Record("both capsules recover the original full shape after reversed targets and an auto-hide vertical move",
                restarted&&followed,new{restarted,followed});
        }
        catch(Exception ex)
        {
            Log("capsule-lyric-probe",ex);
            Record("inspection completes",false,new{exception=ex.ToString()});
        }
        finally
        {
            var path=Path.Combine(Preferences.DataPath,"capsule-lyrics-qa.json");
            File.WriteAllText(path,JsonSerializer.Serialize(new{passed,result},new JsonSerializerOptions{WriteIndented=true,IncludeFields=true}));
            Exiting=true;
            MusicWindow.HideImmediately();
            MusicCapsule.HideImmediately();
            Exit();
            Environment.Exit(passed?0:1);
        }
    }

    private static (bool Running,double Progress,double Follow) ReadMarqueeTravel(MarqueeTitle? marquee)
    {
        if(marquee==null)return default;
        const BindingFlags binding=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(MarqueeTitle);
        var running=(bool)(type.GetField("_running",binding)?.GetValue(marquee)??
            throw new InvalidOperationException("Missing native marquee running state."));
        var field=type.GetField("_state",binding)??throw new InvalidOperationException("Missing native marquee composition state.");
        if(field.GetValue(marquee) is not CompositionPropertySet state)return (running,0,0);
        state.TryGetScalar("Progress",out var progress);
        state.TryGetScalar("Follow",out var follow);
        return (running,progress,follow);
    }

    private static double Luma(int red,int green,int blue)=>.2126*red+.7152*green+.0722*blue;

    private static double? SungBrightness(InspectionText[] rows)=>
        InkBrightness(rows.FirstOrDefault(row=>row.Tag=="capsule-original")?.SungInk);

    private static double? InkBrightness(string? ink)
    {
        if(ink==null||ink.Length!=9)return null;
        return Luma(Convert.ToInt32(ink.Substring(3,2),16),Convert.ToInt32(ink.Substring(5,2),16),
            Convert.ToInt32(ink.Substring(7,2),16));
    }

    private static MarqueeTitle? FindMarquee(DependencyObject node)
    {
        for(var ancestor=VisualTreeHelper.GetParent(node);ancestor!=null;ancestor=VisualTreeHelper.GetParent(ancestor))
            if(ancestor is MarqueeTitle marquee)return marquee;
        return null;
    }

    private static IEnumerable<FrameworkElement> VisibleTree(DependencyObject root)
    {
        var seen=new HashSet<DependencyObject>();
        return Visit(root);

        IEnumerable<FrameworkElement> Visit(DependencyObject node)
        {
            if(!seen.Add(node)||node is FrameworkElement {Visibility:Visibility.Collapsed})yield break;
            if(node is FrameworkElement element)yield return element;
            if(node is Panel panel)
                foreach(var child in panel.Children)
                    foreach(var item in Visit(child))yield return item;
            if(node is Border {Child:{} borderChild})
                foreach(var item in Visit(borderChild))yield return item;
            if(node is ContentControl {Content:DependencyObject content})
                foreach(var item in Visit(content))yield return item;
            for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                foreach(var item in Visit(VisualTreeHelper.GetChild(node,i)))yield return item;
        }
    }
}
