using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LumiBar;

public partial class App
{
    // Runs before the tray, taskbar bridge or media timer is started. Use a fresh QA profile.
    private async Task InspectInteractions()
    {
        var normal=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LumiBar");
        if(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Preferences.DataPath)).Equals(normal,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Never run interaction checks in the active profile.");
        var checks=new List<object>();
        var passed=true;
        void Check(string name,bool ok,object? detail=null)
        {
            passed&=ok;
            checks.Add(new{name,ok,detail});
        }
        Task Capture(SurfaceWindow window,string name)=>CaptureInspectionImage(window is SettingsWindow?SettingsWindow.InspectScrollArea():window.Root,Path.Combine(Preferences.DataPath,name+".png"));
        static bool Shown(FrameworkElement item)
        {
            if(!item.IsLoaded||item.ActualWidth<=0||item.ActualHeight<=0)return false;
            for(DependencyObject? p=item;p!=null;p=VisualTreeHelper.GetParent(p))
                if(p is UIElement {Visibility:Visibility.Collapsed})return false;
            return true;
        }
        IEnumerable<T> Find<T>(SurfaceWindow window) where T:FrameworkElement=>
            SettingsWindow.InspectSettingsElements(window.Root).OfType<T>().Where(Shown);
        static string Label(Button button)=>button.Content switch
        {
            TextBlock text=>text.Text,string text=>text,_=>AutomationProperties.GetName(button)
        };
        Button? ButtonFor(SurfaceWindow window,string label)=>Find<Button>(window).FirstOrDefault(b=>Label(b)==label);
        static void Invoke(Button button)
        {
            if(FrameworkElementAutomationPeer.CreatePeerForElement(button)?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider action)
                throw new InvalidOperationException("Cannot invoke "+Label(button));
            action.Invoke();
        }
        async Task Settle(int ms=95){await Task.Delay(ms);}
        try
        {
            Prefs.AutoLocateCity=false;
            Prefs.City=new("北京",39.9,116.4,"中国","Asia/Shanghai");
            Prefs.Favorites.Clear();Prefs.Favorites.Add(Prefs.City);
            Prefs.ShowWeather=Prefs.ShowMusic=false;
            Prefs.Theme="Dark";Prefs.Animations=false;Prefs.AutoLyrics=true;
            ApplyTheme(true);
            Track=new("晴空","音乐浮窗验收","","inspection",false,0,182,null,Microsoft.UI.Colors.CadetBlue,"inspection");
            Lines=[];LyricsStatus="正在匹配歌词…";LyricsMatching=true;
            MusicWindow.KeepOpen=true;MusicWindow.RenderTrack(Track);
            OpenMusic();await Settle(300);
            await Capture(MusicWindow,"music-loading");
            Check("没有封面时保留音符",Find<FrameworkElement>(MusicWindow).Any(e=>Equals(e.Tag,"cover-placeholder")));
            var art=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"Assets","weather-icons-clean.png"));
            MusicWindow.RenderArtwork(Track with{Cover=art});MusicWindow.RenderArtwork(Track);
            await Settle(130);
            Check("旧请求完成后不会覆盖新歌占位",Find<FrameworkElement>(MusicWindow).Any(e=>Equals(e.Tag,"cover-placeholder")));
            MusicWindow.RenderArtwork(Track with{Cover=art});await Settle(160);
            Check("封面加载后音符完全隐藏",!Find<FrameworkElement>(MusicWindow).Any(e=>Equals(e.Tag,"cover-placeholder")));
            MusicWindow.RenderArtwork(Track);
            Check("匹配中有歌词占位且不能重复发起",Find<FrameworkElement>(MusicWindow).Any(e=>Equals(e.Tag,"lyrics-loading"))&&ButtonFor(MusicWindow,"重试")==null);
            LyricsMatching=false;
            foreach(var (state,label,choose,retry) in new[]{
                ("failure",LyricsService.SourcesTemporarilyUnavailable,true,true),
                ("exception","歌词暂时无法加载",true,true),
                ("none","暂时没有匹配的歌词，可导入 LRC / TTML",true,false),
                ("different","歌词版本不匹配，可导入正确的 LRC / TTML",true,false),
                ("off","自动匹配已关闭，可手动导入 LRC / TTML",true,false),
                ("wait",LyricsService.AwaitingDuration,false,false),
                ("site","正在确认发声标签页的音乐网站…",false,false),
                ("instrumental","纯音乐，静静听一会儿",false,false)})
            {
                LyricsStatus=label;MusicWindow.RenderLyrics();MusicWindow.UpdatePosition();
                await Settle();
                var hasChoose=ButtonFor(MusicWindow,"选择或导入歌词")?.IsEnabled==true;
                var hasRetry=ButtonFor(MusicWindow,"重试")?.IsEnabled==true;
                Check("歌词 · "+state,hasChoose==choose&&hasRetry==retry,new{hasChoose,hasRetry});
                if(state is "failure" or "none")await Capture(MusicWindow,"music-"+state);
            }
            Prefs.AutoLyrics=false;
            LyricsStatus=LyricsService.LoadFailure;MusicWindow.RenderLyrics();await Settle();
            var retryLyrics=ButtonFor(MusicWindow,"重试")??throw new InvalidOperationException("Lyrics retry missing");
            Invoke(retryLyrics);
            for(var i=0;i<80&&(WaitingForLyrics||LyricsStatus==LyricsService.LoadFailure);++i)await Settle(25);
            await Settle();
            Check("点重试后按当前偏好读本地歌词并退出失败态",LyricsStatus.StartsWith("自动匹配已关闭",StringComparison.Ordinal)&&
                !WaitingForLyrics&&ButtonFor(MusicWindow,"重试")==null&&ButtonFor(MusicWindow,"选择或导入歌词")?.IsEnabled==true,new{LyricsStatus});
            Prefs.AutoLyrics=true;
            Track=null;MusicWindow.RenderTrack(null);await Settle();
            Check("播放结束清掉歌词操作",ButtonFor(MusicWindow,"重试")==null&&ButtonFor(MusicWindow,"选择或导入歌词")==null);
            MusicWindow.HideImmediately();

