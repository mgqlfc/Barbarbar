using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace LumiBar;
internal sealed partial class WeatherWindow : SurfaceWindow
{
    private readonly Grid _weatherLight=new(){Width=334,Height=244,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false};
    private readonly WeatherAtmosphere _atmosphere;private FrameworkElement? _currentWeather;
    private RainPreview? _rainPreview;
    private readonly StackPanel _header=Ui.Stack(5);
    private const double CenterToggleWidth=48,CenterToggleHeight=46,CenterToggleBottom=2;
    private readonly Grid _pageStage=new();
    private readonly RectangleGeometry _pageStageClip=new();
    private readonly ScrollViewer _normalPage;
    private readonly Grid _overview=new();
    private readonly Border _overviewReadings=new(){Visibility=Visibility.Collapsed,Margin=new Thickness(0,8,0,0)};
    private readonly WeatherCenterView _center;
    private long _pageSlideRevision;
    private bool _pageSliding;
    private CompositionScopedBatch? _pageBatch;
    private readonly Button _centerToggle;
    private readonly Border _centerTogglePlate;
    private readonly StackPanel _dataToggleFace,_backToggleFace;
    private readonly FontIcon _dataToggleIcon,_backToggleIcon;
    private readonly TextBlock _dataToggleText,_backToggleText;
    private bool _toggleFaceShownCenter;
    private readonly Brush _returnFill=Ui.AccentBrush(22),_returnBorder=Ui.AccentBrush(47);
    private readonly Brush _entryFill=Ui.AccentBrush(30),_entryHover=Ui.AccentBrush(48),
        _entryBorder=Ui.AccentBrush(64),_entryHoverBorder=Ui.AccentBrush(96);
    private bool _centerToggleHovered;
    private double _lastOrdinaryHeight,_overviewPlacementHeight;
    private double? _sharedPageHeight;
    private CancellationTokenSource? _citySearchRequest;
    private bool _showCenter;
    private bool _refreshingWeather;
    private Button? _retryWeather;
    private TextBlock? _cachedNotice;
    private FontIcon? _cachedIcon;
    private double _centerSearchBaseHeader;
    private Button? _searchGo;
    private FlyoutBase? _activeInfoFlyout;
    private Button? _addCityButton,_tenDayEntry;
    private int _entrySection;
    private double _overviewOffset;
    private double _cityScrollOffset;
    private City? _revealCity;
    private WeatherRequestIdentity? _visibleIdentity;
    private CancellationTokenSource? _detailRequest;
    private (WeatherRequestIdentity Identity,DateTimeOffset Loaded,WeatherDetails Data)? _detailCache;
    private string? _detailError;
    private DateTime? _detailErrorWeather;
    internal int PreferredWidth=>488;
    private readonly AnimatedReveal _searchReveal;private bool _renderPending,_renderQueued,_rendering;private TextBlock? _status;private Button? _refresh;
    private readonly StackPanel _content=Ui.Stack(8);private readonly StackPanel _searchArea=Ui.Stack(10);private readonly TextBox _search=new(){PlaceholderText="搜索城市，例如：天津 / Tianjin"};private readonly StackPanel _results=Ui.Stack(6);private readonly TextBlock _searchStatus=Ui.StatusText("",12);private int _searchVersion;
    internal WeatherWindow():base($"{Brand.Name} · 天气")
    {
        // Atmospheric colour belongs to the glass surface, never to icon pixels.
        LightHost.Children.Add(_weatherLight);_atmosphere=new WeatherAtmosphere(_weatherLight,expanded:true);
        _searchReveal=new AnimatedReveal(_searchArea,PreferredWidth-44);_searchReveal.LayoutFrame+=ResizeContent;_searchReveal.Completed+=ScheduleRender;
        SurfaceVisibilityChanged+=open=>
        {
            if(open&&_pageSliding)ResetPageStage();
            _atmosphere.SetActive(open&&!_showCenter);
            _rainPreview?.SetActive(open&&!_showCenter);
            if(open&&_showCenter)_=LoadDetails();
            if(open&&!_showCenter&&App.Instance.Prefs.City!=null)WeatherCenterView.PrepareFirstVisit();
            if(!open)
            {
                _centerToggleHovered=false;
                UpdateCenterToggle();
                _activeInfoFlyout?.Hide();
                _searchReveal.Finish();
                CancelCitySearch();
                _center?.StopAnimations();
                if(_showCenter)SetCenter(false);
                ResetPageStage();
                _lastOrdinaryHeight=0;
                _overviewPlacementHeight=0;
                _sharedPageHeight=null;
            }
        };

        Body.Padding=new Thickness(22,16,22,16);
        Body.RowDefinitions.Add(new(){Height=GridLength.Auto});
        Body.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        Body.Children.Add(_header);
        _pageStage.Clip=_pageStageClip;
        _pageStage.SizeChanged+=(_,_)=>_pageStageClip.Rect=new Rect(0,0,Math.Max(0,_pageStage.ActualWidth),Math.Max(0,_pageStage.ActualHeight));
        _normalPage=new ScrollViewer{Content=_content,Padding=new Thickness(0,5,0,0),HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        _normalPage.BringIntoViewOnFocusChange=true;_normalPage.ViewChanged+=(_,_)=>PositionLight();
        _overview.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        _overview.RowDefinitions.Add(new(){Height=GridLength.Auto});
        _overview.Children.Add(_normalPage);
        Grid.SetRow(_overviewReadings,1);_overview.Children.Add(_overviewReadings);
        _pageStage.Children.Add(_overview);
        Grid.SetRow(_pageStage,1);Body.Children.Add(_pageStage);

        static (StackPanel Face,FontIcon Icon,TextBlock Label) BuildToggleFace(string glyph,string text)
        {
            var stack=Ui.Stack(2);
            stack.HorizontalAlignment=HorizontalAlignment.Center;
            stack.VerticalAlignment=VerticalAlignment.Center;
            var icon=Ui.Icon(glyph,14);
            icon.HorizontalAlignment=HorizontalAlignment.Center;
            var label=Ui.Text(text,10);
            label.FontWeight=Microsoft.UI.Text.FontWeights.Medium;
            label.HorizontalAlignment=HorizontalAlignment.Center;
            label.TextWrapping=TextWrapping.NoWrap;
            stack.Children.Add(icon);
            stack.Children.Add(label);
            return (stack,icon,label);
        }
        (_dataToggleFace,_dataToggleIcon,_dataToggleText)=BuildToggleFace("\uE9D2","数据");
        (_backToggleFace,_backToggleIcon,_backToggleText)=BuildToggleFace("\uE72B","返回");
        _dataToggleFace.IsHitTestVisible=_backToggleFace.IsHitTestVisible=false;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(_dataToggleFace,Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(_backToggleFace,Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var toggleStage=new Grid();
        toggleStage.Children.Add(_dataToggleFace);
        toggleStage.Children.Add(_backToggleFace);
        _centerTogglePlate=new Border{Child=toggleStage,CornerRadius=new CornerRadius(12),BorderThickness=new Thickness(1)};
        Ui.ClipRounded(_centerTogglePlate,12);
        _centerToggle=new Button{
            Content=_centerTogglePlate,Width=CenterToggleWidth,Height=CenterToggleHeight,Padding=new Thickness(0),
            CornerRadius=new CornerRadius(12),Background=Ui.Brush(Colors.Transparent),BorderThickness=new Thickness(0),
            HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch,
            HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom,
            Margin=new Thickness(0,0,0,CenterToggleBottom),Visibility=Visibility.Collapsed
        };
        _centerToggle.Resources["ButtonBackgroundPointerOver"]=Ui.Brush(Colors.Transparent);
        _centerToggle.Resources["ButtonBackgroundPressed"]=Ui.Brush(Colors.Transparent);
        _centerToggle.PointerEntered+=(_,_)=>{_centerToggleHovered=true;UpdateCenterToggle();};
        _centerToggle.PointerExited+=(_,_)=>{_centerToggleHovered=false;UpdateCenterToggle();};
        _centerToggle.GotFocus+=(_,_)=>UpdateCenterToggle();
        _centerToggle.LostFocus+=(_,_)=>UpdateCenterToggle();
        _centerToggle.Click+=(_,_)=>SetCenter(!_showCenter);
        Ui.PressFeedback(_centerToggle);
        Root.ActualThemeChanged+=(_,_)=>UpdateCenterToggle();
        UpdateCenterToggle(animateFace:false,forceSyncFace:true);

        _center=new WeatherCenterView(_centerToggle,()=>_=LoadDetails(force:true)){Visibility=Visibility.Collapsed,Margin=new Thickness(0,5,0,0)};
        _pageStage.Children.Add(_center);
        Grid.SetRow(_centerToggle,1);Body.Children.Add(_centerToggle);
        var searchRow=new Grid{ColumnSpacing=8};searchRow.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});searchRow.ColumnDefinitions.Add(new(){Width=GridLength.Auto});searchRow.Children.Add(_search);
        var go=_searchGo=new Button{Content="搜索"};Ui.CommandFeedback(go);go.Click+=async(_,_)=>await Search();Grid.SetColumn(go,1);searchRow.Children.Add(go);_search.KeyDown+=async(_,e)=>{if(e.Key==Windows.System.VirtualKey.Enter)await Search();};
        _searchArea.Children.Add(searchRow);_searchArea.Children.Add(_searchStatus);_searchArea.Children.Add(new ScrollViewer{Content=_results,MaxHeight=210,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        _search.TextChanged+=(_,_)=>
        {
            CancelCitySearch(restore:false);
            ShowSavedMatches(_search.Text.Trim());
            if(_searchReveal.Expanded)_searchReveal.SetExpanded(true,App.Instance.Prefs.Animations);
        };
    }
    protected override bool ShouldDismissOnEscape()
    {
        if(_activeInfoFlyout is {} flyout){flyout.Hide();return false;}
        if(_searchReveal.Expanded)
        {
            ToggleSearch();
            FocusAfterLayout(_addCityButton);
            return false;
        }
        if(_showCenter&&_center.ReleasePinnedHour())return false;
        if(_showCenter){SetCenter(false);return false;}
        return true;
    }
    private void FocusAfterLayout(Button? target)
    {
        if(target==null)return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
        {
            if(IsOpen&&target.IsLoaded&&target.IsEnabled)target.Focus(FocusState.Programmatic);
        });
    }
    private void TrackInfoFlyout(FlyoutBase flyout)
    {
        if(ReferenceEquals(_activeInfoFlyout,flyout))return;
        _activeInfoFlyout?.Hide();
        _activeInfoFlyout=flyout;
        flyout.Closed-=InfoFlyoutClosed;
        flyout.Closed+=InfoFlyoutClosed;
    }
    private void InfoFlyoutClosed(object? sender,object args)
    {
        if(sender is not FlyoutBase flyout)return;
        flyout.Closed-=InfoFlyoutClosed;
        if(ReferenceEquals(_activeInfoFlyout,flyout))_activeInfoFlyout=null;
    }

    private void CancelCitySearch(bool restore=true)
    {
        ++_searchVersion;
        var request=_citySearchRequest;
        if(request==null)return;
        _citySearchRequest=null;
        request.Cancel();
        if(_searchGo!=null)_searchGo.IsEnabled=true;
        if(restore)ShowSavedMatches(_search.Text.Trim());
    }

    private List<City> ShowSavedMatches(string query)
    {
        var saved=App.Instance.Prefs.Favorites.Where(city=>query.Length>0&&
            $"{city.Name} {city.Region}".Contains(query,StringComparison.CurrentCultureIgnoreCase)).ToList();
        _results.Children.Clear();
        _searchStatus.Text=saved.Count>0?"已保存城市":"";
        foreach(var entry in saved)AddCityResult(entry,true);
        return saved;
    }

    private void AddCityResult(City city,bool saved)
    {
        var button=new Button{Content=$"{(saved?"已保存":"添加")} · {city.DisplayName}",
            HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Left};
        Ui.CommandFeedback(button);
        ToolTipService.SetToolTip(button,city.DisplayName);
        button.Click+=(_,_)=>ConfirmCity(city);
        _results.Children.Add(button);
    }

    private async Task Search()
    {
        if(_citySearchRequest!=null||!IsOpen||!_searchReveal.Expanded)return;
        var version=++_searchVersion;
        var query=_search.Text.Trim();
        var saved=ShowSavedMatches(query);
        void Report(string message)
        {
            _searchStatus.Text=message;
            if(IsOpen&&_searchReveal.Expanded)_searchReveal.SetExpanded(true,Ui.MotionEnabled);
        }
        if(query.Length<2){Report(saved.Count>0?"已保存城市":"请输入至少两个字符");return;}
        using var request=new CancellationTokenSource();
        _citySearchRequest=request;
        if(_searchGo!=null)_searchGo.IsEnabled=false;
        Report("正在查找城市…");
        try
        {
            var cities=await App.Instance.Weather.Search(query,request.Token);
            if(version!=_searchVersion||request.IsCancellationRequested)return;
            foreach(var city in cities.Where(city=>!saved.Any(item=>SavedCities.Same(item,city))))AddCityResult(city,false);
            Report(_results.Children.Count>0?"请选择城市":"没有找到城市，试试完整名称或拼音");
        }
        catch(OperationCanceledException) when(request.IsCancellationRequested){}
        catch(Exception ex)
        {
            if(version!=_searchVersion)return;
            Report("暂时无法搜索城市，请检查网络后重试");
            App.Log("city search",ex);
        }
        finally{if(ReferenceEquals(_citySearchRequest,request)){_citySearchRequest=null;if(_searchGo!=null)_searchGo.IsEnabled=true;}}
    }
    internal void Render()
    {
        _renderPending=true;
        ScheduleRender();
    }
    private void ScheduleRender()
    {
        if(!_renderPending||_renderQueued||_rendering||IsRevealing)return;
        _renderQueued=DispatcherQueue.TryEnqueue(()=>
        {
            _renderQueued=false;
            FlushRender(resize:true);
        });
    }
    private void FlushRender(bool resize)
    {
        if(!_renderPending||_rendering||IsRevealing)return;
        _renderPending=false;
        RenderCore(resize);
    }
    internal void UpdateStatus()
    {
        if(_status==null){Render();return;}
        var app=App.Instance;
        _status.Text=WeatherHeaderText.Status(app.WeatherStatus);
        ToolTipService.SetToolTip(_status,app.WeatherStatus);
        if(_refresh!=null)_refresh.IsEnabled=app.Prefs.City!=null&&!_refreshingWeather&&!app.WeatherUpdating;
        if(_retryWeather!=null)_retryWeather.IsEnabled=!_refreshingWeather&&!app.WeatherUpdating;
        if(_cachedNotice!=null&&app.WeatherUpdating)
        {
            if(_cachedIcon!=null)_cachedIcon.Glyph="\uE72C";
            _cachedNotice.Text=$"正在更新，仍显示 {_cachedNotice.Tag} 的天气";
        }
        if(app.Forecast==null||_cachedNotice!=null&&!app.WeatherUpdating)Render();
    }
    private void RenderCore(bool resize=true)
    {
        if(_rendering){Render();return;}
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        _rendering=true;
        try
        {
            BuildContent();
            if(resize&&IsOpen)App.Instance.PositionFlyout(this,PreferredWidth,PreferredHeight());
        }
        finally
        {
            _rendering=false;
            ScheduleRender();
        }
        App.Trace("weather-ui",$"render {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}ms");
    }
    private void BuildContent()
    {
        var app=App.Instance;
        var f=app.Forecast;
        var identity=CenterIdentity();
        if(_visibleIdentity!=identity)
        {
            _activeInfoFlyout?.Hide();
            _visibleIdentity=identity;
            _overviewOffset=0;
        }
        if((app.Prefs.City==null||f==null)&&_showCenter)
        {
            _detailRequest?.Cancel();
            _detailError=null;
            _detailErrorWeather=null;
            _showCenter=false;
            _sharedPageHeight=null;
            _center.StopAnimations();
            _atmosphere.SetActive(IsOpen);
            ResetPageStage();
        }
        _centerToggle.Visibility=_showCenter||(f!=null&&app.Prefs.City!=null)?Visibility.Visible:Visibility.Collapsed;
        if(_centerToggle.Visibility==Visibility.Collapsed)_centerToggleHovered=false;
        UpdateCenterToggle();
        _cachedNotice=null;_cachedIcon=null;_retryWeather=null;
        var header=_header;header.Children.Clear();
        var top=new Grid{ColumnSpacing=7};top.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});top.ColumnDefinitions.Add(new(){Width=GridLength.Auto});top.Children.Add(CitySwitcher());
        var tools=Ui.Row(2);
        var refresh=_refresh=Ui.IconButton("\uE72C","更新天气",async(_,_)=>await RefreshWeather());if(refresh.Content is FontIcon refreshIcon)refreshIcon.FontSize=15;refresh.IsEnabled=app.Prefs.City!=null&&!_refreshingWeather&&!app.WeatherUpdating;tools.Children.Add(refresh);
        tools.Children.Add(Ui.More(("选择城市",(_,_)=>ToggleSearch()),(KeepOpen?"取消固定":"固定浮窗",(_,_)=>{KeepOpen=!KeepOpen;Render();}),("设置",(_,_)=>app.OpenSettings()),("关闭",(_,_)=>HideSurface())));
        foreach(var button in tools.Children.OfType<Button>()){button.Width=button.Height=28;button.MinWidth=button.MinHeight=0;}
        Grid.SetColumn(tools,1);top.Children.Add(tools);header.Children.Add(top);
        // Some providers expose credits as a button. The row needs the same
        // minimum height while showing plain text, a new city's data, or a placeholder.
        const double metadataHeight=18;
        var metadata=new Grid{MinHeight=metadataHeight};
        metadata.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        for(var i=0;i<3;i++)metadata.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        if(f!=null)
        {
            var sourceLabel=Ui.Text(f.Source,11,.7);
            ToolTipService.SetToolTip(sourceLabel,f.Source);
            sourceLabel.MaxWidth=140;sourceLabel.TextWrapping=TextWrapping.NoWrap;sourceLabel.TextTrimming=TextTrimming.CharacterEllipsis;
            sourceLabel.VerticalAlignment=VerticalAlignment.Center;
            var notes=(f.Attributions??[]).Concat(f.ProviderNote??[]).Where(note=>!string.IsNullOrWhiteSpace(note)).ToArray();
            FrameworkElement source=sourceLabel;
            if(notes.Length>0)
            {
                var sources=new Button{Content=sourceLabel,Background=Ui.Brush(Colors.Transparent),BorderThickness=new Thickness(0),
                    Padding=new Thickness(0),MinHeight=metadataHeight,VerticalAlignment=VerticalAlignment.Center};
                ToolTipService.SetToolTip(sources,"数据来源 · "+f.Source);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(sources,"数据来源 · "+f.Source);
                Ui.CommandFeedback(sources);
                sources.Click+=(_,_)=>{
                    var details=Ui.Stack(8);details.Children.Add(Ui.Text(f.Source,16));
                    foreach(var note in notes)details.Children.Add(Ui.Text(note,12,.8));
                    var flyout=new Flyout{Content=new ScrollViewer{Content=details,Width=300,MaxHeight=260,
                        HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled}};
                    TrackInfoFlyout(flyout);
                    flyout.ShowAt(sources);
                };
                source=sources;
            }
            Grid.SetColumn(source,1);metadata.Children.Add(source);
            var separator=Ui.Text("·",11,.7);separator.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(separator,2);metadata.Children.Add(separator);
        }
        _status=Ui.StatusText(WeatherHeaderText.Status(app.WeatherStatus),11);_status.MaxWidth=288;_status.TextWrapping=TextWrapping.NoWrap;_status.TextTrimming=TextTrimming.CharacterEllipsis;_status.VerticalAlignment=VerticalAlignment.Center;ToolTipService.SetToolTip(_status,app.WeatherStatus);Grid.SetColumn(_status,3);metadata.Children.Add(_status);header.Children.Add(metadata);
        // The left side of the source/time row stays available while Windows
        // locates the user. A separate row would resize the taskbar flyout twice.
        if(!string.IsNullOrWhiteSpace(app.LocationStatus))
        {
            var message=app.LocationStatus;
            var label=message.StartsWith("尚未获得定位权限",StringComparison.Ordinal)
                ?"请在 Windows 设置中允许定位":message;
            var location=Ui.StatusText(label,11);
            location.TextWrapping=TextWrapping.NoWrap;
            location.TextTrimming=TextTrimming.CharacterEllipsis;
            location.VerticalAlignment=VerticalAlignment.Center;
            location.Margin=new Thickness(0,0,8,0);
            ToolTipService.SetToolTip(location,message);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(location,message);
            metadata.Children.Add(location);
        }
        header.Children.Add(_searchReveal);
        if(app.Prefs.City==null){_searchReveal.SetExpanded(true,false);DispatcherQueue.TryEnqueue(()=>{if(IsOpen&&_search.IsLoaded)_search.Focus(FocusState.Programmatic);});}
        if(_showCenter)
        {
            _weatherLight.Visibility=Visibility.Collapsed;
            RefreshCenter();_=LoadDetails();
            return;
        }
        _tenDayEntry=null;
        _overviewReadings.Child=null;
        _overviewReadings.Visibility=Visibility.Collapsed;
        _rainPreview?.SetActive(false);_rainPreview=null;
        _currentWeather=null;_weatherLight.Visibility=Visibility.Collapsed;_content.Children.Clear();
        if(app.Prefs.City==null)
        {
            AddStatus("\uE81D","先选一个城市","搜索城市或点定位，查看当地天气",false);
            return;
        }
        if(f==null)
        {
            if(app.WeatherUpdating&&!AccessibilityMode.HighContrast)_content.Children.Add(WeatherPlaceholder());
            else if(app.WeatherUpdating)AddStatus("\uE72C","正在更新天气",app.Prefs.City.Name,false);
            else AddStatus("\uE7BA","暂时无法获取天气","检查网络后重试，或选择其他城市",true);
            return;
        }
        var forecastNow=DateTimeOffset.UtcNow;
        var zone=WeatherClock.CityZone(f,app.Prefs.City);
        var days=WeatherClock.UpcomingDays(f,app.Prefs.City,forecastNow,5);
        var today=WeatherClock.Today(forecastNow,zone);
        var refreshFailed=app.WeatherStatus.StartsWith("更新失败",StringComparison.Ordinal);
        var isStale=(forecastNow-(f.ObservedAt??new DateTimeOffset(f.Updated))).TotalHours>2;
        if(isStale&&app.WeatherUpdating)
        {
            // Show the age of the cached reading while the new city's request is
            // pending. Reserve the full retry banner for an actionable result.
            var time=WeatherClock.Local(f.ObservedAt??new DateTimeOffset(f.Updated),zone).ToString("M/d HH:mm");
            _status.Text=$"正在更新 · 暂用 {time} 的天气";
            ToolTipService.SetToolTip(_status,_status.Text);
        }
        else if(refreshFailed||isStale)
        {
            var title=refreshFailed?"更新失败":"实况已过期";
            var time=WeatherClock.Local(f.ObservedAt??new DateTimeOffset(f.Updated),zone).ToString("M/d HH:mm");
            if(refreshFailed&&_status!=null)_status.Text="已缓存";
            var banner=new Grid{ColumnSpacing=8};
            banner.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            banner.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            banner.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            var icon=_cachedIcon=Ui.Icon("\uE7BA",16);
            icon.VerticalAlignment=VerticalAlignment.Center;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(icon,Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            banner.Children.Add(icon);
            var note=_cachedNotice=Ui.StatusText($"{title}，仍显示 {time} 的天气");
            note.Tag=time;note.Opacity=1;note.VerticalAlignment=VerticalAlignment.Center;
            Grid.SetColumn(note,1);banner.Children.Add(note);
            var action=_retryWeather=new Button{Content="重试",IsEnabled=!app.WeatherUpdating&&!_refreshingWeather};
            Ui.CommandFeedback(action);
            action.Click+=async(_,_)=>await RefreshWeather();
            Grid.SetColumn(action,2);banner.Children.Add(action);
            var card=Ui.DataCard(banner,8,10);card.Padding=new Thickness(12,7,8,7);
            _content.Children.Add(card);
        }
        // The compact city header no longer needs the previous double section gap.
        var current=new Grid{ColumnSpacing=12,Margin=new Thickness(0,-4,0,0)};
        current.ColumnDefinitions.Add(new(){Width=new GridLength(68)});current.ColumnDefinitions.Add(new(){Width=GridLength.Auto});current.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        _currentWeather=current;current.Loaded+=(_,_)=>PositionLight();current.SizeChanged+=(_,_)=>PositionLight();_atmosphere.Update(f.Code,f.IsDay,app.Prefs.Animations);
        current.Children.Add(new WeatherGlyph(f.Code,f.IsDay,68){VerticalAlignment=VerticalAlignment.Center,RenderTransform=new TranslateTransform{Y=-2}});
        var temperature=Ui.Tabular(Ui.Text(app.Temperature(f.Temperature)+(app.Prefs.Fahrenheit?"F":"C"),52));temperature.FontWeight=Microsoft.UI.Text.FontWeights.Light;temperature.TextWrapping=TextWrapping.NoWrap;Grid.SetColumn(temperature,1);current.Children.Add(temperature);
        var info=Ui.Stack(5);info.VerticalAlignment=VerticalAlignment.Center;
        var alerts=WeatherAlerts.Current(f.Alerts,DateTimeOffset.UtcNow);
        if(Environment.GetCommandLineArgs().Contains("--inspect-weather-alerts")){
            var now=DateTimeOffset.UtcNow;alerts=WeatherAlerts.Current(new[]{new WeatherAlert("preview-rain","暴雨","orange","界面测试：暴雨橙色预警","这条数据只用于检查预警浮窗的排布，不是当前城市的实况预警。","测试防御指引区域。","界面测试 · 非实况预警","测试地区",now.AddMinutes(-10),now.AddMinutes(-10),now.AddHours(2)),new WeatherAlert("preview-wind","大风","blue","界面测试：大风蓝色预警","测试多条预警的排序与阅读。","","界面测试 · 非实况预警","测试地区",now.AddMinutes(-5),now.AddMinutes(-5),now.AddHours(1))},now);
        }
        var displayAlerts=alerts.DistinctBy(a=>(a.Event,a.Level)).ToArray();
        var condition=new Grid{ColumnSpacing=6};
        condition.ColumnDefinitions.Add(new(){Width=displayAlerts.Length==0?new GridLength(1,GridUnitType.Star):GridLength.Auto,
            MaxWidth=displayAlerts.Length==0?double.PositiveInfinity:96});
        condition.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        var conditionName=Ui.Text(f.ConditionText??WeatherNames.Describe(f.Code),17);
        conditionName.FontWeight=Microsoft.UI.Text.FontWeights.Medium;
        ToolTipService.SetToolTip(conditionName,conditionName.Text);
        conditionName.TextWrapping=TextWrapping.NoWrap;
        conditionName.TextTrimming=TextTrimming.CharacterEllipsis;condition.Children.Add(conditionName);
        if(displayAlerts.Length>0)
        {
            var badges=new Grid{ColumnSpacing=4};
            var count=0;
            void UpdateBadges(double width)
            {
                var visible=Math.Min(width>=184?2:1,displayAlerts.Length);
                if(count!=visible)
                {
                    count=visible;
                    badges.Children.Clear();
                    badges.ColumnDefinitions.Clear();
                    for(var i=0;i<visible;i++)
                    {
                        badges.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
                        var badge=WeatherAlertBadge.Create(alerts,displayAlerts[i].Id,i==visible-1?alerts.Count-visible:0,TrackInfoFlyout);
                        Grid.SetColumn(badge,i);
                        badges.Children.Add(badge);
                    }
                }
                var maxBadgeWidth=Math.Clamp((width-badges.ColumnSpacing*(visible-1))/visible,0,155);
                foreach(var badge in badges.Children.OfType<Button>())badge.MaxWidth=maxBadgeWidth;
            }
            Grid.SetColumn(badges,1);
            condition.Children.Add(badges);
            UpdateBadges(200);
            badges.SizeChanged+=(_,e)=>UpdateBadges(e.NewSize.Width);
        }
        info.Children.Add(condition);
        if(days.FirstOrDefault(d=>d.Date.Date==today) is {} todayForecast)
        {
            var rangeLine=Ui.Tabular(Ui.Text($"最低 {app.Temperature(todayForecast.Min)}  最高 {app.Temperature(todayForecast.Max)} · 体感 {app.Temperature(f.FeelsLike)}",12,.78));
            rangeLine.TextWrapping=TextWrapping.NoWrap;rangeLine.TextTrimming=TextTrimming.CharacterEllipsis;ToolTipService.SetToolTip(rangeLine,rangeLine.Text);
            info.Children.Add(rangeLine);
        }
        Grid.SetColumn(info,2);current.Children.Add(info);_content.Children.Add(current);
        _rainPreview=new RainPreview(f,zone,forecastNow);_content.Children.Add(_rainPreview);
        _rainPreview.SetActive(IsOpen);
        var hourly=Ui.Stack(5);var ht=Ui.Text("未来 24 小时",15);ht.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;hourly.Children.Add(ht);
        var future=WeatherClock.FutureHours(f,zone?.Id,forecastNow);
        var observations=WeatherClock.IsFreshObservation(f,forecastNow)?
            future.Prepend(new HourForecast(WeatherClock.Local(forecastNow,zone),f.Temperature,f.Code,null,f.IsDay,IsObservation:true)).ToArray():future;
        hourly.Children.Add(observations.Length==0?Ui.Text("暂时没有未来 24 小时的预报",12,.75):new HourlyForecastView(observations));_content.Children.Add(Section(hourly));
        var daily=Ui.Stack(4);
        var dt=Ui.Text(days.Count>0?$"{days.Count} 天天气预报":"逐日预报",15);
        dt.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;dt.VerticalAlignment=VerticalAlignment.Center;
        var dayHeader=new Grid{ColumnSpacing=8};
        dayHeader.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        dayHeader.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        dayHeader.Children.Add(dt);daily.Children.Add(dayHeader);
        if(days.Count>0)
        {
            _tenDayEntry=new Button{Content="十日详报 ›",FontSize=12,Padding=new Thickness(6,2,6,2),MinHeight=24,
                CornerRadius=new CornerRadius(8),Background=Ui.Brush(Colors.Transparent),BorderThickness=new Thickness(0),
                HorizontalAlignment=HorizontalAlignment.Right,Opacity=.78};
            Ui.CommandFeedback(_tenDayEntry);_tenDayEntry.Click+=(_,_)=>SetCenter(true,2);
            Grid.SetColumn(_tenDayEntry,1);
            dayHeader.Children.Add(_tenDayEntry);
        }
        else daily.Children.Add(Ui.Text("暂时没有未来日期的预报",12,.75));
        var min=days.Count>0?days.Min(d=>d.Min):0;var max=days.Count>0?days.Max(d=>d.Max):1;
        foreach(var d in days){var row=new Grid{ColumnSpacing=8,MinHeight=28};
            row.ColumnDefinitions.Add(new(){Width=new GridLength(2,GridUnitType.Star),MinWidth=68,MaxWidth=112});
            row.ColumnDefinitions.Add(new(){Width=new GridLength(30)});
            row.ColumnDefinitions.Add(new(){Width=new GridLength(36)});
            row.ColumnDefinitions.Add(new(){Width=new GridLength(3,GridUnitType.Star)});
            row.ColumnDefinitions.Add(new(){Width=new GridLength(36)});
            var date=Ui.Row(0);var day=Ui.Text(WeatherClock.DayLabel(d.Date,today),13.5);day.TextWrapping=TextWrapping.NoWrap;date.Children.Add(day);var calendar=Ui.Tabular(Ui.Text(" "+d.Date.ToString("M/d",System.Globalization.CultureInfo.InvariantCulture),11,.65));calendar.TextWrapping=TextWrapping.NoWrap;date.Children.Add(calendar);row.Children.Add(date);var ic=new WeatherGlyph(d.Code,true,24){HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(ic,1);row.Children.Add(ic);var lo=Ui.Tabular(Ui.Text(app.Temperature(d.Min),13.5,.65));lo.TextWrapping=TextWrapping.NoWrap;lo.HorizontalAlignment=HorizontalAlignment.Right;Grid.SetColumn(lo,2);row.Children.Add(lo);
            var range=TemperaturePalette.RangeTrack(d.Min,d.Max,min,max,ColorHelper.FromArgb(28,125,125,125));
            Grid.SetColumn(range,3);row.Children.Add(range);
            var hi=Ui.Tabular(Ui.Text(app.Temperature(d.Max),13.5));hi.TextWrapping=TextWrapping.NoWrap;hi.HorizontalAlignment=HorizontalAlignment.Right;Grid.SetColumn(hi,4);row.Children.Add(hi);daily.Children.Add(row);}
        _content.Children.Add(Section(daily));

        var humidityNote=f.Humidity switch{<35=>"干燥",<=70=>"适度",_=>"潮湿"};
        var humidity=Summary("湿度 · 相对",$"{f.Humidity:0}%",2,humidityNote);
        var windValue=WindUnits.Value(f.Wind,app.Prefs.WindMetersPerSecond,app.Prefs.WindBeaufort);
        var wind=Summary($"风速 · {WindUnits.Label(app.Prefs.WindMetersPerSecond,app.Prefs.WindBeaufort)}",
            windValue?.ToString("0.#")??"—",0,windValue.HasValue?WindUnits.Direction(f.WindDirection):null);
        var airShort=f.Aqi.HasValue?WeatherAir.Caption(f):null;
        var air=Summary($"空气 · {f.AqiStandard}",f.Aqi?.ToString("0")??"—",1,airShort);
        ToolTipService.SetToolTip(air,WeatherAir.Caption(f));
        var uvNote=f.UvIndex is {} uv&&double.IsFinite(uv)&&uv>=0
            ?uv switch{<3=>"弱",<6=>"中等",<8=>"强",<11=>"很强",_=>"极强"}
            :null;
        var ultraviolet=Summary("紫外线 · UVI",uvNote!=null?f.UvIndex?.ToString("0.#")??"—":"—",4,uvNote);
        ToolTipService.SetToolTip(ultraviolet,uvNote??"暂无数据");

        // Reserve the last column under the stationary toggle so it does not cover the readings.
        var bottomBar=new Grid{ColumnSpacing=6,Margin=new Thickness(0,4,0,CenterToggleBottom),MinHeight=CenterToggleHeight};
        for(var i=0;i<4;i++)bottomBar.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        bottomBar.ColumnDefinitions.Add(new(){Width=new GridLength(CenterToggleWidth)});
        bottomBar.Children.Add(humidity);
        Grid.SetColumn(wind,1);bottomBar.Children.Add(wind);
        Grid.SetColumn(air,2);bottomBar.Children.Add(air);
        Grid.SetColumn(ultraviolet,3);bottomBar.Children.Add(ultraviolet);
        _overviewReadings.Child=Section(bottomBar);
        _overviewReadings.Visibility=Visibility.Visible;
    }

    private void UpdateCenterToggle(bool animateFace=false,bool forceSyncFace=false)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_centerToggle,_showCenter?"返回天气总览":"打开气象详情");
        var dark=Root.ActualTheme==ElementTheme.Dark;
        _dataToggleIcon.Foreground=_dataToggleText.Foreground=
            _backToggleIcon.Foreground=_backToggleText.Foreground=AccentTheme.ReadableInk(dark);
        var active=_centerToggleHovered||_centerToggle.FocusState==FocusState.Keyboard;
        _backToggleIcon.Opacity=_backToggleText.Opacity=active?1:.64;
        _centerTogglePlate.Background=active?_entryHover:_showCenter?_returnFill:_entryFill;
        _centerTogglePlate.BorderBrush=active?_entryHoverBorder:_showCenter?_returnBorder:_entryBorder;

        var stateChanged=_toggleFaceShownCenter!=_showCenter;
        _toggleFaceShownCenter=_showCenter;
        if(!stateChanged&&!forceSyncFace)return;
        var doAnimate=animateFace&&stateChanged&&IsOpen&&App.Instance.Prefs.Animations&&Ui.SystemAnimationsEnabled;
        AnimateToggleFace(_dataToggleFace,visible:!_showCenter,slideOutLeft:_showCenter,animate:doAnimate);
        AnimateToggleFace(_backToggleFace,visible:_showCenter,slideOutLeft:_showCenter,animate:doAnimate);
    }

