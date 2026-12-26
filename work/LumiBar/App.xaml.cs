using Microsoft.UI.Xaml;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;
using System.Text.Json;

namespace LumiBar;
public partial class App : Application
{
    internal static App Instance {get;private set;}=null!;
    internal Preferences Prefs=Preferences.Load();
    internal readonly SystemFontCatalog Fonts=new();
    internal TaskbarOccupancy Occupancy=null!;internal TaskbarReservation? Reservation;
    internal CapsuleSlots? ActiveSlots;internal CapsulePlacement? ActivePlacement;private readonly ReservationLayoutPolicy _reservedLayout=new();
    internal readonly WeatherService Weather=new();internal readonly MediaService Media=new();internal readonly LyricsService Lyrics=new();internal readonly SpectrumService Spectrum=new();
    internal WeatherWindow WeatherWindow=null!;internal MusicWindow MusicWindow=null!;internal SettingsWindow SettingsWindow=null!;internal CapsuleWindow WeatherCapsule=null!;internal CapsuleWindow MusicCapsule=null!;
    internal HoverPreviewWindow WeatherHover=null!,MusicHover=null!; internal string MediaStatus=""; internal Forecast? Forecast;internal Track? Track;internal List<LyricLine> Lines=[];internal string LyricsStatus="播放一首歌，歌词会显示在这里";internal string WeatherStatus="选择一个城市，开始查看天气";
    internal static bool FrontendBackend=>Environment.GetCommandLineArgs().Contains("--frontend-backend");internal volatile bool Exiting;private FrontendApi? _frontendApi;private TrayIcon? _tray;private OutsideClickWatcher? _outsideClicks;private DispatcherQueueTimer? _timer;private bool _mediaBusy,_weatherBusy;private DateTime _lastMedia,_lastAudio,_lastTheme,_missingSince;private string _theme="";private CancellationTokenSource? _lyricsCts;private long _mediaCommandRevision;private bool _quitPending;private int _weatherGeneration,_activeWeatherGeneration=-1;private readonly LatestRequest<Forecast> _weatherRequests=new();private readonly RefreshSchedule _weatherSchedule=new();private Mutex? _mutex;private WindowMotion _motion=new();private TaskbarWatcher? _watcher;private DateTime _lastLayout;private bool _layoutPending;
    internal City? LocatedCity {get;private set;}
    private readonly CapsuleMotion _capsuleMotion=new();
    private DispatcherQueue? _uiDispatcher;
    private int _finishStarted;
    private bool _displayAwake=true;
    private long _settleUntil;
    private DispatcherQueueTimer? _shellLayerTimer;
    private long _shellLayerDeadline;
    public App()
    {
        Instance=this;LocatedCity=Prefs.AutoLocateCity?Prefs.City:null;InitializeComponent();
        UnhandledException+=(_,e)=>{Log("UI",e.Exception);e.Handled=true;};
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>{if(e.ExceptionObject is Exception ex)Log("unhandled",ex);};
        TaskScheduler.UnobservedTaskException+=(_,e)=>{Log("unobserved-task",e.Exception);e.SetObserved();};
    }
    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        _uiDispatcher=DispatcherQueue.GetForCurrentThread();
        try{await Launch();}
        catch(Exception ex)
        {
            Log("startup failure",ex);
            Exiting=true;
            PrepareShutdown();
            await DrainBackgroundServices();
            ReleaseServices();
            Exit();
            Environment.Exit(1);
        }
    }

    private async Task Launch()
    {
        if(Environment.GetCommandLineArgs().Contains("--shutdown")){var code=await StartupControl.Send("app.shutdown",true);Exit();Environment.Exit(code);return;}
        var hoverLayoutProbe=Environment.GetCommandLineArgs().Contains("--inspect-hover-layout");
        var settingsSyncProbe=Environment.GetCommandLineArgs().Contains("--inspect-settings-sync");
        var capsuleLyricsProbe=Environment.GetCommandLineArgs().Contains("--inspect-capsule-lyrics");
        var libraryQa=Environment.GetCommandLineArgs().Contains("--inspect-library-qa");
        var surfaceProbe=Environment.GetCommandLineArgs().Contains("--inspect-surface-cycle")||hoverLayoutProbe;
        var isolatedData=Environment.GetEnvironmentVariable("LUMIBAR_DATA_DIR");
        var dataSuffix=InstanceIdentity.DataSuffix(isolatedData);
        if(libraryQa&&(!FrontendBackend||string.IsNullOrWhiteSpace(isolatedData)))throw new InvalidOperationException("Library QA requires isolated frontend backend mode.");
        if(settingsSyncProbe&&(!FrontendBackend||string.IsNullOrWhiteSpace(isolatedData)))throw new InvalidOperationException("Settings sync inspection requires an isolated frontend backend data directory.");
        if(capsuleLyricsProbe&&(!FrontendBackend||string.IsNullOrWhiteSpace(isolatedData)))throw new InvalidOperationException("Capsule lyrics inspection requires an isolated frontend backend data directory.");
        _mutex=new Mutex(true,"Local\\LumiBar-5F98F556-86DE-48A8-B81B-5296D2A1C9A4"+(surfaceProbe?"-SurfaceProbe":FrontendBackend?"-FrontendBackend":"")+dataSuffix,out var created);if(!created){await StartupControl.Send("app.activate");Exit();Environment.Exit(0);return;}
        if(Environment.GetCommandLineArgs().Contains("--self-test")){RunTests();Exit();return;}
        if(Environment.GetCommandLineArgs().Contains("--inspect-lyrics-match"))
        {
            if(!FrontendBackend||string.IsNullOrWhiteSpace(isolatedData))
                throw new InvalidOperationException("Lyric matching inspection requires isolated frontend-backend mode.");
            await InspectLyricMatching();return;
        }
        if(Prefs.City!=null)WeatherStatus="正在更新…";
        AccentTheme.Initialize(Prefs.AccentColor);
        Occupancy=new();SettingsWindow=new();WeatherWindow=new();MusicWindow=new();WeatherCapsule=new(false);MusicCapsule=new(true);WeatherHover=new(false);MusicHover=new(true);
        MusicWindow.SurfaceVisibilityChanged+=MusicCapsule.SetMusicDetailVisible;
        if(Environment.GetCommandLineArgs().Contains("--inspect-qa078-weather")){await InspectQa078Weather();return;}
        if(Environment.GetCommandLineArgs().Contains("--inspect-qa078-accessibility")){await InspectQa078Accessibility();return;}
        if(Environment.GetCommandLineArgs().Contains("--inspect-interactions"))
        {
            if(!FrontendBackend||string.IsNullOrWhiteSpace(isolatedData)||dataSuffix.Length==0)
                throw new InvalidOperationException("Interaction QA requires an isolated frontend backend data directory.");
            await InspectInteractions();return;
        }
        if(settingsSyncProbe){await InspectSettingsSync();return;}
        if(FrontendBackend&&!string.IsNullOrWhiteSpace(isolatedData)&&Environment.GetCommandLineArgs().Contains("--inspect-perf087"))
        {await InspectPerformance087();Exiting=true;Exit();Environment.Exit(0);return;}
        if(hoverLayoutProbe){await InspectHoverLayout();return;}
        if(surfaceProbe){await InspectSurfaceCycle();return;}
        if(capsuleLyricsProbe){await InspectCapsuleLyrics();return;}
        if(libraryQa)
        {
            ApplyTheme(true);
            _lyricManager=new LyricLibraryWindow();
            await _lyricManager.RunLibraryInspection(Path.Combine(isolatedData!,"lyrics-library-qa.json"));
            Exiting=true;
            Exit();
            Environment.Exit(0);
            return;
        }
        if(!FrontendBackend&&dataSuffix==""){try{StartupRegistration.Apply(Prefs.AutoStart);}catch(Exception ex){Log("startup",ex);}}
        if(!FrontendBackend)_tray=new TrayIcon(SettingsWindow,right=>{if(right)SettingsWindow.ShowQuickMenu();else OpenSettings();},DisplayChanged);
        var dispatcher=DispatcherQueue.GetForCurrentThread();
        if(!FrontendBackend)_outsideClicks=new((x,y)=>
        {
            var open=new SurfaceWindow[]{WeatherWindow,MusicWindow}
                .Where(w=>w.IsOpen&&!w.KeepOpen)
                .Select(w=>(Window:w,Revision:w.VisibilityRevision)).ToArray();
            if(open.Length==0)return;
            dispatcher.TryEnqueue(()=>
            {
                foreach(var (window,revision) in open)
                {
                    if(!window.CanDismiss(revision)||window.HasLightDismissPopup()||Native.ContainsPoint(window,x,y,true))continue;
                    var owner=window==MusicWindow?MusicCapsule:window==WeatherWindow?WeatherCapsule:null;
                    if(owner!=null&&Native.ContainsPoint(owner,x,y))continue;
                    Trace("outside-click",$"Dismiss {window.Title}");
                    window.HideSurface();
                }
            });
        });
        Media.Changed+=()=>dispatcher.TryEnqueue(()=>
        {
            _lastMedia=default;
            WakeMediaFrames(350);
        });
        _frontendApi=new(this,dispatcher);if(!FrontendBackend){if(!Environment.GetCommandLineArgs().Contains("--inspect-no-reservation"))Reservation=new();if(Reservation!=null)Reservation.Changed+=()=>dispatcher.TryEnqueue(()=>{Layout();_frontendApi?.Notify("windows");});Occupancy.Changed+=()=>dispatcher.TryEnqueue(Layout);}ApplyTheme(true);WeatherWindow.Render();MusicWindow.RenderTrack(null);WeatherCapsule.Refresh();
        if(Environment.GetCommandLineArgs().Contains("--inspect-spectrum-ipc")){InspectSpectrumIpc(dispatcher);return;}
        _timer=DispatcherQueue.GetForCurrentThread().CreateTimer();_timer.Interval=TimeSpan.FromMilliseconds(16);_timer.Tick+=Tick;_timer.Start();
        _watcher=new TaskbarWatcher(()=>{if(_layoutPending)return;_layoutPending=true;dispatcher.TryEnqueue(()=>{try{Layout();}finally{_layoutPending=false;}});},RestoreCapsuleLayers,FrontendBackend?null:RestoreShellTransitionLayers); if(Prefs.City==null){if(!FrontendBackend)OpenWeather();}else _=RefreshWeather();
        if(!FrontendBackend&&Environment.GetCommandLineArgs().Contains("--preview")){if(Environment.GetCommandLineArgs().Contains("--inspect-weather"))OpenWeather();else if(Environment.GetCommandLineArgs().Contains("--inspect-music"))OpenMusic();else OpenSettings();}
        if(Environment.GetCommandLineArgs().Contains("--inspect-release"))_=InspectRelease(dispatcher);
        if(Environment.GetCommandLineArgs().Contains("--inspect-glass")){SettingsWindow.KeepOpen=true;OpenSettings();}
        if(Environment.GetCommandLineArgs().Contains("--inspect-weather-polish"))InitializeVisualPolishPreview(false);
        if(Environment.GetCommandLineArgs().Contains("--inspect-lyric-library"))InitializeLyricLibraryPreview();
        if(Environment.GetCommandLineArgs().Contains("--inspect-media-polish"))InitializeVisualPolishPreview(true);
        var exportIndex=Array.IndexOf(Environment.GetCommandLineArgs(),"--inspect-export-diagnostics");
        if(exportIndex>=0&&exportIndex+1<Environment.GetCommandLineArgs().Length)_=InspectDiagnostics(Environment.GetCommandLineArgs()[exportIndex+1],dispatcher);
    }
    private async Task InspectDiagnostics(string path,DispatcherQueue dispatcher){try{await Diagnostics.Export(path,Diagnostics.Capture(this));}catch(Exception ex){Log("diagnostic-export",ex);}finally{dispatcher.TryEnqueue(Quit);}}
    private async Task InspectRelease(DispatcherQueue dispatcher){await Task.Delay(4500).ConfigureAwait(false);dispatcher.TryEnqueue(Quit);}
    private async Task InspectHoverLayout()
    {
        // A temporary, self-closing render probe; it never attaches to Explorer.
        Prefs.City=new("武清区",39.38,117.05);Prefs.Theme="Light";Prefs.GlassOpacity=.5;
        Forecast=JsonSerializer.Deserialize<Forecast>("""{"Temperature":9,"FeelsLike":6,"Code":-1,"Rain":0,"Hours":[],"Days":[],"Aqi":163,"AqiStandard":"CN AQI","AqiCategory":"中度污染","ConditionText":"霾","Updated":"2026-11-15T12:00:00"}""")!;
        ApplyTheme(true);WeatherHover.Render();
        var scale=Native.ReadTaskbar()?.Scale??1;
        Native.Place(WeatherHover,500,350,
            (int)Math.Round((HoverPreviewWindow.WeatherWidth+PopupShadow.Gutter*2)*scale),
            (int)Math.Round((HoverPreviewWindow.WeatherHeight+PopupShadow.Gutter*2)*scale));
        WeatherHover.ShowSurface(false,false);await Task.Delay(500);
        var root=WeatherHover.Root;var content=(Microsoft.UI.Xaml.Controls.Panel)WeatherHover.Body.Children[0];
        object Bounds(FrameworkElement e){var p=e.TransformToVisual(root).TransformPoint(new(0,0));var slot=Microsoft.UI.Xaml.Controls.Primitives.LayoutInformation.GetLayoutSlot(e);return new{left=p.X,right=p.X+e.ActualWidth,width=e.ActualWidth,desired=e.DesiredSize.Width,centre=p.X+e.ActualWidth/2,slotLeft=slot.X,slotWidth=slot.Width,alignment=e.HorizontalAlignment.ToString()};}
        IEnumerable<FrameworkElement> Descendants(DependencyObject parent){for(var i=0;i<Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);i++){var child=Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent,i);if(child is FrameworkElement element)yield return element;foreach(var nested in Descendants(child))yield return nested;}}
        var report=new{root=root.ActualWidth,body=Bounds(WeatherHover.Body),content=Bounds(content),top=Bounds((FrameworkElement)content.Children[0]),metrics=Bounds((FrameworkElement)content.Children[^1]),text=Descendants(content).OfType<Microsoft.UI.Xaml.Controls.TextBlock>().Select(t=>new{t.Text,bounds=Bounds(t)}).ToArray()};
        File.WriteAllText(Path.Combine(Preferences.DataPath,"hover-layout.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
        if(FrontendBackend&&!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LUMIBAR_DATA_DIR")))
        {
            foreach(var theme in new[]{"Light","Dark"})
            {
                Prefs.Theme=theme;
                ApplyTheme(true);
                await Task.Delay(100);
                WeatherHover.Render();
                await Task.Delay(250);
                var metrics=((Microsoft.UI.Xaml.Controls.Panel)WeatherHover.Body.Children[0]).Children[^1];
                var icons=Descendants(metrics).OfType<Microsoft.UI.Xaml.Controls.Viewbox>().ToArray();
                await CaptureInspectionImage(root,Path.Combine(Preferences.DataPath,"hover-"+theme+".png"));
                var strokes=icons.Select(v=>v.Child as Microsoft.UI.Xaml.Shapes.Path).ToArray();
                if(icons.Length!=3||icons.Any(v=>v.Width!=13||v.Height!=13)||
                    strokes.Any(p=>p?.Stroke==null||Math.Abs(p.StrokeThickness-1.6)>.001)||
                    Descendants(metrics).OfType<WeatherGlyph>().Any()||root.ActualTheme.ToString()!=theme)
                    throw new InvalidOperationException($"Expected three matching outline icons in {theme}, got {root.ActualTheme} and strokes {string.Join(", ",strokes.Select(p=>p?.StrokeThickness))}.");
            }
        }
        else await Task.Delay(30000);
        Quit();
    }
    private async Task InspectSurfaceCycle()
    {
        // Isolated compositor regression probe: no tray, shell hooks, native
        // reservation, media session or network service can start on this path.
        Trace("surface-probe","begin");ApplyTheme(true);
        for(var i=0;i<12;i++){
            foreach(var capsule in new[]{WeatherCapsule,MusicCapsule}){
                capsule.Root.RequestedTheme=i%4<2?ElementTheme.Light:ElementTheme.Dark;
                capsule.SetExtent(i%2==0?180:64,1.5);
                Native.Place(capsule,capsule==WeatherCapsule?400:740,400,i%2==0?300:126,89);
                Trace("surface-probe",$"show {i} {capsule.Title}");capsule.ShowSurface(false,false);
            }
            await Task.Delay(150);
            foreach(var capsule in new[]{WeatherCapsule,MusicCapsule}){
                capsule.HideImmediately();var revision=capsule.VisibilityRevision;capsule.HideImmediately();
                if(capsule.VisibilityRevision!=revision)throw new InvalidOperationException("Repeated hidden state changed surface lifetime");
            }
            await Task.Delay(150);
        }
        Trace("surface-probe","24 capsule reveals, light/dark, full/lite and idempotent hide");
        var animations=Prefs.Animations;
        Prefs.Animations=true;
        var popup=WeatherWindow;
        var backdrop=popup.SystemBackdrop;
        var hwnd=WinRT.Interop.WindowNative.GetWindowHandle(popup);
        try
        {
            popup.Render();
            Native.Place(popup,640,320,520,525);
            popup.ShowSurface(false,false);
            await Task.Delay(120);
            popup.HideSurface();
            await Task.Delay(30);
            popup.ShowSurface(false,false);
            var revision=popup.VisibilityRevision;
            await Task.Delay(650);
            if(!popup.IsOpen||popup.VisibilityRevision!=revision||!Native.IsWindowVisible(hwnd))
                throw new InvalidOperationException("An interrupted popup fade hid the reopened HWND");

            popup.HideSurface();
            popup.SystemBackdrop=null;
            var deadline=Environment.TickCount64+750;
            while(Native.IsWindowVisible(hwnd)&&Environment.TickCount64<deadline)await Task.Delay(20);
            if(popup.IsOpen||Native.IsWindowVisible(hwnd))
                throw new InvalidOperationException("Popup stayed visible after its glass target disconnected");
            Trace("surface-probe",$"popup reopen and disconnect passed; system animations={Ui.SystemAnimationsEnabled}");
        }
        finally
        {
            popup.HideImmediately();
            popup.SystemBackdrop=backdrop;
            Prefs.Animations=animations;
        }
        Trace("surface-probe","complete");
        Quit();
    }
    private DateTime _lastWarningRefresh;
    private LyricLibraryWindow? _lyricManager;

    internal IEnumerable<SurfaceWindow> AllSurfaceWindows()
    {
        foreach(var window in new SurfaceWindow?[]{WeatherWindow,MusicWindow,SettingsWindow,WeatherCapsule,MusicCapsule,WeatherHover,MusicHover})
            if(window!=null)yield return window;
    }

    internal FrameworkElement? LyricLibraryRoot=>_lyricManager?.Content as FrameworkElement;
    internal bool LyricLibraryIsForeground=>_lyricManager is {IsOpen:true} library&&Native.ForegroundWithin(library);
    private long _lastLibraryUpdate;
    private CancellationTokenSource? _warningRequest;
    internal WeatherRequestIdentity WeatherIdentity(City city) =>
        WeatherRequestIdentity.From(city,Prefs.WeatherProvider,Prefs.WeatherProxyUrl);
    private async Task RefreshWarnings()
    {
        if(_warningRequest!=null||Prefs.City is not {} city)return;
        var identity=WeatherIdentity(city);
        if(identity.ProxyUrl is not {} proxyUrl)return;
        using var request=new CancellationTokenSource();
        _warningRequest=request;_lastWarningRefresh=DateTime.UtcNow;
        var generation=_weatherGeneration;
        var forecast=Forecast;
        try
        {
            var alerts=await WeatherProxyClient.Alerts(city,proxyUrl,request.Token);
            if(Exiting||request.IsCancellationRequested||generation!=_weatherGeneration||
                Prefs.City is not {} selected||WeatherIdentity(selected)!=identity||
                !ReferenceEquals(Forecast,forecast)||forecast?.Source!="和风天气")return;
            // An explicit empty list is a successful all-clear. Keep the observation time.
            Forecast=forecast with{Alerts=alerts};
            Weather.SaveCache(identity,Forecast);
            WeatherWindow.Render();
            _frontendApi?.Notify("weather");
        }
        catch(OperationCanceledException) when(request.IsCancellationRequested){}
        catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidDataException or InvalidOperationException){Trace("weather-alerts","refresh unavailable; keeping unexpired alerts");}
        finally{if(ReferenceEquals(_warningRequest,request))_warningRequest=null;}
    }
    internal void ReloadWeatherProvider()
    {
        _weatherGeneration++;
        _weatherBusy=false;
        _warningRequest?.Cancel();
        _weatherSchedule.Invalidate();
        Forecast=Prefs.City is {} city?Weather.Cached(WeatherIdentity(city),city):null;
        WeatherWindow.Render();WeatherCapsule.Refresh();if(WeatherHover.IsOpen)WeatherHover.Render();
        _=RefreshWeather();
    }
    private void DisplayChanged(bool awake)
    {
        if(Exiting||_displayAwake==awake)return;
        _displayAwake=awake;
        MusicCapsule.SetDisplayAwake(awake);WeatherCapsule.SetDisplayAwake(awake);
        if(_timer!=null)_timer.Interval=TimeSpan.FromMilliseconds(awake?16:250);
        if(awake){_lastMedia=default;_lastLayout=default;_lastLibraryUpdate=0;}
        Trace("display",awake?"resumed":"idle");
    }
    private async void Tick(DispatcherQueueTimer timer,object args)
    {
        try{
            GlassDiagnostics.Report();
            if(Environment.TickCount64-_lastRendererCheck>=250){_lastRendererCheck=Environment.TickCount64;CheckRenderer();CheckPluginMenus();SettingsWindow.UpdatePluginStatus();}
            // Flyout transitions, chart movement, and shell z-order recovery run on
            // independent clocks. A static settings or weather page needs no 60 Hz loop.
            var interval=TimeSpan.FromMilliseconds(FramePacing.Interval(_displayAwake,Track?.Playing==true,
                MusicHover.IsOpen||WeatherHover.IsOpen||MusicCapsule.Fading,SettingsWindow.NeedsPreviewFrames,
                MusicWindow.IsOpen||_lyricManager is {IsOpen:true,IsMinimized:false},_settleUntil>Environment.TickCount64));
            if(timer.Interval!=interval)timer.Interval=interval;
            RestoreCapsuleLayers();
            WeatherHover.CheckPointer();MusicHover.CheckPointer();
            var now=DateTime.UtcNow;if(!FrontendBackend&&Prefs.AutoLocateCity&&!LocationBusy&&(now-_lastLocation).TotalMinutes>=15)_=UseSystemLocation(automaticRefresh:true);if((now-_lastLayout).TotalMilliseconds>500){_lastLayout=now;ExpireWeatherAlerts();Layout();}
            if((now-_lastTheme).TotalSeconds>2){_lastTheme=now;ApplyTheme();}
            if((now-_lastAudio).TotalSeconds>5){_lastAudio=now;if(Track?.Playing==true&&Prefs.Spectrum)Spectrum.EnsureDevice();else Spectrum.Stop();}
            if(_displayAwake)
            {
                MusicCapsule.UpdateLyrics();
                var shared=Track?.Playing==true&&Prefs.Spectrum&&MusicWindow.IsOpen&&MusicCapsule.IsOpen&&!MusicCapsule.IsLite
                    ?Spectrum.DisplayLevels():null;
                MusicCapsule.UpdateSpectrum(shared);MusicWindow.UpdateSpectrum(shared);
                if(SettingsWindow.IsOpen)SettingsWindow.UpdatePreview();
                if(MusicWindow.IsOpen&&(Track?.Playing==true||Prefs.HdrLyricHighlights&&Prefs.KaraokeHighlight))MusicWindow.UpdatePosition();
                if(_lyricManager is {IsOpen:true,IsMinimized:false} library)
                {
                    var tick=Environment.TickCount64;
                    if(tick-_lastLibraryUpdate>=80)
                    {
                        _lastLibraryUpdate=tick;
                        library.UpdatePlayback();
                    }
                    else library.UpdateKaraokeFrame();
                }
            }
            var mediaInterval=(_missingSince!=default||Media.IsTimelineSettling) ? .35 : Track?.Playing==true ? .9 : Track==null ? 1.8 : 4;
            if(!_mediaBusy&&(now-_lastMedia).TotalSeconds>mediaInterval){_mediaBusy=true;_lastMedia=now;try{await ReadMedia();}catch(Exception ex){Log("media",ex);}finally{_mediaBusy=false;}}
            if(Prefs.City!=null&&!_weatherBusy&&_weatherSchedule.IsDue(DateTimeOffset.UtcNow))_=RefreshWeather();
            if(!_weatherBusy&&_warningRequest==null&&Prefs.WeatherProvider=="Auto"&&Forecast?.Source=="和风天气"&&(now-_lastWarningRefresh).TotalMinutes>=5)_=RefreshWarnings();
        }catch(Exception ex){Log("tick",ex);}
    }
    private void WakeMediaFrames(int durationMs)
    {
        if(_timer==null||!_displayAwake||Exiting)return;
        _settleUntil=Math.Max(_settleUntil,Environment.TickCount64+durationMs);
        if(_timer.Interval.TotalMilliseconds>16)_timer.Interval=TimeSpan.FromMilliseconds(16);
    }
    private async Task ReadMedia()
    {
        var current=await Media.Read();if(Exiting)return;
        if(current==null){
            if(Track==null){_missingSince=default;return;}
            if(_missingSince==default)_missingSince=DateTime.UtcNow;
            if((DateTime.UtcNow-_missingSince).TotalSeconds<1.3)return;
            _missingSince=default;Track=null;Lines=[];MusicHover.Cancel();LyricsStatus="播放一首歌，歌词会显示在这里";CancelLyricsLoad();MusicWindow.RenderTrack(null);MusicCapsule.SetPresent(false);Spectrum.Stop();_frontendApi?.Notify("media");
            return;
        }
        var previous=Track;
        _=Lyrics.RememberArtwork(current);
        var changed=previous?.Key!=current.Key;
        var kindChanged=previous?.Kind!=current.Kind||previous?.BrowserSite!=current.BrowserSite;
        var verificationChanged=previous?.TimelineVerified!=current.TimelineVerified;
        var keepTextPreview=changed&&!kindChanged&&previous is {Duration:<=0}&&current.Duration>0&&
            previous.Title==current.Title&&previous.Artist==current.Artist&&previous.Album==current.Album&&previous.Source==current.Source&&
            LyricsStatus.StartsWith("文本预览",StringComparison.Ordinal)&&Lines.Count>0;
        _missingSince=default;var artworkChanged=!ReferenceEquals(previous?.Cover,current.Cover);var playbackChanged=previous?.Playing!=current.Playing;var notify=changed||kindChanged||artworkChanged||playbackChanged||previous?.PlaybackRate!=current.PlaybackRate||previous?.Controls!=current.Controls||previous?.ShuffleEnabled!=current.ShuffleEnabled||previous?.RepeatMode!=current.RepeatMode||!current.Playing&&Math.Abs((previous?.Position??0)-current.Position)>.5;Track=current;if(notify)_frontendApi?.Notify("media");
        if(changed)
        {
            var started=System.Diagnostics.Stopwatch.GetTimestamp();
            if(!keepTextPreview){Lines=[];LyricsStatus="正在读取歌词…";}
            MediaStatus="";MusicWindow.RenderTrack(current,keepTextPreview);
            var elapsed=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if(elapsed>=150)Trace("media-latency",$"music detail update {elapsed:F1}ms");
        }
        else if(artworkChanged)MusicWindow.RenderArtwork(current);
        if(changed||kindChanged||verificationChanged)
        {
            var started=System.Diagnostics.Stopwatch.GetTimestamp();
            _=LoadLyrics(keepTextPreview);
            var elapsed=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if(elapsed>=150)Trace("media-latency",$"lyric setup before async wait {elapsed:F1}ms");
        }
        if(notify){MusicCapsule.Refresh();MusicWindow.UpdatePlayback();if(MusicHover.IsOpen)MusicHover.Render();SettingsWindow.ApplyPreview();}
        if(playbackChanged){WakeMediaFrames(1300);MusicWindow.UpdatePlayback();if(current.Playing&&Prefs.Spectrum)Spectrum.EnsureDevice();else Spectrum.Stop();}
        MusicCapsule.SetPresent(Prefs.ShowMusic&&!ExternalRendererActive&&!FrontendBackend);MusicWindow.UpdatePosition();
    }
    internal async Task<bool> ResumeManualChoice(Track track)
    {
        if(!track.BeganWithoutClock||!track.TimelineVerified||track.Duration<=30||track.Kind==PlaybackKind.Video||
           MediaRules.BrowserLyricsBlocked(track.Source,track.Kind,Prefs.StrictBrowserLyrics,track.BrowserSite))return false;
        var oldKey=MediaRules.TrackKey(track.Source,track.Title,track.Artist,track.Album,0);
        var verified=new LyricLibraryEntry(track.Key,track.Title,track.Artist,track.Album,track.Source,track.Duration,
            DateTimeOffset.UtcNow,TimelineVerified:true,ConfirmedBrowserMusic:track.BrowserSite==BrowserMediaSite.Music);
        var protect=OffsetFor(track.Key)!=0;
        try
        {
            var recentOffset=_provisionalOffset==(oldKey,track.SessionStart)&&OffsetFor(oldKey)!=0;
            if(!await Task.Run(()=>Lyrics.Library.PromoteChoice(verified,track.SessionStart,protect,recentOffset,
                error=>Log("lyrics continuation archive",error))))return false;
            if(OffsetFor(track.Key)==0&&Prefs.LyricsOffsets.Remove(oldKey,out var offset))
            {
                TrackLyricTiming.Set(Prefs.LyricsOffsets,track.Key,offset);
                NoteOffset(track.Key);_provisionalOffset=null;
                PersistSettings();
            }
            _lyricManager?.LibraryChanged();
            return true;
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {Log("lyrics continuation",ex);return false;}
    }
    internal bool LyricsMatching {get;private set;}
    internal bool WaitingForLyrics=>LyricsMatching||(_lyricsCts!=null&&Lines.Count==0);
    private readonly CancellationTokenSource _shutdownCancellation=new();
    internal CancellationToken ShutdownCancellation=>_shutdownCancellation.Token;

    internal async Task LoadLyrics(bool keepTextPreview=false)
    {
        CancelLyricsLoad();
        var track=Track;
        if(track==null)return;
        using var request=new CancellationTokenSource();
        _lyricsCts=request;
        var token=request.Token;
        var browserBlocked=MediaRules.BrowserLyricsBlocked(track.Source,track.Kind,Prefs.StrictBrowserLyrics,track.BrowserSite);
        var allowOnline=Prefs.AutoLyrics&&track.Kind!=PlaybackKind.Video&&!browserBlocked;
        bool CanPublish()=>!Exiting&&!token.IsCancellationRequested&&ReferenceEquals(_lyricsCts,request)&&Track?.Key==track.Key;
        try
        {
            LyricsMatching=allowOnline;
            if(!keepTextPreview)
            {
                Lines=[];
                LyricsStatus=allowOnline?"正在匹配歌词…":"正在读取本地歌词…";
            }
            if(!keepTextPreview){MusicWindow.RenderLyrics();_frontendApi?.Notify("lyrics");}
            if(!browserBlocked&&track.BeganWithoutClock)
            {
                await ResumeManualChoice(track);
                if(!CanPublish())return;
            }
            void Preview(List<LyricLine> lines,string status)
            {
                if(!CanPublish()||lines.Count==0)return;
                PublishLyrics(lines,status);
                keepTextPreview=true;
            }
            var result=await Lyrics.Get(track,token,allowOnline,browserBlocked,Prefs.AutoWordLyrics,onPreview:Preview);
            if(!CanPublish())return;
            if(allowOnline&&result.status==LyricsService.SourcesTemporarilyUnavailable)
            {
                if(!keepTextPreview)
                {
                    LyricsStatus="歌词来源暂未响应，正在重试…";
                    MusicWindow.RenderLyrics();_frontendApi?.Notify("lyrics");
                }
                await Task.Delay(TimeSpan.FromSeconds(2),token);
                result=await Lyrics.Get(track,token,allowOnline,browserBlocked,Prefs.AutoWordLyrics,onPreview:Preview);
                if(!CanPublish())return;
                if(keepTextPreview&&result.lines.Count==0&&result.status==LyricsService.SourcesTemporarilyUnavailable)
                    return;
            }
            PublishLyrics(result.lines,result.status);
            if(allowOnline&&track.TimelineVerified&&CanPublish()&&Lyrics.Pending(track.Key)==null&&await Lyrics.UpgradeOnlineLyrics(track.Key,Prefs.AutoWordLyrics,token,
                preserveTiming:CurrentLyricsOffset!=0) is {} upgraded&&CanPublish())
                PublishLyrics(upgraded.Lines!.ToList(),upgraded.Source!);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception ex)
        {
            Log("lyrics",ex);
            if(CanPublish()&&Lines.Count==0)PublishLyrics([],LyricsService.LoadFailure);
        }
        finally
        {
            if(ReferenceEquals(_lyricsCts,request)){_lyricsCts=null;LyricsMatching=false;}
        }
    }

    private const string LyricSaveError="歌词仍未保存，请检查存储空间和文件权限。";
    internal async Task RetryLyricSave()
    {
        if(Track is not {} track||Lyrics.Pending(track.Key) is not {} pending)return;
        try
        {
            if(MediaStatus==LyricSaveError)MediaStatus="";
            await Task.Run(()=>pending.Retry(Lyrics.Library));
            Lyrics.Forget(pending);
            _lyricManager?.LibraryChanged();
        }
        catch(LyricLibraryConflictException)
        {
            Lyrics.Forget(pending);
            if(!Exiting&&Track?.Key==track.Key)await LoadLyrics();
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log("lyrics retry",ex);
            if(!Exiting&&Track?.Key==track.Key)MediaStatus=LyricSaveError;
        }
        if(!Exiting&&Track?.Key==track.Key)MusicWindow.UpdatePlayback();
    }

    private void CancelLyricsLoad()
    {
        var previous=_lyricsCts;
        _lyricsCts=null;LyricsMatching=false;
        previous?.Cancel();
        // The async operation owns its source until every linked child has stopped.
    }

    internal async Task ImportLyricsDocument(string key,string text,bool ttml)
    {
        if(Exiting||Track is not {} track||!StringComparer.Ordinal.Equals(track.Key,key))
            throw new InvalidOperationException("歌曲已切换，请重新打开歌词导入。");
        var imported=await Lyrics.Import(track,text,ttml);
        if(Exiting||Track?.Key!=key||!ReferenceEquals(Lyrics.Library.Find(key),imported))return;
        CancelLyricsLoad();
        if(Lyrics.Pending(key) is {} pending)Lyrics.Forget(pending);
        PublishLyrics(imported.Lines!.ToList(),imported.Source!);
    }

    private void PublishLyrics(List<LyricLine> lines,string status)
    {
        LyricsMatching=false;
        Lines=lines;LyricsStatus=status;
        if(Lyrics.Pending(Track?.Key)!=null)_lyricManager?.NotifyUnsaved();
        else if(MediaStatus==LyricSaveError)MediaStatus="";
        MusicCapsule.UpdateLyrics();MusicWindow.RenderLyrics();_frontendApi?.Notify("lyrics");_lyricManager?.LibraryChanged();
    }

    internal bool WeatherUpdating=>WeatherStatus.StartsWith("正在更新",StringComparison.Ordinal);
    internal async Task RefreshWeather()
    {
        var city=Prefs.City;if(city==null||Exiting||_weatherBusy&&_activeWeatherGeneration==_weatherGeneration)return;
        var generation=_weatherGeneration;_activeWeatherGeneration=generation;_weatherBusy=true;
        try
        {
            var identity=WeatherIdentity(city);
            _warningRequest?.Cancel();
            var firstRead=Forecast==null;
            if(firstRead)Forecast=Weather.Cached(identity,city);
            WeatherStatus="正在更新…";
            if(firstRead&&Forecast!=null)WeatherWindow.Render();
            else WeatherWindow.UpdateStatus();
            SettingsWindow.UpdateWeatherStatus();
            if(firstRead)
            {
                WeatherCapsule.Refresh();
                if(WeatherHover.IsOpen)WeatherHover.Render();
                if(Forecast!=null)Layout();
            }
            _frontendApi?.Notify("weather");
            var request=await _weatherRequests.Run($"{generation}/{identity.Key}",ct=>Weather.Get(city,identity,ct));
            if(!Exiting&&generation==_weatherGeneration&&Prefs.City is {} selected&&WeatherIdentity(selected)==identity&&request.Version==_weatherRequests.Version)
            {var incoming=WeatherAlerts.MergeSnapshot(request.Value,Forecast,DateTimeOffset.UtcNow);Forecast=incoming;Weather.SaveCache(identity,incoming);_lastWarningRefresh=DateTime.UtcNow;WeatherStatus=$"上次更新：{Forecast.Updated:HH:mm}";_weatherSchedule.Success(DateTimeOffset.UtcNow,Prefs.WeatherRefreshMinutes);}
        }
        catch(OperationCanceledException) when(Exiting||generation!=_weatherGeneration){}
        catch(Exception ex)
        {
            Log("weather",ex);if(!Exiting&&generation==_weatherGeneration){_weatherSchedule.Failure(DateTimeOffset.UtcNow);WeatherStatus=Forecast==null?"天气暂时无法更新，稍后自动重试":$"更新失败 · 保留 {Forecast.Updated:MM-dd HH:mm} 的天气";}
        }
        finally{if(generation==_weatherGeneration){_weatherBusy=false;if(!Exiting){WeatherWindow.Render();WeatherCapsule.Refresh();SettingsWindow.ApplyPreview();if(WeatherHover.IsOpen)WeatherHover.Render();Layout();if(WeatherWindow.IsOpen)PositionFlyout(WeatherWindow,WeatherWindow.PreferredWidth,WeatherWindow.PreferredHeight());_frontendApi?.Notify("weather");}}}
    }
    internal void SelectCity(City city,bool automatic=false)
    {
        if(!automatic)
        {
            // Confirming the current saved city also cancels a pending location
            // switch. Keep its existing forecast and any refresh already in flight.
            var same=!Prefs.AutoLocateCity&&SavedCities.Same(Prefs.City,city);
            if(same&&!LocationBusy&&LocationStatus.Length==0)return;
            CancelLocationRequest();
            if(same)
            {
                WeatherWindow.Render();_frontendApi?.Notify("weather");
                return;
            }
        }
        else
        {
            if(Prefs.AutoLocateCity&&Forecast!=null&&Prefs.City is {} previous&&SavedCities.Same(previous,city))
            {LocatedCity=previous;return;}
            LocatedCity=city;
        }
        SavedCities.Select(Prefs,city,automatic);
        _weatherGeneration++;_weatherSchedule.Invalidate();
        Forecast=Weather.Cached(WeatherIdentity(city),city);
        WeatherStatus="正在更新…";PersistSettings();
        WeatherWindow.Render();WeatherCapsule.Refresh();
        if(WeatherHover.IsOpen)WeatherHover.Render();
        _=RefreshWeather();
    }
    internal string Temperature(double value){var rounded=Math.Round(Prefs.Fahrenheit?value*1.8+32:value);return $"{(rounded==0?0:rounded):0}°";}
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,long> _offsetChanges=new(StringComparer.Ordinal);
    private (string Key,DateTimeOffset Session)? _provisionalOffset;
    private void NoteOffset(string key)
    {
        _offsetChanges.AddOrUpdate(key,1,static (_,old)=>old+1);
        if(Track is {Duration:<=0} current&&current.Key==key)_provisionalOffset=(key,current.SessionStart);
    }
    internal long OffsetRevision(string key)=>_offsetChanges.GetValueOrDefault(key);
    internal double OffsetFor(string key)=>TrackLyricTiming.Get(Prefs.LyricsOffsets,key);
    internal double CurrentLyricsOffset=>TrackLyricTiming.Get(Prefs.LyricsOffsets,Track?.Key);
    internal bool SetLyricsOffset(double seconds,string? expectedKey)=>
        Track!=null&&Track.Key==expectedKey&&SaveLyricsOffset(expectedKey,seconds);

    internal bool ResetSavedLyricsOffset(string key)=>SaveLyricsOffset(key,0);

    private bool SaveLyricsOffset(string? key,double seconds)
    {
        if(!TrackLyricTiming.Set(Prefs.LyricsOffsets,key,seconds))return false;
        NoteOffset(key!);
        PersistSettings();RefreshLyricTimingViews();return true;
    }
    internal bool LocationBusy;internal string LocationStatus="";private DateTime _lastLocation;private int _locationRequest;private CancellationTokenSource? _locationCts;
    private void CancelLocationRequest()
    {
        ++_locationRequest;
        _locationCts?.Cancel();
        LocationBusy=false;LocationStatus="";
    }
    internal void DisableAutoLocation(){CancelLocationRequest();Prefs.AutoLocateCity=false;Save();WeatherWindow.Render();}
    internal async Task<City?> UseSystemLocation(CancellationToken cancellation=default,bool automaticRefresh=false)
    {
        if(LocationBusy||Exiting)return null;
        var request=++_locationRequest;
        var previousStatus=LocationStatus;
        CancellationTokenSource? source=null;
        try
        {
            _locationCts?.Cancel();
            _locationCts=source=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            LocationBusy=true;_lastLocation=DateTime.UtcNow;
            if(!automaticRefresh)LocationStatus="正在读取系统位置…";
            WeatherWindow.Render();
            if(Prefs.City==null){WeatherCapsule.Refresh();if(WeatherHover.IsOpen)WeatherHover.Render();}
            var city=await Weather.Locate(source.Token,automaticRefresh?Prefs.City:null);
            if(!Exiting&&request==_locationRequest&&!source.IsCancellationRequested){LocationStatus="";SelectCity(city,true);return city;}
        }
        catch(OperationCanceledException) when(source?.IsCancellationRequested==true){if(request==_locationRequest)LocationStatus=previousStatus;}
        catch(LocationPermissionException ex)
        {
            if(request==_locationRequest&&!Exiting)
            {
                LocationStatus=ex.Message;
            }
        }
        catch(Exception ex){if(!Exiting&&request==_locationRequest){LocationStatus="系统暂时无法定位，可选择已保存城市。";Log("location",ex);}}
        finally
        {
            if(request==_locationRequest)
            {
                LocationBusy=false;
                if(!Exiting)
                {
                    WeatherWindow.Render();
                    if(Prefs.City==null){WeatherCapsule.Refresh();if(WeatherHover.IsOpen)WeatherHover.Render();}
                    _frontendApi?.Notify("weather");
                }
            }
            if(ReferenceEquals(_locationCts,source))_locationCts=null;
            source?.Dispose();
        }
        return null;
    }
    internal void RemoveSavedCity(City city)
    {
        Prefs.Favorites.RemoveAll(c=>SavedCities.Same(c,city));
        if(SavedCities.Same(Prefs.City,city)&&!Prefs.AutoLocateCity)
        {
            Prefs.City=null;Forecast=null;++_weatherGeneration;_weatherRequests.Cancel();_warningRequest?.Cancel();_weatherBusy=false;_weatherSchedule.Invalidate();
            if(Prefs.Favorites.FirstOrDefault() is {} next){SelectCity(next);return;}
            WeatherStatus="选择一个城市，开始查看天气";
        }
        Save();WeatherWindow.Render();
    }
    internal void Save(bool persist=true)
    {
        if(persist)PersistSettings();
        RefreshAccent();
        var fontChanged=false;
        foreach(var window in AllSurfaceWindows())fontChanged|=window.ApplyFont();
        ApplyTheme();
        if(fontChanged)_lyricManager?.ApplyTheme();
        if(!Prefs.HdrLyricHighlights||!Prefs.KaraokeHighlight)
        {
            MusicWindow.LyricDisplay.Reset();MusicCapsule.LyricDisplay.Reset();
        }
        if(MusicWindow.IsOpen)MusicWindow.UpdatePosition();
        if(_previewedGlassDensity!=Prefs.GlassOpacity)PreviewGlass();
        WeatherCapsule.Refresh();MusicCapsule.Refresh();MusicWindow.ApplyGlow();WeatherWindow.ApplyEffects();
        SettingsWindow.ApplyPreview();
        if(WeatherHover.IsOpen)WeatherHover.Render();
        if(MusicHover.IsOpen)MusicHover.Render();
        if(Prefs.Spectrum&&Track?.Playing==true)Spectrum.EnsureDevice();else Spectrum.Stop();
        Layout();SettingsWindow.UpdateTaskbarLayoutStatus();_frontendApi?.Notify("settings");
    }
    internal void OnExternalSettingsSaved(string? timingKey)
    {
        if(timingKey!=null)NoteOffset(timingKey);
        if(!SettingsUnsaved)return;
        SettingsUnsaved=false;
        SettingsWindow.UpdateSaveStatus();MusicWindow.UpdatePlayback();_lyricManager?.SettingsSaveChanged();
    }
    internal bool SettingsUnsaved {get;private set;}
    internal bool PersistSettings(bool rollbackOnFailure=false)
    {
        var previous=SettingsUnsaved;
        try{Prefs.Save();SettingsUnsaved=false;return true;}
        catch(Exception ex){Log("settings",ex);if(!rollbackOnFailure)SettingsUnsaved=true;return false;}
        finally
        {
            if(previous!=SettingsUnsaved&&!Exiting)
            {
                SettingsWindow?.UpdateSaveStatus();
                MusicWindow?.UpdatePlayback();
                _lyricManager?.SettingsSaveChanged();
            }
            _frontendApi?.Notify("settings");
        }
    }
    private double? _previewedGlassDensity;
    internal void PreviewGlass()
    {
        _previewedGlassDensity=Prefs.GlassOpacity;
        GlassDiagnostics.Preview();
        foreach(var window in AllSurfaceWindows())window.RefreshGlass();
        _lyricManager?.ApplyGlass();
        SettingsWindow.RefreshPreviewGlass();
    }
    internal void SetAccent(string id){id=AccentPalettes.Normalize(id);if(Prefs.AccentColor==id)return;Prefs.AccentColor=id;PersistSettings();RefreshAccent();}
    internal void RefreshAccent(){if(AccentTheme.Apply(Prefs.AccentColor,Ui.MotionEnabled)){SettingsWindow.RefreshGlass();SettingsWindow.ApplyPreview();_lyricManager?.ApplyTheme();}SettingsWindow.UpdateAccentSelection();_frontendApi?.Notify("appearance");}
    internal void PreviewSettings(){PreviewGlass();WeatherCapsule.Refresh();MusicCapsule.Refresh();MusicWindow.ApplyGlow();WeatherWindow.ApplyEffects();SettingsWindow.ApplyPreview();if(WeatherHover.IsOpen)WeatherHover.Render();if(MusicHover.IsOpen)MusicHover.Render();Layout();}
    private void ApplyTheme(bool force=false)
    {
        using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        var appLight=(int?)key?.GetValue("AppsUseLightTheme")!=0;var taskLight=(int?)key?.GetValue("SystemUsesLightTheme")!=0;
        var highContrast=AccessibilityMode.HighContrast;
        var signature=$"{Prefs.Theme}/{appLight}/{taskLight}/{Prefs.Glow}/{Prefs.CoverGlow}/{highContrast}";if(!force&&signature==_theme)return;_theme=signature;
        foreach(var win in AllSurfaceWindows()){
            var light=Prefs.Theme=="Light"||Prefs.Theme=="System"&&(win is CapsuleWindow or HoverPreviewWindow?taskLight:appLight);
            win.SetSurfaceTheme(light?ElementTheme.Light:ElementTheme.Dark);
            win.LightHost.Visibility=highContrast?Visibility.Collapsed:Visibility.Visible;
        }
        _lyricManager?.ApplyTheme();
        MusicWindow.ApplyGlow();MusicCapsule.ApplyGlow();_frontendApi?.Notify("appearance");
    }
    private void ExpireWeatherAlerts()
    {
        if(Forecast?.Alerts is not {Count:>0} alerts)return;
        var active=WeatherAlerts.Current(alerts,DateTimeOffset.UtcNow);
        if(active.SequenceEqual(alerts))return;
        Forecast=Forecast with{Alerts=active.ToList()};WeatherWindow.Render();_frontendApi?.Notify("weather");
    }
    private readonly TaskbarSlotContinuity _slotContinuity=new();
    private string? _lastLayoutTrace;
    private bool _activeDockLeft;
    internal bool ActiveDockLeft=>_activeDockLeft;
    private void UpdateReservationCapsules(TaskbarReservation reservation)
    {
        if(RendererLeases.Current is {Active:true} external)
            reservation.SetCapsules((nint)external.MusicHwnd,(nint)external.WeatherHwnd,external.Pid);
        else
            reservation.SetCapsules(WinRT.Interop.WindowNative.GetWindowHandle(MusicCapsule),
                WinRT.Interop.WindowNative.GetWindowHandle(WeatherCapsule),Environment.ProcessId);
    }
    private void Layout()
    {
        if(FrontendBackend||Exiting)return;
        var a=Native.ReadTaskbar(Occupancy);
        if(a==null)
        {
            SetSlots(new(new(null,"hidden"),new(null,"hidden"),"unavailable"),TaskbarState.Unavailable);
            if(RendererLeases.Current is {} missing)RendererWindows.Hide(missing);
            return;
        }
        var preferLeft=Prefs.TaskbarPosition=="Left";
        var reservation=Reservation?.Snapshot;var bar=new ScreenRect(a.Bar.Left,a.Bar.Top,a.Bar.Right,a.Bar.Bottom);
        var hasCapsules=Prefs.ShowWeather||Prefs.ShowMusic&&(Track!=null||MusicCapsule.Fading);
        var slot=_slotContinuity.Resolve(bar,a.Scale,a.ExplorerPid,hasCapsules&&reservation?.ExplorerPid==a.ExplorerPid&&reservation.Reserved?reservation.Slot:null,hasCapsules?reservation?.Status??"unavailable":"disabled",a.AutoHide,Environment.TickCount64);
        if(a.AutoHide&&!a.Visible&&Reservation!=null){
            var warmSizes=RendererLeases.Current?.Sizes;var warmScale=a.Scale;
            var warmWeather=Prefs.ShowWeather?(int)Math.Ceiling((warmSizes?.WeatherFullDip??WeatherCapsule.PreferredWeatherWidth(false))*warmScale):0;
            var warmMusic=Track!=null&&Prefs.ShowMusic?(int)Math.Ceiling((warmSizes?.MusicFullDip??Prefs.MusicWidth)*warmScale):0;
            var warmGap=(int)Math.Ceiling((warmSizes?.GapDip??Prefs.Gap)*warmScale);
            if(ActivePlacement?.Lite==true){warmWeather=warmWeather>0?(int)Math.Ceiling((warmSizes?.WeatherLiteDip??WeatherCapsule.PreferredWeatherWidth(true))*warmScale):0;warmMusic=warmMusic>0?(int)Math.Ceiling((warmSizes?.MusicLiteDip??48)*warmScale):0;}
            UpdateReservationCapsules(Reservation);
            Reservation.SetWidth((_activeDockLeft||preferLeft)?0:(warmWeather+warmMusic+(warmWeather>0&&warmMusic>0?warmGap:0)+(warmWeather+warmMusic>0?2*warmGap:0))/warmScale);
        }
        var hidden=!a.Visible||Prefs.HideInFullscreen&&Native.ForegroundCoversTaskbar(a);
        if(hidden)
        {
            WeatherHover.Cancel();MusicHover.Cancel();
            _capsuleMotion.Forget(WeatherCapsule);_capsuleMotion.Forget(MusicCapsule);
            if(a.AutoHide&&!a.Visible){WeatherCapsule.HideImmediately();MusicCapsule.HideImmediately();}
            else{WeatherCapsule.HideSurface();MusicCapsule.HideSurface();}
            var reason=a.Visible?TaskbarState.Fullscreen:a.AutoHide?TaskbarState.AutoHidden:TaskbarState.BarHidden;
            SetSlots(new(new(null,"hidden"),new(null,"hidden"),"hidden"),reason);
            if(RendererLeases.Current is {} invisible)RendererWindows.Hide(invisible);
            return;
        }
        var sizes=RendererLeases.Current?.Sizes;var scale=a.Scale;int ww=Prefs.ShowWeather?(int)Math.Ceiling((sizes?.WeatherFullDip??WeatherCapsule.PreferredWeatherWidth(false))*scale):0,mw=(Track!=null||(!ExternalRendererActive&&MusicCapsule.Fading))&&Prefs.ShowMusic?(int)Math.Ceiling((sizes?.MusicFullDip??Prefs.MusicWidth)*scale):0,gap=(int)Math.Ceiling((sizes?.GapDip??Prefs.Gap)*scale);
        var plan=_reservedLayout.CalculateResolved(bar,a.GeometryVerified?a.Left:a.Right,a.Right,a.GeometryVerified?a.LeftZoneStart:bar.Left,a.GeometryVerified?a.LeftZoneEnd:bar.Left,slot,scale,ww,mw,gap,reservation?.ExplorerPid==a.ExplorerPid&&reservation.Compatible,preferLeft,sizes?.WeatherLiteDip??WeatherCapsule.PreferredWeatherWidth(true),sizes?.MusicLiteDip??48,a.GeometryVerified,a.ExplorerPid);
        var dockLeft=plan.DockLeft;_activeDockLeft=dockLeft;
        var dockMode=dockLeft?(preferLeft?"left":"left-fallback"):(preferLeft?"right-fallback":"right");
        var layoutTrace=$"dock={dockMode}; geometry={a.GeometryStatus}; explorer={a.ExplorerPid}; bridge={reservation?.Status}; lite={plan.Capsules.Lite}; hiddenNoSpace={plan.Elevated}; right={plan.Right}";
        if(layoutTrace!=_lastLayoutTrace){_lastLayoutTrace=layoutTrace;Trace("taskbar-layout",layoutTrace);}
        if(Reservation!=null)UpdateReservationCapsules(Reservation);
        Reservation?.SetWidth(plan.ReserveDip);
        if(!dockLeft&&a.AutoHide&&plan.Elevated&&!WeatherCapsule.IsOpen&&!MusicCapsule.IsOpen&&reservation?.Status is "starting" or "waiting-for-release" or "connecting" or "ready")
        {
            SetSlots(new(new(null,"hidden"),new(null,"hidden"),"hidden"),TaskbarState.Waiting);
            return;
        }
        var layout=plan.Capsules;var height=Math.Min((int)Math.Ceiling((sizes?.HeightDip??34)*scale),a.Bar.Height-4);
        if(ExternalRendererActive&&plan.Elevated){RestoreBuiltinRenderer("reservation_lost");return;}
        // Never float capsules above the taskbar or draw over application buttons when neither side has space.
        if(plan.Elevated)
        {
            WeatherHover.Cancel();MusicHover.Cancel();
            _capsuleMotion.Forget(WeatherCapsule);_capsuleMotion.Forget(MusicCapsule);
            WeatherCapsule.HideSurface();MusicCapsule.HideSurface();
            SetSlots(new(new(null,"hidden"),new(null,"hidden"),"hidden"),plan.DisplayState(a.GeometryVerified));
            ActivePlacement=layout;
            return;
        }
        var slots=SlotPlanner.Calculate(bar,plan.Right,gap,height,layout with{RequiresReservation=false},true,(int)Math.Round(CapsuleGeometry.TaskbarVerticalOffset*scale),dockLeft);
        ActivePlacement=layout;
        SetSlots(slots,plan.DisplayState(a.GeometryVerified));
        if(ExternalRendererActive){var external=RendererLeases.Current!;if(slots.MusicSlot?.Rect==null)Native.ShowWindow((nint)external.MusicHwnd,0);if(slots.WeatherSlot?.Rect==null)Native.ShowWindow((nint)external.WeatherHwnd,0);return;}
        WeatherCapsule.SetLite(layout.Lite);MusicCapsule.SetLite(layout.Lite);
        var frameStart=System.Diagnostics.Stopwatch.GetTimestamp();
        if(slots.WeatherSlot?.Rect is {} w){PlaceCapsule(WeatherCapsule,w,scale,a.AutoHide,frameStart);}
        else {_capsuleMotion.Forget(WeatherCapsule);WeatherHover.Cancel();WeatherCapsule.HideSurface();}
        if(slots.MusicSlot?.Rect is {} m){PlaceCapsule(MusicCapsule,m,scale,a.AutoHide,frameStart);}
        else if(!MusicCapsule.Fading){_capsuleMotion.Forget(MusicCapsule);MusicHover.Cancel();MusicCapsule.HideSurface();}
        if(WeatherWindow.IsOpen)PositionFlyout(WeatherWindow,WeatherWindow.PreferredWidth,WeatherWindow.PreferredHeight());if(MusicWindow.IsOpen)PositionFlyout(MusicWindow,420,650);
        if(SettingsWindow.IsOpen)SettingsWindow.UpdateTaskbarLayoutStatus();
    }
    private void PlaceCapsule(CapsuleWindow window,ScreenRect rect,double scale,bool followTaskbar,long frameStart)
    {
        var gutter=(int)Math.Round(CapsuleGeometry.Gutter*scale);
        var left=rect.Left-gutter;
        var top=rect.Top-gutter;
        var width=rect.Right-rect.Left+(int)Math.Round(CapsuleGeometry.Gutter*2*scale);
        var height=(int)Math.Round(CapsuleGeometry.OuterHeight*scale);
        _capsuleMotion.Target(window,new(left,top,left+width,top+height),scale,Ui.MotionEnabled,followTaskbar,frameStart);
        if(!window.IsOpen&&!window.Fading)window.ShowSurface(false,!followTaskbar);
        if(Native.RestoreAboveTaskbar(window))Trace("taskbar-layer",$"Restored {window.Title} above taskbar without activation");
    }
    private void RestoreCapsuleLayers()
    {
        if(FrontendBackend||Exiting)return;
        if(ExternalRendererActive){var l=RendererLeases.Current!;Native.RestoreAboveTaskbar((nint)l.MusicHwnd);Native.RestoreAboveTaskbar((nint)l.WeatherHwnd);return;}
        if(WeatherCapsule.IsOpen)Native.RestoreAboveTaskbar(WeatherCapsule);
        if(MusicCapsule.IsOpen)Native.RestoreAboveTaskbar(MusicCapsule);
    }
    private void RestoreShellTransitionLayers()
    {
        if(FrontendBackend||Exiting||ExternalRendererActive)return;
        RestoreCapsuleLayers();
        _shellLayerDeadline=Environment.TickCount64+200;
        if(_shellLayerTimer==null)
        {
            _shellLayerTimer=SettingsWindow.DispatcherQueue.CreateTimer();
            _shellLayerTimer.Interval=TimeSpan.FromMilliseconds(10);
            _shellLayerTimer.Tick+=(timer,_)=>
            {
                if(Exiting||ExternalRendererActive||Environment.TickCount64>=_shellLayerDeadline){timer.Stop();return;}
                RestoreCapsuleLayers();
            };
        }
        if(!_shellLayerTimer.IsRunning)_shellLayerTimer.Start();
    }
    internal async Task ControlMedia(Func<Task> command)
    {
        var revision=++_mediaCommandRevision;
        try{await command();if(revision!=_mediaCommandRevision||Exiting)return;MediaStatus="";_lastMedia=default;}
        catch(OperationCanceledException) when(revision!=_mediaCommandRevision||Exiting){return;}
        catch(Exception ex){if(revision!=_mediaCommandRevision||Exiting)return;MediaStatus=ex is InvalidOperationException or TimeoutException?ex.Message:"播放器暂时没有响应";Log("media-control",ex);}
        MusicWindow.UpdatePlayback();
    }
    internal Task TogglePlayback()=>ControlMedia(Media.Toggle);
    internal Task NextTrack()=>ControlMedia(Media.Next);
    internal Task PreviousTrack()=>ControlMedia(Media.Previous);
    internal Task SeekPlayback(double seconds)=>SeekPlayback(seconds,Media.SeekTarget(Track?.Key));
    internal Task SeekPlayback(double seconds,MediaCommandTarget? target)=>ControlMedia(()=>Media.Seek(seconds,target));
    internal void PositionFlyout(SurfaceWindow window,int width,double height)
    {
        width+=PopupShadow.Gutter*2;height+=PopupShadow.Gutter*2;var a=Native.ReadTaskbar(Occupancy);if(a==null){var dpi=Native.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(window))/96d;window.AppWindow.Resize(new((int)Math.Ceiling(width*dpi),(int)Math.Ceiling(height*dpi)));return;}
        var musicAnchored=window==MusicWindow;
        var owner=musicAnchored?MusicCapsule:WeatherCapsule;
        var s=a.Scale;var margin=(int)Math.Ceiling(10*s);
        var anchorX=_activeDockLeft?a.LeftZoneStart:a.Right;
        var anchor=new Native.Rect{Left=anchorX,Right=anchorX,Top=a.Bar.Top};
        if(owner.IsOpen&&Native.GetWindowRect(WinRT.Interop.WindowNative.GetWindowHandle(owner),out var rect)){anchor=rect;anchor.Top+=(int)Math.Round(CapsuleGeometry.Gutter*s);}
        var targetSlot=musicAnchored?ActiveSlots?.MusicSlot?.Rect:ActiveSlots?.WeatherSlot?.Rect;
        if(owner.IsOpen&&targetSlot is {} target)anchor=new Native.Rect{Left=target.Left,Right=target.Right,Top=target.Top,Bottom=target.Bottom};
        // Use the monitor Explorer associates with the taskbar. A hidden
        // auto-hide taskbar can extend past that monitor's bottom edge.
        var work=a.WorkArea??new ScreenRect(a.Bar.Left,0,a.Bar.Right,a.Bar.Top);
        var workRect=new ScreenRect(work.Left+margin,work.Top+margin,
            Math.Max(work.Left+margin+1,work.Right-margin),Math.Max(work.Top+margin+1,work.Bottom-margin));
        var workWidth=workRect.Right-workRect.Left;
        var anchorTop=Math.Clamp(anchor.Top,workRect.Top,workRect.Bottom);
        var anchorBottom=Math.Clamp(Math.Max(anchor.Top,anchor.Bottom),anchorTop,workRect.Bottom);
        var available=Math.Max(anchorTop-workRect.Top,workRect.Bottom-anchorBottom);
        var w=Math.Max(1,(int)Math.Min(width*s,workWidth));
        var h=Math.Max(1,(int)Math.Ceiling(Math.Min(height*s,available)));
        var anchorRect=new ScreenRect(anchor.Left,anchorTop,anchor.Right,anchorBottom);
        var place=HoverPlacement.Place(workRect,anchorRect,w,h,margin-(int)Math.Round(PopupShadow.Gutter*s));
        _motion.Target(window,place.Left,place.Top,place.Right-place.Left,place.Bottom-place.Top,
            Ui.MotionEnabled&&window.IsOpen&&!(window==WeatherWindow&&WeatherWindow.IsRevealing));
    }
    internal void OpenWeather()
    {
        var fromPreview=WeatherHover.IsOpen;
        WeatherHover.Cancel();MusicHover.Cancel();
        MusicWindow.HideSurface();
        PositionFlyout(WeatherWindow,WeatherWindow.PreferredWidth,WeatherWindow.PreferredHeight());
        WeatherWindow.ShowSurface(fromPreview:fromPreview);
    }
    internal void OpenMusic()
    {
        var fromPreview=MusicHover.IsOpen;
        WeatherHover.Cancel();MusicHover.Cancel();
        WeatherWindow.HideSurface();
        PositionFlyout(MusicWindow,420,650);
        MusicWindow.ShowSurface(fromPreview:fromPreview);
    }
    internal bool TrayIconUnderPointer=>_tray?.PointerWithin()==true;
    internal void OpenSettings()=>OpenSettings(false);
    internal void OpenSettings(bool music)
    {
        WeatherHover.Cancel();MusicHover.Cancel();WeatherWindow.HideSurface();MusicWindow.HideSurface();
        if(music)SettingsWindow.SelectMusicPage();else if(!SettingsWindow.IsOpen)SettingsWindow.PrepareToShow();
        SettingsWindow.ShowDesktopSettings();
    }
    internal async void OpenLyricLibrary(bool locate,bool chooseSource=false)
    {
        if(Exiting)return;
        try
        {
            _lyricManager??=new LyricLibraryWindow();
            Window anchor=MusicWindow.IsOpen?MusicWindow:SettingsWindow;
            await _lyricManager.Show(anchor,locate,chooseSource);
        }
        catch(Exception ex){Log("open lyric library",ex);}
    }
    internal async void Quit()=>await RequestQuit();

    internal async Task<bool> RequestQuit(bool replyOnPipe=false)
    {
        if(Exiting)return true;
        if(_quitPending)return false;
        _quitPending=true;
        try
        {
            if(_lyricManager is {} library)
            {
                if(replyOnPipe&&library.BlocksExternalShutdown)return false;
                if(!replyOnPipe&&!await library.CanClose())return false;
            }
            SettingsWindow.FlushPendingSettings();
            if(SettingsUnsaved&&!PersistSettings())
            {
                if(replyOnPipe)return false;
                OpenSettings();
                var prompt=new Microsoft.UI.Xaml.Controls.ContentDialog
                {
                    XamlRoot=SettingsWindow.Root.XamlRoot,RequestedTheme=SettingsWindow.Root.ActualTheme,
                    Title="设置尚未保存",Content="本次改动只在当前运行期间生效。退出后会恢复上一次保存的设置。",
                    PrimaryButtonText="重试保存",SecondaryButtonText="放弃改动并退出",CloseButtonText="取消",
                    DefaultButton=Microsoft.UI.Xaml.Controls.ContentDialogButton.Primary
                };
                var answer=await prompt.ShowAsync();
                if(answer==Microsoft.UI.Xaml.Controls.ContentDialogResult.None||
                    answer==Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary&&!PersistSettings())return false;
            }
            Exiting=true;
            Trace("shutdown","begin");
            _=CompleteQuit(replyOnPipe);
            return true;
        }
        catch(Exception ex){Log("shutdown request",ex);return false;}
        finally{_quitPending=false;}
    }

    private async Task CompleteQuit(bool replyOnPipe)
    {
        try
        {
            // Give the request's pipe writer time to send the user's decision.
            if(replyOnPipe)await Task.Delay(150);
            Trace("shutdown","preparing to release services");
            PrepareShutdown();
            Trace("shutdown","draining background services");
            await DrainBackgroundServices().ConfigureAwait(false);
            Trace("shutdown","background services drained");
            var dispatcher=_uiDispatcher;
            if(dispatcher?.HasThreadAccess==true){FinishQuit();return;}
            if(dispatcher?.TryEnqueue(FinishQuit)==true)
            {
                // Preview windows can finish their message loop while a
                // background shutdown is still waiting for the UI callback.
                await Task.Delay(2200).ConfigureAwait(false);
            }
        }
        catch(Exception ex){Log("shutdown completion",ex);}
        if(Interlocked.Exchange(ref _finishStarted,1)!=0)return;
        Trace("shutdown","dispatcher unavailable; releasing background handles");
        ReleaseBackgroundHandles();
        Environment.Exit(0);
    }

    private void PrepareShutdown()
    {
        RunCleanup("pending-operations",()=>_shutdownCancellation.Cancel());
        RunCleanup("renderer",()=>{if(RendererLeases.Release("backend_shutdown") is {} external)RendererWindows.Hide(external);});
        RunCleanup("lyrics",CancelLyricsLoad);
        RunCleanup("warnings",()=>_warningRequest?.Cancel());
        RunCleanup("location",()=>_locationCts?.Cancel());
        RunCleanup("capsule-motion",_capsuleMotion.Dispose);
        RunCleanup("timer",()=>_timer?.Stop());
        RunCleanup("shell-layer-timer",()=>_shellLayerTimer?.Stop());
        RunCleanup("taskbar-watcher",()=>_watcher?.Dispose());
        RunCleanup("outside-clicks",()=>_outsideClicks?.Dispose());
        RunCleanup("tray",()=>_tray?.Dispose());
    }

    private async Task DrainBackgroundServices()
    {
        var audio=Spectrum.ShutdownAsync();
        try{if(Reservation!=null)await Reservation.StopAsync().ConfigureAwait(false);}
        catch(Exception ex){Log("reservation shutdown",ex);}
        try{await audio.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);}
        catch(Exception ex){Log("audio shutdown",ex);}
    }

    private static void RunCleanup(string component,Action cleanup)
    {
        try{cleanup();}
        catch(Exception ex){Log("shutdown-"+component,ex);}
    }

    private void ReleaseBackgroundHandles()
    {
        RunCleanup("frontend",()=>_frontendApi?.Dispose());
        RunCleanup("single-instance",()=>_mutex?.Dispose());
    }

    private void ReleaseServices()
    {
        ReleaseBackgroundHandles();
        RunCleanup("occupancy",()=>Occupancy?.Dispose());
        RunCleanup("capsule-motion",_capsuleMotion.Dispose);
        RunCleanup("motion",_motion.Dispose);
        RunCleanup("weather",_weatherRequests.Dispose);
        RunCleanup("tray",()=>_tray?.Dispose());
        RunCleanup("click-hook",()=>_outsideClicks?.Dispose());
        RunCleanup("media",Media.Dispose);
    }

    private void FinishQuit()
    {
        if(Interlocked.Exchange(ref _finishStarted,1)!=0)return;
        Trace("shutdown","native owner released; disposing services");
        ReleaseServices();
        Trace("shutdown","exit");
        Exit();
        Environment.Exit(0);
    }

    private static readonly object LogGate=new();
    internal static void Log(string category,Exception ex)=>Trace(category,ex.ToString());
    internal static void Trace(string category,string message)
    {
        lock(LogGate)
        {
            try
            {
                Directory.CreateDirectory(Preferences.DataPath);
                var file=Path.Combine(Preferences.DataPath,"diagnostics.log");
                if(File.Exists(file)&&new FileInfo(file).Length>512000)File.Move(file,file+".old",true);
                File.AppendAllText(file,$"{DateTime.Now:O} [{category}] {message}\n");
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){}
        }
    }
    private static void RunTests(){
        var results=new List<string>();void Check(bool ok,string name){results.Add($"{(ok?"PASS":"FAIL")} {name}");}
        var lines=Lrc.Parse("[00:01.50]one\n[00:03][00:04.123]two\n[offset:100]");Check(lines.Count==3&&Math.Abs(lines[0].Seconds-1.4)<.001,"LRC timestamps and offset");Check(Lrc.Active(lines,.2)==-1&&Lrc.Active(lines,3.95)==1,"lyric active-line binary search");
        var p=new PlacementPolicy().Calculate(300,1000,104,238,8,1);Check(!p.Lite&&p.MusicWidth==238,"full taskbar layout");var p2=new PlacementPolicy().Calculate(850,1000,104,238,8,1);Check(p2.Lite&&p2.MusicWidth==48&&p2.WeatherWidth==64,"crowding retains both Lite capsules");
        Directory.CreateDirectory(Preferences.DataPath);File.WriteAllLines(Path.Combine(Preferences.DataPath,"self-test.txt"),results);Environment.ExitCode=results.Any(x=>x.StartsWith("FAIL"))?1:0;
    }
}