            var visual=new WeatherCapsuleVisual();
            void CheckWeatherCapsule(string state,string word)
            {
                visual.Refresh(null);
                foreach(var lite in new[]{false,true})
                {
                    visual.SetLite(lite);
                    var row=(StackPanel)visual.View.Content;
                    row.Measure(new Windows.Foundation.Size(double.PositiveInfinity,34));
                    var text=string.Join("",row.Children.OfType<TextBlock>().Where(c=>c.Visibility==Visibility.Visible).Select(c=>c.Text));
                    var width=visual.PreferredWidth(lite);
                    var label=AutomationProperties.GetName(visual.View);
                    Check($"天气胶囊 · {state} · {(lite?"精简":"完整")}",(state=="失败"?text==(lite?"未更新":"更新失败"):text.Contains(word))&&label.Contains(word)&&
                        width<=(lite?64:104)&&row.DesiredSize.Width+6<=width,new{text,label,width,measured=row.DesiredSize.Width});
                }
            }
            var city=Prefs.City;Prefs.City=null;
            CheckWeatherCapsule("未选城市","城市");Prefs.City=city;
            WeatherWindow.KeepOpen=true;
            WeatherStatus="正在更新…";Forecast=null;
            CheckWeatherCapsule("更新中","更新");
            WeatherWindow.Render();OpenWeather();await Settle(300);
            var loadingHeight=WeatherWindow.PreferredHeight();
            await Capture(WeatherWindow,"weather-loading");
            Check("首次天气加载有实况和预报占位",Find<FrameworkElement>(WeatherWindow).Any(e=>Equals(e.Tag,"weather-loading")),new{loadingHeight});
            WeatherStatus="天气暂时无法更新，稍后自动重试";WeatherWindow.Render();await Settle(180);
            CheckWeatherCapsule("失败","重试");
            Check("无缓存失败有可用重试",ButtonFor(WeatherWindow,"重试")?.IsEnabled==true);
            await Capture(WeatherWindow,"weather-failure");
            var now=DateTimeOffset.UtcNow;
            var zone=WeatherClock.Zone(Prefs.City.TimeZone);
            var today=WeatherClock.Today(now,zone);
            Forecast=new Forecast(8,5,3,66,14.1,45,20,
                Enumerable.Range(1,24).Select(i=>new HourForecast(WeatherClock.Local(now.AddHours(i),zone),8+i*.05,3,20,
                    FeelsLike:5+i*.05,ForecastTime:now.AddHours(i))).ToList(),
                Enumerable.Range(0,5).Select(i=>new DayForecast(today.AddDays(i),3,12,3,20)).ToList(),
                now.LocalDateTime,83,24,51,null,"界面预览",HourlyTimeZone:zone?.Id,ObservedAt:now,AqiStandard:"CN AQI");
            WeatherStatus="上次更新：10:08";WeatherWindow.Render();await Settle(300);
            visual.Refresh(Forecast);
            Check("天气恢复后去掉占位并恢复详情名称",AutomationProperties.GetName(visual.View)=="天气详情"&&
                ((StackPanel)visual.View.Content).Children.OfType<TextBlock>().Any(c=>c.Visibility==Visibility.Visible&&c.Text.Contains("°")));
            var readyHeight=WeatherWindow.PreferredHeight();
            Check("天气占位接近日常内容高度",Math.Abs(loadingHeight-readyHeight)<20,new{loadingHeight,readyHeight});
            await Capture(WeatherWindow,"weather-loaded");
            WeatherStatus="更新失败 · 保留 12-26 10:08 的天气";WeatherWindow.UpdateStatus();WeatherWindow.Render();await Settle(200);
            Check("有缓存失败显示提醒和重试",ButtonFor(WeatherWindow,"重试")?.IsEnabled==true);
            var noticeHeight=WeatherWindow.PreferredHeight()-readyHeight;
            Check("保留缓存的提醒只占一行操作区",noticeHeight>0&&noticeHeight<=76,new{noticeHeight});
            await Capture(WeatherWindow,"weather-retained");
            var refresh=ButtonFor(WeatherWindow,"更新天气");
            WeatherStatus="正在更新…";WeatherWindow.UpdateStatus();await Settle(150);
            Check("重载中保留天气与刷新控件，禁用重复操作",
                ReferenceEquals(refresh,ButtonFor(WeatherWindow,"更新天气"))&&refresh is {IsEnabled:false}&&
                ButtonFor(WeatherWindow,"重试")?.IsEnabled!=true&&Find<TextBlock>(WeatherWindow).Any(t=>t.Text.Contains("°")));
            await Capture(WeatherWindow,"weather-reloading");
            WeatherStatus="上次更新：10:09";WeatherWindow.Render();await Settle();
            Check("重载成功清理错误",ButtonFor(WeatherWindow,"重试")==null&&ButtonFor(WeatherWindow,"更新天气")?.IsEnabled==true);
            // Replay the UI states of a saved city -> Windows location change without
            // requesting the tester's real location or depending on a weather provider.
            var savedCity=Prefs.City!;
            var normalForecast=Forecast!;
            var originalLocated=LocatedCity;
            var located=new City("上海",31.23,121.47,"中国","Asia/Shanghai");
            LocatedCity=located;Prefs.Animations=true;
            WeatherWindow.Render();await Settle(360);
            var normalHeight=WeatherWindow.PreferredHeight();
            var window=WeatherWindow.AppWindow;
            var originalBounds=(window.Position.Y,window.Size.Height);
            var samples=new List<(int Y,int Height)>();
            void SamplePosition(object? sender,object args)=>samples.Add((window.Position.Y,window.Size.Height));
            async Task Step(string title,bool statusShown=true)
            {
                samples.Clear();
                CompositionTarget.Rendering+=SamplePosition;
                double height;
                try
                {
                    WeatherWindow.Render();await Settle(340);
                    height=WeatherWindow.PreferredHeight();
                    SamplePosition(null,window);
                }
                finally{CompositionTarget.Rendering-=SamplePosition;}
                var heights=samples.Select(t=>t.Height).Append(originalBounds.Height).ToList();
                var tops=samples.Select(t=>t.Y).Append(originalBounds.Y).ToList();
                Check("定位切换 · "+title,Math.Abs(height-normalHeight)<.1&&heights.Max()==heights.Min()&&tops.Max()==tops.Min()&&
                    (!statusShown||Find<TextBlock>(WeatherWindow).Any(t=>!t.IsTextTrimmed&&(t.Text.Contains("定位")||t.Text.Contains("读取系统位置")))),
                    new{normalHeight,height,frames=samples.Count,minHeight=heights.Min(),maxHeight=heights.Max(),minTop=tops.Min(),maxTop=tops.Max()});
            }
            LocationBusy=true;LocationStatus="正在读取系统位置…";
            await Step("读取位置不增高");
            await Capture(WeatherWindow,"weather-locating");
            WeatherWindow.UpdateStatus();await Settle();
            Check("定位期间天气进度不覆盖定位提示",Find<TextBlock>(WeatherWindow).Any(t=>t.Text.Contains("读取系统位置")));
            using(var pending=new CancellationTokenSource())
            {
                _locationCts=pending;
                var request=++_locationRequest;
                var previousGeneration=_weatherGeneration;
                var savedButton=ButtonFor(WeatherWindow,"切换城市："+savedCity.Name)??throw new InvalidOperationException("未找到收藏城市");
                Invoke(savedButton);await Settle(160);
                Check("定位中重选当前收藏城市取消定位，保留天气且不重复请求",
                    pending.IsCancellationRequested&&_locationRequest!=request&&!LocationBusy&&LocationStatus.Length==0&&
                    ReferenceEquals(Forecast,normalForecast)&&!Prefs.AutoLocateCity&&SavedCities.Same(Prefs.City,savedCity)&&
                    _weatherGeneration==previousGeneration&&!Find<TextBlock>(WeatherWindow).Any(t=>t.Text.Contains("读取系统位置")));
                _locationCts=null;
            }
            LocationBusy=false;LocationStatus=new LocationPermissionException().Message;
            await Step("定位权限提示留在原状态行");
            await Capture(WeatherWindow,"weather-location-unavailable");
            LocationStatus="";LocationBusy=true;
            await Step("后台定位保留原有布局",false);
            LocationBusy=false;SavedCities.Select(Prefs,located,true);Forecast=null;WeatherStatus="正在更新…";
            await Step("无缓存加载沿用上个城市的窗口高度",false);
            WeatherWindow.InspectPlaceholderHeight(normalHeight,Check);
            Forecast=normalForecast with{ObservedAt=now.AddHours(-3)};
            await Step("旧缓存等待更新不额外撑开窗口",false);
            Check("过期缓存显示观测时间，加载中不增加重试横幅",
                ButtonFor(WeatherWindow,"重试")==null&&Find<TextBlock>(WeatherWindow).Any(t=>t.Text.Contains("正在更新")&&t.Text.Contains("暂用")));
            await Capture(WeatherWindow,"weather-location-stale");
            Forecast=normalForecast;WeatherStatus="上次更新：10:09";
            await Step("定位成功后高度与起点一致",false);
            var withNotes=normalForecast with
            {
                Attributions=["天气数据来源说明"],
                Days=Enumerable.Range(0,10).Select(i=>new DayForecast(today.AddDays(i),3,12,3,20)).ToList(),
                Alerts=new[]{"暴雨","大风","雷电"}.Select((name,i)=>new WeatherAlert($"qa-{i}",name,"orange",
                    "预警布局测试 · "+name,"模拟预警","","界面预览","测试区",now.AddMinutes(-5),now.AddMinutes(-5),now.AddHours(1))).ToList()
            };
            Forecast=withNotes;
            await Step("切换到带来源说明和多条预警的预报",false);
            SavedCities.Select(Prefs,savedCity);
            LocationBusy=true;LocationStatus="正在读取系统位置…";
            await Step("带来源和多条预警的收藏城市重新定位");
            await Capture(WeatherWindow,"weather-locating-credits");
            LocationBusy=false;LocationStatus="";
            SavedCities.Select(Prefs,located,true);WeatherStatus="正在更新…";Forecast=null;
            await Step("重定位后无缓存加载",false);
            Forecast=withNotes with{ObservedAt=now.AddHours(-3)};
            await Step("带来源的过期快照不引起位移",false);
            Forecast=withNotes;WeatherStatus="上次更新：10:09";
            await Step("多预警定位城市更新成功",false);
            Forecast=normalForecast;
            await Step("切回无额外说明的预报",false);
            LocatedCity=originalLocated;SavedCities.Select(Prefs,savedCity);Prefs.Animations=false;
            WeatherWindow.Render();await Settle(210);
            await WeatherWindow.InspectCityInteraction(Check);
            WeatherWindow.HideImmediately();