    private static void AnimateToggleFace(FrameworkElement face,bool visible,bool slideOutLeft,bool animate)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(face,true);
        var visual=ElementCompositionPreview.GetElementVisual(face);
        var center=new Vector3((float)(face.ActualWidth>0?face.ActualWidth/2:CenterToggleWidth/2),
            (float)(face.ActualHeight>0?face.ActualHeight/2:CenterToggleHeight/2),0);
        visual.CenterPoint=center;
        if(!animate)
        {
            visual.StopAnimation("Opacity");
            visual.StopAnimation("Scale");
            visual.StopAnimation("Translation");
            visual.Opacity=visible?1f:0f;
            visual.Scale=visible?Vector3.One:new Vector3(.82f,.82f,1f);
            visual.Properties.InsertVector3("Translation",Vector3.Zero);
            return;
        }
        var compositor=visual.Compositor;
        var ease=compositor.CreateCubicBezierEasingFunction(new Vector2(.22f,1f),new Vector2(.36f,1f));
        var duration=TimeSpan.FromMilliseconds(visible?240:200);
        var shiftOut=slideOutLeft?-7f:7f;
        var shiftIn=slideOutLeft?7f:-7f;

        var fade=compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1,visible?1f:0f,ease);
        fade.Duration=duration;
        visual.StartAnimation("Opacity",fade);

        var scale=compositor.CreateVector3KeyFrameAnimation();
        if(visible)scale.InsertKeyFrame(0,new Vector3(.80f,.80f,1f));
        scale.InsertKeyFrame(1,visible?Vector3.One:new Vector3(.80f,.80f,1f),ease);
        scale.Duration=duration;
        visual.StartAnimation("Scale",scale);

        var shift=compositor.CreateVector3KeyFrameAnimation();
        if(visible)shift.InsertKeyFrame(0,new Vector3(shiftIn,0,0));
        shift.InsertKeyFrame(1,visible?Vector3.Zero:new Vector3(shiftOut,0,0),ease);
        shift.Duration=duration;
        visual.StartAnimation("Translation",shift);
    }

    // Mirror the measured overview without showing invented observations or dates.
    private static StackPanel WeatherPlaceholder()
    {
        var panel=Ui.Stack(10);
        panel.Tag="weather-loading";panel.IsHitTestVisible=false;
        var now=Ui.Row(16);now.Height=68;
        var circle=Ui.Placeholder(52,52);circle.CornerRadius=new CornerRadius(26);
        now.Children.Add(circle);now.Children.Add(Ui.Placeholder(86,38));
        var conditions=Ui.PlaceholderLines(68,140);conditions.VerticalAlignment=VerticalAlignment.Center;
        now.Children.Add(conditions);
        panel.Children.Add(now);
        panel.Children.Add(Ui.Placeholder(double.NaN,94,.52));
        panel.Children.Add(Ui.Hairline());
        panel.Children.Add(Ui.Placeholder(98,13));
        var hours=Ui.Row(27);
        hours.HorizontalAlignment=HorizontalAlignment.Center;hours.Height=113;
        for(var i=0;i<8;i++)
        {
            var hour=Ui.Stack(16);hour.VerticalAlignment=VerticalAlignment.Center;
            hour.Children.Add(Ui.Placeholder(28,10));
            hour.Children.Add(Ui.Placeholder(28,24,.7));
            hour.Children.Add(Ui.Placeholder(28,9,.7));
            hours.Children.Add(hour);
        }
        panel.Children.Add(hours);
        panel.Children.Add(Ui.Hairline());
        panel.Children.Add(Ui.Placeholder(84,13));
        for(var i=0;i<5;i++)
        {
            var day=Ui.Row(26);day.Height=20;
            day.Children.Add(Ui.Placeholder(76,10));day.Children.Add(Ui.Placeholder(23,18,.7));
            day.Children.Add(Ui.Placeholder(228,8,.68));day.Children.Add(Ui.Placeholder(28,10));
            panel.Children.Add(day);
        }
        panel.Children.Add(Ui.Hairline());
        // Leave a little room for DPI rounding so a temporary scroll thumb
        // does not appear while swapping from live readings to the skeleton.
        var readings=Ui.Row(25);readings.Height=55;
        for(var i=0;i<4;i++)readings.Children.Add(Ui.PlaceholderLines(78,53));
        panel.Children.Add(readings);
        Ui.PulsePreview(panel);
        return panel;
    }

    private void AddStatus(string glyph,string title,string message,bool showRetry)
    {
        var panel=Ui.StateMessage(glyph,title,message);
        panel.Margin=new Thickness(12,25,12,36);
        if(showRetry)
        {
            var retry=_retryWeather=new Button{Content="重试",HorizontalAlignment=HorizontalAlignment.Center,
                MinWidth=86,IsEnabled=!_refreshingWeather,Margin=new Thickness(0,6,0,0)};
            Ui.CommandFeedback(retry);
            retry.Click+=async(_,_)=>await RefreshWeather();
            panel.Children.Add(retry);
        }
        _content.Children.Add(panel);
    }
    internal double PreferredHeight()
    {
        FlushRender(resize:false);
        // Keep the anchored window at its overview size while inside center view unless search expands.
        if(_showCenter&&!_searchReveal.Expanded&&!_searchReveal.Animating&&_sharedPageHeight is {} sharedHeight)return sharedHeight;
        var width=PreferredWidth-44;
        _header.Measure(new Size(width,double.PositiveInfinity));
        if(_showCenter&&_sharedPageHeight is {} centerHeight)
            return centerHeight+Math.Max(0,_header.DesiredSize.Height-_centerSearchBaseHeader);
        _content.Measure(new Size(width,double.PositiveInfinity));
        _overviewReadings.Measure(new Size(width,double.PositiveInfinity));
        var height=_header.DesiredSize.Height+_content.DesiredSize.Height+_overviewReadings.DesiredSize.Height+37;
        var app=App.Instance;
        if(!_showCenter&&!_searchReveal.Expanded&&!_searchReveal.Animating)
        {
            // Keep the last settled size through intermediate city/cache states.
            // First load, search expansion and the final forecast still measure normally.
            if(app.Prefs.City!=null&&app.WeatherUpdating&&_lastOrdinaryHeight>0)
                height=_lastOrdinaryHeight;
            else if(!app.WeatherUpdating)
                _lastOrdinaryHeight=app.Forecast!=null?height:0;
            _overviewPlacementHeight=height;
        }
        return height;
    }
    internal bool IsRevealing=>_searchReveal.Animating;
    private void ResizeContent()
    {
        if(_rendering)return;
        if(IsOpen)App.Instance.PositionFlyout(this,PreferredWidth,PreferredHeight());
    }
    private void ResetPageStage()
    {
        ++_pageSlideRevision;
        _pageBatch?.Dispose();_pageBatch=null;
        _pageSliding=false;
        static void ClearVisual(UIElement el)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(el,true);
            var v=ElementCompositionPreview.GetElementVisual(el);
            v.StopAnimation("Translation");
            v.StopAnimation("Opacity");
            v.Properties.InsertVector3("Translation",Vector3.Zero);
            v.Opacity=1;
            el.IsHitTestVisible=true;
        }
        ClearVisual(_overview);
        ClearVisual(_center);
        _overview.Visibility=_showCenter?Visibility.Collapsed:Visibility.Visible;
        _center.Visibility=_showCenter?Visibility.Visible:Visibility.Collapsed;
        UpdateCenterToggle(animateFace:false,forceSyncFace:true);
    }

    private void SetCenter(bool show,int section=0)
    {
        try{SetCenterCore(show,section);}
        catch(Exception ex){App.Log("weather-page",ex);ResetPageStage();}
    }

    private void SetCenterCore(bool show,int section)
    {
        if(_showCenter==show)return;
        if(show&&(App.Instance.Prefs.City==null||App.Instance.Forecast==null))return;
        if(show)
        {
            _sharedPageHeight??=_overviewPlacementHeight>0?_overviewPlacementHeight:PreferredHeight();
            _header.Measure(new Size(PreferredWidth-44,double.PositiveInfinity));
            _centerSearchBaseHeader=_header.DesiredSize.Height;
            _overviewOffset=_normalPage.VerticalOffset;
            _entrySection=section;
        }
        else
        {
            _detailRequest?.Cancel();
            _detailError=null;
            _detailErrorWeather=null;
            _sharedPageHeight=null;
            _center.StopAnimations();
        }
        // Switching between views doesn't change the city chips or query. Keep
        // the live header, including keyboard focus and the in-flight search.
        var reuseHeader=show&&!_renderPending&&_status!=null&&_visibleIdentity==CenterIdentity();
        void PreparePage()
        {
            if(!reuseHeader){RenderCore(resize:false);return;}
            _weatherLight.Visibility=Visibility.Collapsed;
            RefreshCenter();_=LoadDetails();
        }
        _showCenter=show;
        var revision=VisibilityRevision;
        var animate=IsOpen&&Ui.MotionEnabled;
        var wasSliding=_pageSliding;
        var slideRevision=++_pageSlideRevision;
        _pageBatch?.Dispose();_pageBatch=null;

        _atmosphere.SetActive(IsOpen&&!show);
        if(show)_rainPreview?.SetActive(false);
        _renderPending=false;
        UpdateCenterToggle(animateFace:animate);

        if(!animate)
        {
            _pageSliding=false;
            _center.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            _overview.Visibility=show?Visibility.Collapsed:Visibility.Visible;
            ResetPageStage();
            PreparePage();
            if(show)_center.Jump(section,instant:true);
            else ResizeContent();
            if(!IsOpen)return;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
            {
                if(VisibilityRevision!=revision||!IsOpen||_showCenter!=show)return;
                if(show)_center.FocusSection(section);
                else
                {
                    _normalPage.ChangeView(null,Math.Min(_overviewOffset,_normalPage.ScrollableHeight),null,true);
                    (_entrySection==2?_tenDayEntry:_centerToggle)?.Focus(FocusState.Programmatic);
                }
            });
            return;
        }

        // Keep both pages visible during the horizontal pull so neither flashes blank.
        var outgoing=show?(UIElement)_overview:_center;
        var incoming=show?(UIElement)_center:_overview;
        _overview.Visibility=Visibility.Visible;
        _center.Visibility=Visibility.Visible;
        outgoing.IsHitTestVisible=false;
        incoming.IsHitTestVisible=true;

        PreparePage();
        if(_showCenter!=show)return;
        if(show)_center.Jump(section,instant:true);
        else _normalPage.ChangeView(null,Math.Min(_overviewOffset,_normalPage.ScrollableHeight),null,true);

        var distance=(float)Math.Max(220,_pageStage.ActualWidth>1?_pageStage.ActualWidth:PreferredWidth-44);
        var outEnd=show?-distance:distance;
        var inStart=show?distance:-distance;

        ElementCompositionPreview.SetIsTranslationEnabled(outgoing,true);
        ElementCompositionPreview.SetIsTranslationEnabled(incoming,true);
        var outVisual=ElementCompositionPreview.GetElementVisual(outgoing);
        var inVisual=ElementCompositionPreview.GetElementVisual(incoming);
        var compositor=inVisual.Compositor;
        var ease=compositor.CreateCubicBezierEasingFunction(new Vector2(.22f,1f),new Vector2(.36f,1f));
        var duration=TimeSpan.FromMilliseconds(270);

        if(!wasSliding)
        {
            outVisual.StopAnimation("Translation");
            outVisual.StopAnimation("Opacity");
            outVisual.Properties.InsertVector3("Translation",Vector3.Zero);
            outVisual.Opacity=1f;

            inVisual.StopAnimation("Translation");
            inVisual.StopAnimation("Opacity");
            inVisual.Properties.InsertVector3("Translation",new Vector3(inStart,0,0));
            inVisual.Opacity=.38f;
        }

        _pageSliding=true;
        var batch=_pageBatch=compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        var outSlide=compositor.CreateVector3KeyFrameAnimation();
        outSlide.InsertKeyFrame(1,new Vector3(outEnd,0,0),ease);
        outSlide.Duration=duration;
        outVisual.StartAnimation("Translation",outSlide);

        var outFade=compositor.CreateScalarKeyFrameAnimation();
        outFade.InsertKeyFrame(1,.22f,ease);
        outFade.Duration=duration;
        outVisual.StartAnimation("Opacity",outFade);

        var inSlide=compositor.CreateVector3KeyFrameAnimation();
        inSlide.InsertKeyFrame(1,Vector3.Zero,ease);
        inSlide.Duration=duration;
        inVisual.StartAnimation("Translation",inSlide);

        var inFade=compositor.CreateScalarKeyFrameAnimation();
        inFade.InsertKeyFrame(1,1f,ease);
        inFade.Duration=duration;
        inVisual.StartAnimation("Opacity",inFade);

        batch.Completed+=(_,_)=>
        {
            if(slideRevision==_pageSlideRevision)FinishPageSlide();
        };
        batch.End();
        _=FinishPageSlideAfterDeadline(slideRevision);

        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
        {
            if(VisibilityRevision!=revision||!IsOpen||_showCenter!=show)return;
            if(show)_center.FocusSection(section);
            else
            {
                _normalPage.ChangeView(null,Math.Min(_overviewOffset,_normalPage.ScrollableHeight),null,true);
                (_entrySection==2?_tenDayEntry:_centerToggle)?.Focus(FocusState.Programmatic);
            }
        });
    }
    private async Task FinishPageSlideAfterDeadline(long revision)
    {
        try{await Task.Delay(670);if(revision==_pageSlideRevision&&_pageSliding)FinishPageSlide();}
        catch(Exception ex){App.Log("weather-page-complete",ex);}
    }

    private async Task RefreshWeather()
    {
        if(_refreshingWeather||App.Instance.Exiting||App.Instance.WeatherUpdating)return;
        _refreshingWeather=true;
        // Only a successful read replaces the identity-scoped cached details.
        _detailRequest?.Cancel();_detailError=null;_detailErrorWeather=null;
        if(_retryWeather!=null)_retryWeather.IsEnabled=false;
        if(_refresh!=null)_refresh.IsEnabled=false;
        try
        {
            await App.Instance.RefreshWeather();
            if(_showCenter)await LoadDetails(force:true);
        }
        catch(Exception ex){App.Log("weather-manual-refresh",ex);}
        finally{_refreshingWeather=false;Render();}
    }
    private void FinishPageSlide()
    {
        ResetPageStage();
        if(!_showCenter)ResizeContent();
    }
    private WeatherRequestIdentity? CenterIdentity()
    {
        var app=App.Instance;
        return app.Prefs.City is {} city?app.WeatherIdentity(city):null;
    }
    private void RefreshCenter()
    {
        var app=App.Instance;
        var identity=CenterIdentity();
        if(_detailRequestIdentity!=identity)_detailRequest?.Cancel();
        if(_detailRequestIdentity!=identity||_detailErrorWeather!=app.Forecast?.Updated)
        {
            _detailError=null;_detailErrorWeather=null;
        }
        var details=app.Forecast?.Source=="和风天气"&&_detailCache is {} cached&&cached.Identity==identity?cached.Data:null;
        var status=_detailRequestIdentity==identity?_detailError:null;
        if(status==null&&app.Forecast==null&&app.WeatherUpdating)status="正在加载天气数据…";
        if(status==null&&_detailRequest is {IsCancellationRequested:false})status="正在加载空气预报与生活指数…";
        if(status==null&&app.Forecast!=null&&(identity?.ProxyUrl==null||app.Forecast.Source!="和风天气"))status="当前天气来源不提供生活指数与空气预报。";
        _center.Refresh(app.Prefs.City,app.Forecast,details,status,status!=null&&status==_detailError);
    }
    private async Task LoadDetails(bool force=false)
    {
        var app=App.Instance;
        if(!_showCenter||!IsOpen||app.Exiting||app.Prefs.City is not {} city||app.Forecast?.Source!="和风天气"||
            CenterIdentity() is not {} identity||identity.ProxyUrl is not {} proxy)return;
        var now=DateTimeOffset.UtcNow;
        if(!force&&_detailCache is {} cached&&cached.Identity==identity&&now-cached.Loaded<TimeSpan.FromMinutes(30))return;
        if(_detailRequestIdentity==identity&&_detailRequest is {IsCancellationRequested:false})return;
        if(!force&&_detailRequestIdentity==identity&&_detailError!=null)return;
        _detailRequest?.Cancel();
        using var request=new CancellationTokenSource();
        _detailRequest=request;_detailRequestIdentity=identity;_detailError=null;_detailErrorWeather=null;
        bool IsCurrent()=>!request.IsCancellationRequested&&!app.Exiting&&_showCenter&&CenterIdentity()==identity&&app.Forecast?.Source=="和风天气";
        try
        {
            RefreshCenter();
            var data=await WeatherProxyClient.Details(city,proxy,request.Token);
            if(!IsCurrent())return;
            if(data.Forecast.Source!="和风天气")throw new InvalidDataException("气象详情来源已改变。");
            _detailCache=(identity,DateTimeOffset.UtcNow,data);
        }
        catch(OperationCanceledException) when(request.IsCancellationRequested){}
        catch(Exception ex) when(ex is System.Net.Http.HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or KeyNotFoundException or InvalidDataException or InvalidOperationException or FormatException)
        {
            if(IsCurrent()){_detailError="空气预报与生活指数暂时无法更新。";_detailErrorWeather=app.Forecast?.Updated;}
            App.Log("weather details",ex);
        }
        finally
        {
            if(ReferenceEquals(_detailRequest,request))
            {
                _detailRequest=null;
                if(IsCurrent()){RefreshCenter();ResizeContent();}
            }
        }
    }
    private WeatherRequestIdentity _detailRequestIdentity;
    private FrameworkElement CitySwitcher()
    {
        var app=App.Instance;var prefs=app.Prefs;
        var cities=Ui.Row(6);var saved=prefs.Favorites.ToList();
        FrameworkElement? reveal=null;
        var location=app.LocatedCity;var locationSelected=prefs.AutoLocateCity&&SavedCities.Same(location,prefs.City);var locationContent=Ui.Row(5);
        locationContent.Children.Add(Ui.Icon("\uE81D",12));if(location!=null){var name=Ui.Text(location.Name,12);name.TextWrapping=TextWrapping.NoWrap;locationContent.Children.Add(name);}
        var locate=new Button{Content=locationContent,Height=28,MinHeight=0,MinWidth=28,CornerRadius=new CornerRadius(14),Padding=location==null?new Thickness(0):new Thickness(10,4,10,4),BorderThickness=new Thickness(0),IsEnabled=!app.LocationBusy};
        Ui.PressFeedback(locate);Ui.SelectionState(locate,locationSelected);if(!locationSelected)locate.Background=Ui.Brush(ColorHelper.FromArgb(18,145,154,180));
        ToolTipService.SetToolTip(locate,app.LocationBusy?"正在读取系统位置":location==null?"定位当前城市":$"切换到定位城市 · {location.Name}");Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(locate,location==null?"定位当前城市":$"切换到定位城市：{location.Name}");
        locate.Click+=async(_,_)=>await app.UseSystemLocation();cities.Children.Add(locate);
        if(!prefs.AutoLocateCity&&prefs.City is {} current&&!saved.Any(c=>SavedCities.Same(c,current)))saved.Insert(0,current);
        foreach(var city in saved)
        {
            var selected=!prefs.AutoLocateCity&&SavedCities.Same(city,prefs.City);var content=Ui.Row(5);
            var name=Ui.Text(city.Name,12);name.TextWrapping=TextWrapping.NoWrap;content.Children.Add(name);
            var button=new Button{Content=content,Height=28,MinHeight=0,CornerRadius=new CornerRadius(15),BorderThickness=new Thickness(0),Padding=new Thickness(10,4,10,4),Background=selected?Ui.AccentBrush(46):Ui.Brush(ColorHelper.FromArgb(18,145,154,180))};
            Ui.CommandFeedback(button);
            if(selected){button.Resources["ButtonBackgroundPointerOver"]=Ui.AccentBrush(65);button.Resources["ButtonBackgroundPressed"]=Ui.AccentBrush(78);}
            ToolTipService.SetToolTip(button,city.DisplayName);Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,$"切换城市：{city.Name}");
            button.Click+=(_,_)=>{ConfirmCity(city);};
            if(SavedCities.Same(city,_revealCity))reveal=button;
            if(prefs.Favorites.Any(c=>SavedCities.Same(c,city)))
            {
                var menu=new MenuFlyout();
                var remove=new MenuFlyoutItem{Text="移除已保存城市"};
                remove.Click+=(_,_)=>app.RemoveSavedCity(city);
                menu.Items.Add(remove);
                menu.Opening+=(_,_)=>TrackInfoFlyout(menu);
                button.ContextFlyout=menu;
            }
            cities.Children.Add(button);
        }
        var add=_addCityButton=Ui.IconButton("\uE710","添加城市",(_,_)=>ToggleSearch());add.Width=add.Height=28;if(add.Content is FontIcon addIcon)addIcon.FontSize=15;
        var bar=new Grid{ColumnSpacing=6,HorizontalAlignment=HorizontalAlignment.Left};
        bar.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});bar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var scroll=new ScrollViewer{Content=cities,Height=28,HorizontalScrollMode=ScrollMode.Enabled,VerticalScrollMode=ScrollMode.Disabled,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Hidden,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled};
        scroll.AddHandler(UIElement.PointerWheelChangedEvent,new Microsoft.UI.Xaml.Input.PointerEventHandler((_,args)=>
        {
            if(scroll.ScrollableWidth<=0)return;
            var delta=args.GetCurrentPoint(scroll).Properties.MouseWheelDelta;
            var target=Math.Clamp(scroll.HorizontalOffset-delta/120d*52,0,scroll.ScrollableWidth);
            if(Math.Abs(target-scroll.HorizontalOffset)<.5)return;
            args.Handled=true;
            scroll.ChangeView(target,null,null,true);
        }),true);
        var viewport=new Grid{Height=28};
        viewport.Children.Add(scroll);
        bar.Children.Add(viewport);
        Grid.SetColumn(add,1);bar.Children.Add(add);
        MaskCityOverflow(viewport,scroll,cities,reveal);
        return bar;
    }
    private void MaskCityOverflow(Grid viewport,ScrollViewer scroll,StackPanel cities,FrameworkElement? reveal)
    {
        CompositionVisualSurface? surface=null;
        CompositionSurfaceBrush? sampler=null;
        var stops=new List<CompositionColorGradientStop>(4);
        CompositionLinearGradientBrush? fade=null;
        CompositionMaskBrush? mask=null;
        SpriteVisual? output=null;
        bool restoring=false;
        void ReleaseMask()
        {
            if(output!=null)
            {
                ElementCompositionPreview.SetElementChildVisual(viewport,null);
                ElementCompositionPreview.GetElementVisual(scroll).Opacity=1;
                output.Brush=null;
            }
            if(mask!=null){mask.Source=null;mask.Mask=null;}
            if(surface!=null)surface.SourceVisual=null;
            fade?.ColorStops.Clear();
            foreach(var stop in stops)stop.Dispose();
            stops.Clear();
            output?.Dispose();mask?.Dispose();fade?.Dispose();sampler?.Dispose();surface?.Dispose();
            output=null;mask=null;fade=null;sampler=null;surface=null;
        }
        void Update()
        {
            if(!viewport.IsLoaded)return;
            var width=viewport.ActualWidth;
            var height=viewport.ActualHeight;
            if(width<1||height<1||cities.ActualWidth<1)return;
            if(cities.ActualWidth<=width+1){ReleaseMask();return;}
            if(surface==null)
            {
                var compositor=ElementCompositionPreview.GetElementVisual(viewport).Compositor;
                surface=compositor.CreateVisualSurface();
                surface.SourceVisual=ElementCompositionPreview.GetElementVisual(cities);
                sampler=compositor.CreateSurfaceBrush(surface);
                sampler.Stretch=CompositionStretch.None;
                sampler.HorizontalAlignmentRatio=sampler.VerticalAlignmentRatio=0;
                fade=compositor.CreateLinearGradientBrush();
                fade.StartPoint=new(0,0);fade.EndPoint=new(1,0);
                foreach(var offset in new[]{0f,.04f,.96f,1f})
                {
                    var stop=compositor.CreateColorGradientStop(offset,Colors.White);
                    stops.Add(stop);
                    fade.ColorStops.Add(stop);
                }
                mask=compositor.CreateMaskBrush();
                mask.Source=sampler;mask.Mask=fade;
                output=compositor.CreateSpriteVisual();
                output.Brush=mask;
                ElementCompositionPreview.SetElementChildVisual(viewport,output);
                ElementCompositionPreview.GetElementVisual(scroll).Opacity=0;
            }
            var size=new System.Numerics.Vector2((float)width,(float)height);
            surface.SourceOffset=new((float)scroll.HorizontalOffset,0);
            surface.SourceSize=size;
            output!.Size=size;
            var edge=(float)Math.Min(.14,13/width);
            fade!.ColorStops[1].Offset=edge;
            fade.ColorStops[2].Offset=1-edge;
            fade.ColorStops[0].Color=scroll.HorizontalOffset>1?Colors.Transparent:Colors.White;
            fade.ColorStops[3].Color=scroll.HorizontalOffset<scroll.ScrollableWidth-1?Colors.Transparent:Colors.White;
        }
        viewport.Loaded+=(_,_)=>
        {
            restoring=true;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
            {
                if(!viewport.IsLoaded)return;
                var offset=Math.Min(_cityScrollOffset,scroll.ScrollableWidth);
                if(reveal is {ActualWidth:>0})
                {
                    var left=reveal.TransformToVisual(cities).TransformPoint(new Point()).X;
                    if(left<offset)offset=left;
                    else if(left+reveal.ActualWidth>offset+scroll.ViewportWidth)
                        offset=left+reveal.ActualWidth-scroll.ViewportWidth;
                    _revealCity=null;
                }
                _cityScrollOffset=Math.Clamp(offset,0,scroll.ScrollableWidth);
                scroll.ChangeView(_cityScrollOffset,null,null,true);
                restoring=false;
                Update();
            });
        };
        viewport.Unloaded+=(_,_)=>{restoring=false;ReleaseMask();};
        viewport.SizeChanged+=(_,_)=>Update();
        cities.SizeChanged+=(_,_)=>Update();
        scroll.ViewChanged+=(_,_)=>
        {
            if(!restoring&&scroll.IsLoaded)_cityScrollOffset=scroll.HorizontalOffset;
            Update();
        };
    }

    internal void ApplyEffects(){if(App.Instance.Forecast is {} f)_atmosphere.Update(f.Code,f.IsDay,App.Instance.Prefs.Animations);}
    private void PositionLight()
    {
        if(_currentWeather?.IsLoaded!=true)return;
        var point=_currentWeather.TransformToVisual(Root).TransformPoint(new Point(34,34));
        _weatherLight.Margin=new Thickness(point.X+64-167,point.Y+13-122,0,0);_weatherLight.Visibility=point.Y < -40||point.Y>Root.ActualHeight+40?Visibility.Collapsed:Visibility.Visible;
    }
    private static Grid Summary(string label,string value,int kind,string? direction=null)
    {
        var block=new Grid{RowSpacing=4,VerticalAlignment=VerticalAlignment.Center};
        block.RowDefinitions.Add(new(){Height=new GridLength(18)});
        block.RowDefinitions.Add(new(){Height=new GridLength(24)});

        // Center the label text itself directly above the value+note pair; hang the icon on the left without shifting center.
        var head=new Grid{HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Center};
        head.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star),MinWidth=16});
        head.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        head.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        // Uniform 24x24 optical bounds centered on (12,12) so every icon aligns identically with its caption.
        var geometry=kind switch{
            1=>"M4,15.5 C3.5,9 8.5,4.5 19.5,4 C19.5,13.5 15,20 7.5,18.5 M5,20 L15.5,8.5",
            2=>Ui.WaterDropGeometry,
            4=>"M7.5,12 A4.5,4.5 0 1 1 16.5,12 A4.5,4.5 0 1 1 7.5,12 M12,2.5 L12,5 M12,19 L12,21.5 M2.5,12 L5,12 M19,12 L21.5,12 M5.3,5.3 L7,7 M17,17 L18.7,18.7 M5.3,18.7 L7,17 M17,7 L18.7,5.3",
            _=>"M3,8.5 L13.5,8.5 C19.5,8.5 19.5,4.5 16,5 M3,13 L17.5,13 C22,13 22,18.5 18,18.5 M3,17.5 L11.5,17.5"};
        var path=Ui.SymbolPath(geometry);
        path.StrokeThickness=1.65;
        path.StrokeStartLineCap=path.StrokeEndLineCap=PenLineCap.Round;
        path.StrokeLineJoin=PenLineJoin.Round;
        void ApplyInk()=>path.Stroke=AccentTheme.ReadableInk(block.ActualTheme==ElementTheme.Dark);
        ApplyInk();
        block.ActualThemeChanged+=(_,_)=>ApplyInk();
        var iconCanvas=new Canvas{Width=24,Height=24,IsHitTestVisible=false};
        iconCanvas.Children.Add(path);
        head.Children.Add(new Viewbox{Child=iconCanvas,Width=12.5,Height=12.5,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,3.5,0)});
        var caption=Ui.Text(label,10.5,.72);
        caption.LineHeight=14;caption.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
        caption.HorizontalAlignment=HorizontalAlignment.Center;caption.VerticalAlignment=VerticalAlignment.Center;
        caption.MaxWidth=76;
        caption.TextWrapping=TextWrapping.NoWrap;caption.TextTrimming=TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(block,$"{label} · {value} {direction}".TrimEnd());
        Grid.SetColumn(caption,1);head.Children.Add(caption);
        block.Children.Add(head);

        var number=Ui.Tabular(Ui.Text(value,15.5));
        number.LineHeight=20;number.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
        number.TextAlignment=TextAlignment.Center;number.TextWrapping=TextWrapping.NoWrap;
        number.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;number.VerticalAlignment=VerticalAlignment.Bottom;
        var values=Ui.Row(4);values.HorizontalAlignment=HorizontalAlignment.Center;values.VerticalAlignment=VerticalAlignment.Center;
        values.Children.Add(number);
        if(!string.IsNullOrWhiteSpace(direction))
        {
            var note=Ui.Text(direction,10.5,.70);
            note.LineHeight=14;note.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
            note.VerticalAlignment=VerticalAlignment.Bottom;
            note.Margin=new Thickness(0,0,0,1.5);
            note.TextWrapping=TextWrapping.NoWrap;
            values.Children.Add(note);
        }
        var fittedValues=new Viewbox{Child=values,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        Grid.SetRow(fittedValues,1);block.Children.Add(fittedValues);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(block,$"{label}：{value} {direction}".TrimEnd());
        return block;
    }
    private void ConfirmCity(City city)
    {
        CancelCitySearch();
        _revealCity=city;
        _searchReveal.SetExpanded(false,App.Instance.Prefs.Animations);
        App.Instance.SelectCity(city);
    }
    private void ToggleSearch()
    {
        var show=!_searchReveal.Expanded;if(!show)CancelCitySearch();
        _searchReveal.SetExpanded(show,App.Instance.Prefs.Animations);
        if(show)_search.Focus(FocusState.Programmatic);
    }

    static Border Section(UIElement content)=>new(){Child=content,Padding=new Thickness(0,5,0,0),BorderThickness=new Thickness(0,1,0,0),BorderBrush=Ui.Brush(ColorHelper.FromArgb(20,128,128,128))};

}