            SettingsWindow.KeepOpen=true;OpenSettings();await Settle(300);
            Prefs.City=null;SettingsWindow.InspectSettingsPage("天气",2);await Settle(160);
            Check("设置无城市时不显示可空点的更新按钮",ButtonFor(SettingsWindow,"立即更新天气") is {IsEnabled:false});
            Prefs.City=new("北京",39.9,116.4,"中国","Asia/Shanghai");
            WeatherStatus="正在更新…";SettingsWindow.InspectSettingsPage("天气",2);await Settle(170);
            Check("设置更新时禁用按钮并显示进度",ButtonFor(SettingsWindow,"立即更新天气") is {IsEnabled:false}&&
                Find<TextBlock>(SettingsWindow).Any(t=>t.Text.Contains("更新中")||t.Text.Contains("正在更新")));
            WeatherStatus="更新失败 · 保留 12-26 10:08 的天气";SettingsWindow.ApplyPreview();await Settle();
            Check("设置显示更新失败和上次有效时间",ButtonFor(SettingsWindow,"立即更新天气") is {IsEnabled:true}&&
                Find<TextBlock>(SettingsWindow).Any(t=>t.Text.Contains("10:08")&&t.Text.Contains("失败")));
            await Capture(SettingsWindow,"settings-update");
            SettingsWindow.InspectSettingsPage("插件");await Settle(270);
            var reload=ButtonFor(SettingsWindow,"刷新列表")??throw new InvalidOperationException("Plugin refresh button missing");
            var focused=reload.Focus(FocusState.Keyboard);Invoke(reload);await Settle(330);
            Check("键盘刷新插件后焦点留在原按钮",focused&&reload.FocusState==FocusState.Keyboard,new{focused,after=reload.FocusState.ToString()});
            Check("刷新插件保留原按钮和页面",ReferenceEquals(reload,ButtonFor(SettingsWindow,"刷新列表"))&&reload.IsEnabled);
            await Capture(SettingsWindow,"settings-plugins");
            var catalog=Path.Combine(Preferences.DataPath,"frontends");
            if(Path.Exists(catalog))throw new InvalidOperationException("Use a fresh inspection directory for the plugin fixture.");
            Directory.CreateDirectory(catalog);
            var manifest=Path.Combine(catalog,"plugin.manifest.json");
            await File.WriteAllTextAsync(manifest,"{");
            Invoke(reload);await Settle(290);
            var previousRow=Find<TextBlock>(SettingsWindow).FirstOrDefault(t=>t.Text.Contains("JSON 格式有误"));
            Check("损坏的扩展清单仍有可见的条目和原因",previousRow!=null);
            Directory.Move(catalog,Path.Combine(Preferences.DataPath,"qa-sample-manifest"));
            await File.WriteAllTextAsync(catalog,"inspection");
            Invoke(reload);await Settle(290);
            Check("读取扩展目录失败保留上次列表并允许重试",previousRow is {IsLoaded:true}&&
                Find<TextBlock>(SettingsWindow).Any(t=>t.Text.Contains("刷新失败"))&&reload.IsEnabled);
            await Capture(SettingsWindow,"settings-plugins-failed");
            File.Move(catalog,catalog+".inspection");
            Invoke(reload);await Settle(310);
            Check("重试后清理旧的插件错误",previousRow is {IsLoaded:false}&&reload.IsEnabled&&
                Find<TextBlock>(SettingsWindow).Any(t=>t.Text.Contains("尚未添加其他插件"))&&
                !Find<TextBlock>(SettingsWindow).Any(t=>t.Text.Contains("刷新失败")));
            Prefs.Animations=true;Prefs.Theme="Light";ApplyTheme(true);
            await Settle(280);
            foreach(var target in new[]{"常规","外观","天气","音乐与歌词","插件","关于","任务栏"})
            {
                var button=Find<Button>(SettingsWindow).First(b=>Equals(b.Tag,target));
                var watch=Stopwatch.StartNew();
                var frames=new List<double>();
                var firstLayout=-1d;
                void OnFrame(object? sender,object args)
                {
                    frames.Add(watch.Elapsed.TotalMilliseconds);
                    if(firstLayout<0&&SettingsWindow.InspectPage==target&&
                        SettingsWindow.InspectScrollArea().ActualHeight>0)firstLayout=frames[^1];
                }
                CompositionTarget.Rendering+=OnFrame;
                try{Invoke(button);await Settle(320);}
                finally{CompositionTarget.Rendering-=OnFrame;}
                Check("侧栏点击 · "+target,firstLayout>=0&&SettingsWindow.InspectPage==target,
                    new{firstMs=Math.Round(firstLayout,1),frames=frames.Count,maxGapMs=Math.Round(frames.Zip(frames.Skip(1),(a,b)=>b-a).DefaultIfEmpty().Max(),1)});
                if(target=="插件")await Capture(SettingsWindow,"settings-plugins-light");
            }
            foreach(var page in new[]{"常规","外观","音乐与歌词","天气","关于","任务栏"})
            {
                SettingsWindow.InspectSettingsPage(page);await Settle(55);
            }
            await Settle(340);
            Check("连续切换后内容可见且页面正确",SettingsWindow.InspectPage=="任务栏"&&SettingsWindow.InspectTaskbarCard());
            await Capture(SettingsWindow,"settings-last");
            using(AccessibilityMode.Inspect(true))
            {
                SettingsWindow.InspectSettingsPage("天气",2);
                Check("高对比度下关闭额外动效",!Ui.MotionEnabled);
            }
            SettingsWindow.HideImmediately();
            WeatherStatus="正在更新…";Forecast=null;WeatherWindow.Render();OpenWeather();await Settle(500);
            await Capture(WeatherWindow,"weather-loading-light");
            WeatherWindow.HideImmediately();
            Track=new("晴空","音乐浮窗验收","","inspection",false,0,182,null,Microsoft.UI.Colors.CadetBlue,"inspection");
            LyricsStatus=LyricsService.SourcesTemporarilyUnavailable;MusicWindow.RenderTrack(Track);OpenMusic();await Settle(500);
            await Capture(MusicWindow,"music-failure-light");
            MusicWindow.HideImmediately();
        }
        catch(Exception error){Check("执行界面检查",false,error.ToString());}
        finally
        {
            File.WriteAllText(Path.Combine(Preferences.DataPath,"interaction-qa.json"),JsonSerializer.Serialize(new{passed,checks}));
            Exiting=true;Exit();Environment.Exit(passed?0:1);
        }
    }
}

internal sealed partial class WeatherWindow
{
    internal void InspectPlaceholderHeight(double normalHeight,Action<string,bool,object?> check)
    {
        check("完整高度下的占位不闪出滚动条",Root.ActualHeight+1<normalHeight||_normalPage.ScrollableHeight<1,
            new{Root.ActualHeight,_normalPage.ScrollableHeight,_normalPage.ViewportHeight});
    }

    internal async Task InspectCityInteraction(Action<string,bool,object?> check)
    {
        var app=App.Instance;
        ToggleSearch();
        _search.Text="北";
        await Task.Delay(65);await Search();await Task.Delay(85);
        check("短查询命中收藏",_searchStatus.Text=="已保存城市",_searchStatus.Text);
        _search.Text="湘";await Task.Delay(65);await Search();await Task.Delay(85);
        check("短查询提示不被裁掉",_searchStatus.Text=="请输入至少两个字符"&&_searchStatus.ActualHeight>0&&
            _searchStatus.TransformToVisual(_searchArea).TransformPoint(new()).Y+_searchStatus.ActualHeight<=_searchArea.ActualHeight+1,
            new{_searchArea.ActualHeight,_searchStatus.Text});
        _search.Text="上海";await Task.Delay(60);
        var searching=Search();
        var originalRequest=_citySearchRequest;
        var repeat=Search();
        check("重复确认只启动一次查询",originalRequest!=null&&ReferenceEquals(originalRequest,_citySearchRequest),null);
        ToggleSearch();
        await Task.WhenAll(searching,repeat).WaitAsync(TimeSpan.FromSeconds(5));
        ToggleSearch();await Task.Delay(80);
        check("收起后再展开不残留忙碌提示",_searchGo?.IsEnabled==true&&!_searchStatus.Text.Contains("正在"),_searchStatus.Text);
        ToggleSearch();
        await Task.Delay(220);
        (int x,int y,int width,int height) ToggleBounds()
        {
            var location=_centerToggle.TransformToVisual(Root).TransformPoint(new(0,0));
            var scale=Root.XamlRoot.RasterizationScale;
            var topLeft=AppWindow.Position;
            return (topLeft.X+(int)Math.Round(location.X*scale),topLeft.Y+(int)Math.Round(location.Y*scale),
                (int)Math.Round(_centerToggle.ActualWidth*scale),(int)Math.Round(_centerToggle.ActualHeight*scale));
        }
        var overviewBounds=ToggleBounds();
        app.Prefs.Animations=true;
        var existingHeader=_refresh;
        var opening=Stopwatch.StartNew();
        SetCenter(true);
        var initialWork=opening.Elapsed.TotalMilliseconds;
        await Task.Delay(120);
        check("进入气象详情时保留城市工具栏",_showCenter&&existingHeader!=null&&ReferenceEquals(existingHeader,_refresh),
            new{openWorkMs=Math.Round(initialWork,1)});
        SetCenter(false);await Task.Delay(90);
        opening.Restart();SetCenter(true);
        var warmWork=opening.Elapsed.TotalMilliseconds;
        await Task.Delay(490);
        check("快速来回切页后只有数据页可点",_showCenter&&_center.Visibility==Visibility.Visible&&
            _center.IsHitTestVisible&&_overview.Visibility==Visibility.Collapsed&&!_pageSliding,new{warmMs=Math.Round(warmWork,1)});
        var backBounds=ToggleBounds();
        if(FrameworkElementAutomationPeer.CreatePeerForElement(_centerToggle)?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider hit)
            throw new InvalidOperationException("Weather toggle unavailable");
        hit.Invoke();await Task.Delay(460);
        var dataBounds=ToggleBounds();
        var returned=!_showCenter&&_centerToggle.IsEnabled;
        hit.Invoke();await Task.Delay(460);
        var restoredBounds=ToggleBounds();
        check("数据和返回共用固定的右下角屏幕点击区",returned&&_showCenter&&overviewBounds==backBounds&&backBounds==dataBounds&&
            dataBounds==restoredBounds&&overviewBounds.width>0&&overviewBounds.height>0,
            new{overview=overviewBounds.ToString(),back=backBounds.ToString(),data=dataBounds.ToString(),reopened=restoredBounds.ToString()});
        app.Prefs.City=new("上海",31.23,121.47,"中国","Asia/Shanghai");
        app.Forecast=null;app.WeatherStatus="正在更新…";Render();await Task.Delay(410);
        check("在数据页切至无缓存城市回到加载态",!_showCenter&&_overview.Visibility==Visibility.Visible&&
            _content.Children.OfType<FrameworkElement>().Any(e=>Equals(e.Tag,"weather-loading")),null);
        app.WeatherStatus="天气暂时无法更新，稍后自动重试";Render();await Task.Delay(420);
        check("无缓存切城失败可原地重试",_retryWeather is {IsEnabled:true,IsLoaded:true}&&_overview.IsHitTestVisible,null);

        using(AccessibilityMode.Inspect(true))
        {
            var stamp=Stopwatch.StartNew();
            HideSurface();
            check("高对比度下取消退场等待",!IsOpen&&!Native.IsWindowVisible(WinRT.Interop.WindowNative.GetWindowHandle(this)),new{elapsedMs=stamp.ElapsedMilliseconds});
            app.OpenWeather();await Task.Delay(150);
        }
        var stage=new WeatherBodyStage();var first=new Button{Content="今天"};var second=new Button{Content="明天"};
        _content.Children.Add(stage);
        stage.Show(first,false,1);await Task.Delay(75);
        stage.Show(second,true,1);await Task.Delay(350);
        app.Prefs.Animations=false;
        stage.Show(first,false,-1);await Task.Delay(80);
        check("关动画后复用已退场的日期卡仍可操作",stage.Children.Count==1&&stage.IsCurrent(first)&&first.IsHitTestVisible,null);
        _content.Children.Remove(stage);
    }
}
