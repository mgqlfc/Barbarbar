using System.Globalization;
using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace LumiBar;

internal sealed class WeatherCenterView : Grid
{
    private const double SectionBottomPadding=6;

    // JIT the first-visit chart and day card code on a worker while the overview
    // is on screen. No controls, data fetches or layouts run on that worker.
    private static int _preparing;
    internal static void PrepareFirstVisit()
    {
        if(!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled||
            Interlocked.Exchange(ref _preparing,1)!=0)return;
        _=Task.Run(()=>
        {
            try
            {
                const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic|
                    System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.DeclaredOnly;
                foreach(var type in new[]{typeof(WeatherCenterView),typeof(WeatherTrendChart),typeof(WeatherAstronomyVisuals),typeof(WeatherBodyStage)})
                foreach(var method in type.GetMethods(flags))
                {
                    if(method.IsSpecialName||method.ContainsGenericParameters||method.IsAbstract)continue;
                    System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle);
                }
            }
            catch(Exception ex){App.Log("weather-prepare",ex);}
        });
    }
    private static readonly string[] Metrics = ["温度","降水","风力","气压","湿度","紫外","空气"];
    private static readonly (Color Light,Color Dark)[] MetricPalette =
    [
        (ColorHelper.FromArgb(255,217,119,6),ColorHelper.FromArgb(255,251,191,36)),   // 0 温度 Amber
        (ColorHelper.FromArgb(255,37,99,235),ColorHelper.FromArgb(255,96,165,250)),   // 1 降水 Blue
        (ColorHelper.FromArgb(255,8,145,178),ColorHelper.FromArgb(255,34,211,238)),   // 2 风力 Cyan
        (ColorHelper.FromArgb(255,124,58,237),ColorHelper.FromArgb(255,167,139,250)), // 3 气压 Purple
        (ColorHelper.FromArgb(255,2,132,199),ColorHelper.FromArgb(255,56,189,248)),   // 4 湿度 Sky
        (ColorHelper.FromArgb(255,234,88,12),ColorHelper.FromArgb(255,251,146,60)),   // 5 紫外 Orange
        (ColorHelper.FromArgb(255,22,163,74),ColorHelper.FromArgb(255,74,222,128))    // 6 空气 Green
    ];
    private static readonly (Color Light,Color Dark)[] SecondaryPalette =
    [
        (ColorHelper.FromArgb(255,29,78,216),ColorHelper.FromArgb(255,147,197,253)),  // 0 体感 Blue
        (ColorHelper.FromArgb(255,15,118,110),ColorHelper.FromArgb(255,45,212,191)),  // 1 降水量 Teal
        (ColorHelper.FromArgb(255,67,56,202),ColorHelper.FromArgb(255,165,180,252)),  // 2 阵风 Indigo
        (ColorHelper.FromArgb(255,3,105,161),ColorHelper.FromArgb(255,56,189,248)),   // 3 湿度 Sky
        (ColorHelper.FromArgb(255,154,52,18),ColorHelper.FromArgb(255,253,186,116)),  // 4 露点 Warm Orange
        (ColorHelper.FromArgb(255,67,56,202),ColorHelper.FromArgb(255,165,180,252)),  // 5 云量/能见度 Indigo
        (ColorHelper.FromArgb(255,3,105,161),ColorHelper.FromArgb(255,56,189,248))    // 6 能见度 Sky
    ];

    private readonly ScrollViewer _scroll;
    private readonly InfoBar _availability=new(){IsOpen=false,IsClosable=false,Severity=InfoBarSeverity.Warning};
    private readonly StackPanel _sections=Ui.Stack(16),_trend=Ui.Stack(10),_trendContent=Ui.Stack(8),_indices=Ui.Stack(8),_days=Ui.Stack(10);
    private readonly TextBlock _trendBadge=Ui.Text("",11,.72),_daysBadge=Ui.Text("",11,.72);
    private readonly Button[] _directory,_metrics;
    private readonly Grid _metricRail;
    private readonly Action _reload;
    private readonly Button _centerToggle;
    private readonly NumericTextAnimator _numeric=new();

    // Persistent trend layout chrome so metric switches animate smoothly instead of rebuilding from scratch.
    private readonly Border _trendLegendHost=new();
    private readonly ContentControl _trendChartHost;
    private readonly Border _trendTagPill;
    private readonly TextBlock _trendTagText;
    private readonly TextBlock _trendCaption;
    private readonly Grid _trendSlots;
    private readonly (TextBlock Name,TextBlock Value,Ellipse Dot)[] _trendFields=new (TextBlock,TextBlock,Ellipse)[3];
    private readonly Border[] _trendSeparators=new Border[2];
    private readonly TextBlock _trendEmptyNotice=Ui.Text("逐时预报还没有加载。",12,.72);
    private bool _trendChromeAttached;
    private Action<VirtualKey>? _chartKeyHandler;

    // Persistent 3-day life indices picker & clipped horizontal slide stage (matches 10-day tactile feel).
    private readonly Border _indexAirHeaderHost=new(){Visibility=Visibility.Collapsed};
    private readonly Border _indexNoticeHost=new(){Visibility=Visibility.Collapsed};
    private readonly Grid _indexPickerHost=new(){ColumnSpacing=4,Visibility=Visibility.Collapsed};
    private readonly WeatherBodyStage _indexBodyStage=new(){Visibility=Visibility.Collapsed};
    private Button[]? _indexButtons;
    private DateTime[] _indexButtonDates=[];
    private DateTime _indexButtonToday;
    private string? _indexSource;
    private bool _indexChromeAttached;
    private readonly Dictionary<DateTime,IndexDayView> _indexDayViews=[];
    private Forecast? _indexCacheForecast;
    private WeatherDetails? _indexCacheDetails;
    private City? _indexCacheCity;
    private string? _indexCacheStyle,_indexCacheStatus;
    private bool _indexCacheRetry;
    private DateTime _indexCacheToday;
    private readonly Windows.UI.ViewManagement.UISettings _indexUiSettings=new();
    private sealed record IndexDayView(StackPanel Body,Dictionary<string,Button> Buttons,Action<string?,bool> Expand);

    // Persistent 10-day picker & clipped horizontal slide stage (eliminates button flicker and card jitter).
    private readonly Grid _dayPickerHost=new(){ColumnSpacing=4,RowSpacing=4};
    private readonly WeatherBodyStage _dayBodyStage=new();
    private Button[]? _dayButtons;
    private DateTime[] _dayButtonDates=[];
    private DateTime _dayButtonToday;
    private string? _daySource;
    private bool _dayChromeAttached;

    // Previous values for smooth 10-day switching animation.
    private string? _prevDayLow,_prevDayHigh;
    private readonly string?[] _prevDayFooter=new string?[3];
    private readonly List<TextBlock> _dayAnimatedTexts=[];
    private bool _pendingAnchorInstant;

    private Forecast? _forecast;
    private WeatherDetails? _details;
    private City? _city;
    private string? _detailsStatus;
    private bool _canRetry;
    private int _metric,_hour;
    private bool _hourPinned;
    private DateTime? _day,_indexDay;
    private string? _expandedIndex;
    private long _scrollRevision;
    private int? _pendingAnchor,_directoryAnchor;

    private bool AnimationsEnabled=>IsLoaded&&Ui.MotionEnabled;

    internal WeatherCenterView(Button centerToggle,Action reload)
    {
        _centerToggle=centerToggle;
        _reload=reload;
        RowSpacing=8;
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});

        var directory=new Grid{ColumnSpacing=3,Padding=new Thickness(3),CornerRadius=new CornerRadius(14),BorderThickness=new Thickness(1)};
        void StyleDirectory()
        {
            var dark=ActualTheme==ElementTheme.Dark;
            directory.Background=Ui.Brush(dark?ColorHelper.FromArgb(20,255,255,255):ColorHelper.FromArgb(14,0,0,0));
            directory.BorderBrush=Ui.Brush(dark?ColorHelper.FromArgb(22,255,255,255):ColorHelper.FromArgb(18,0,0,0));
        }
        StyleDirectory();
        _directory=ChoiceRow(directory,["逐时趋势","生活指数","十日详报"],i=>Jump(i));
        var directoryArea=Ui.Stack(6);directoryArea.Children.Add(directory);directoryArea.Children.Add(_availability);Children.Add(directoryArea);

        _metricRail=new Grid{ColumnSpacing=4,RowSpacing=4};
        _metrics=ChoiceRow(_metricRail,Metrics,i=>
        {
            if(i==_metric)return;
            var dir=i>_metric?1:-1;
            _metric=i;
            RenderTrend(animateMetricSwitch:true,slideDirection:dir);
        });
        foreach(var button in _metrics){button.MinHeight=26;button.CornerRadius=new CornerRadius(13);}
        _metricRail.SizeChanged+=(_,e)=>ArrangeMetrics(e.NewSize.Width);
        _trend.Children.Add(_metricRail);
        _trend.Children.Add(_trendContent);

        // Persistent chart & readout controls
        _trendChartHost=new ContentControl{IsTabStop=true,UseSystemFocusVisuals=true,
            HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_trendChartHost,"逐时趋势图");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(_trendChartHost,"悬停查看或使用左右方向键切换时刻。");
        _trendChartHost.KeyDown+=(_,args)=>
        {
            if(_chartKeyHandler==null)return;
            if(args.Key==VirtualKey.Escape&&ReleasePinnedHour()){args.Handled=true;return;}
            if(args.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Home or VirtualKey.End)
            {
                _chartKeyHandler(args.Key);
                args.Handled=true;
            }
        };

        _trendTagText=Ui.Text("当前实况",11);
        _trendTagText.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        _trendTagText.TextWrapping=TextWrapping.NoWrap;
        _trendTagPill=new Border{Child=_trendTagText,CornerRadius=new CornerRadius(10),Padding=new Thickness(8,2,8,2)};
        _trendCaption=Ui.Text("",11,.68);
        _trendCaption.TextWrapping=TextWrapping.NoWrap;
        _trendCaption.TextTrimming=TextTrimming.CharacterEllipsis;

        _trendSlots=new Grid{ColumnSpacing=0,Margin=new Thickness(0,2,0,0)};
        for(var i=0;i<_trendFields.Length;i++)
        {
            if(i>0)_trendSlots.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            _trendSlots.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            if(i>0)
            {
                var sep=Ui.Hairline(vertical:true);sep.Margin=new Thickness(0,4,0,4);
                _trendSeparators[i-1]=sep;
                SetColumn(sep,i*2-1);_trendSlots.Children.Add(sep);
            }
            var detail=Ui.Stack(3);detail.Padding=new Thickness(i==0?2:12,2,8,2);
            var labelRow=Ui.Row(5);
            var dot=new Ellipse{Width=6,Height=6,VerticalAlignment=VerticalAlignment.Center};
            var name=Ui.Text("",11,.72);name.TextWrapping=TextWrapping.NoWrap;name.TextTrimming=TextTrimming.CharacterEllipsis;
            labelRow.Children.Add(dot);labelRow.Children.Add(name);
            var value=Ui.Tabular(Ui.Text("",17));
            value.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
            value.TextWrapping=TextWrapping.NoWrap;value.TextTrimming=TextTrimming.CharacterEllipsis;
            detail.Children.Add(labelRow);detail.Children.Add(value);
            _trendFields[i]=(name,value,dot);
            SetColumn(detail,i*2);_trendSlots.Children.Add(detail);
        }

        _sections.Padding=new Thickness(0,0,0,SectionBottomPadding);
        AddSection("气象趋势 · 未来 24 小时",_trend,_trendBadge);
        AddSection("空气与生活指数 · 未来 3 天",_indices,null);
        AddSection("逐日详报与天文 · 未来 10 天",_days,_daysBadge);

        _scroll=new ScrollViewer{Content=_sections,VerticalScrollMode=ScrollMode.Enabled,VerticalScrollBarVisibility=ScrollBarVisibility.Hidden,
            HorizontalScrollMode=ScrollMode.Disabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        _scroll.BringIntoViewOnFocusChange=true;
        _scroll.ViewChanged+=(_,_)=>{UpdateDirectory();if(_pendingAnchor.HasValue)ApplyPendingAnchor();};
        _scroll.SizeChanged+=(_,_)=>ApplyPendingAnchor();
        _sections.SizeChanged+=(_,_)=>ApplyPendingAnchor();
        _centerToggle.SizeChanged+=(_,_)=>ApplyPendingAnchor();
        Loaded+=(_,_)=>ApplyPendingAnchor();
        _scroll.AddHandler(UIElement.PointerWheelChangedEvent,new Microsoft.UI.Xaml.Input.PointerEventHandler((_,_)=>CancelScrollIntent()),true);
        _scroll.AddHandler(UIElement.PointerPressedEvent,new Microsoft.UI.Xaml.Input.PointerEventHandler((_,args)=>
        {
            if(args.Pointer.PointerDeviceType is Microsoft.UI.Input.PointerDeviceType.Touch or Microsoft.UI.Input.PointerDeviceType.Pen)
                CancelScrollIntent();
        }),true);
        _scroll.AddHandler(UIElement.KeyDownEvent,new Microsoft.UI.Xaml.Input.KeyEventHandler((_,args)=>
        {
            if(args.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.PageUp or
                VirtualKey.PageDown or VirtualKey.Home or VirtualKey.End)CancelScrollIntent();
        }),true);
        SetRow(_scroll,1);Children.Add(_scroll);

        ActualThemeChanged+=(_,_)=>{StyleDirectory();StyleMetricPills();_indexButtons=null;_dayButtons=null;if(_forecast!=null){RenderTrend(animateMetricSwitch:false);RenderIndices();RenderDays(animateSwitch:false);}};
        Unloaded+=(_,_)=>{_numeric.CancelAll();_indexBodyStage.Stop(clearAll:false);_dayBodyStage.Stop(clearAll:false);};
        Select(_directory,0);
        StyleMetricPills();
    }

    internal void StopAnimations()
    {
        _numeric.CancelAll();
        _indexBodyStage.Stop(clearAll:false);
        _dayBodyStage.Stop(clearAll:false);
    }

    internal void Refresh(City? city,Forecast? forecast,WeatherDetails? details,string? status,bool retry)
    {
        var changed=city!=_city&&!SavedCities.Same(_city,city);
        if(changed)
        {
            _city=city;_day=_indexDay=null;_hour=0;_hourPinned=false;_expandedIndex=null;
            _prevDayLow=_prevDayHigh=null;Array.Clear(_prevDayFooter);
            _indexButtons=null;_indexButtonDates=[];_indexSource=null;
            _dayButtons=null;_dayButtonDates=[];_daySource=null;
            _indexBodyStage.Stop(clearAll:true);
            _dayBodyStage.Stop(clearAll:true);
        }
        _forecast=forecast;_details=details;_detailsStatus=status;_canRetry=retry;
        var stale=forecast!=null&&!WeatherClock.IsFreshObservation(forecast,DateTimeOffset.UtcNow)&&forecast.Source!="MET Norway";
        var failed=App.Instance.WeatherStatus.StartsWith("更新失败",StringComparison.Ordinal);
        _availability.IsOpen=stale||failed||!string.IsNullOrWhiteSpace(forecast?.AirError);
        _availability.Title=stale||failed?"正在显示已保存的天气":"空气质量暂不可用";
        _availability.Message=stale||failed?"联网更新后会自动恢复最新数据。":forecast?.AirError??"";
        var previous=_scroll.VerticalOffset;
        RenderTrend(animateMetricSwitch:false);RenderIndices();RenderDays(animateSwitch:false);
        if(changed)Jump(0);
        else if(_directoryAnchor is {} section)Jump(section);
        else if(_pendingAnchor==null)RestoreOffset(previous);
    }

    internal void FocusSection(int index)=>_directory[index].Focus(FocusState.Programmatic);

    internal bool ReleasePinnedHour()
    {
        if(!_hourPinned)return false;
        _hourPinned=false;_hour=0;RenderTrend(animateMetricSwitch:false);return true;
    }

    // Leave the chart and AQI hue intact. Only darken text on the pale pill.
    internal static Color MetricInk(Color c)
    {
        static byte Ink(byte value)=>(byte)Math.Round(value*.63);
        return ColorHelper.FromArgb(255,Ink(c.R),Ink(c.G),Ink(c.B));
    }
    private Color MetricColor(int metric)
    {
        var dark=ActualTheme==ElementTheme.Dark;
        if(metric==6&&_forecast?.Aqi is {} aqi&&double.IsFinite(aqi))return AqiColor(aqi,dark);
        var (light,d)=MetricPalette[Math.Clamp(metric,0,MetricPalette.Length-1)];
        return dark?d:light;
    }

    private Color SecondaryColor(int metric)
    {
        var dark=ActualTheme==ElementTheme.Dark;
        var (light,d)=SecondaryPalette[Math.Clamp(metric,0,SecondaryPalette.Length-1)];
        return dark?d:light;
    }

    private static Color AqiColor(double aqi,bool dark)
    {
        if(!double.IsFinite(aqi)||aqi<0)return dark?ColorHelper.FromArgb(255,148,163,184):ColorHelper.FromArgb(255,100,116,139);
        if(dark)
        {
            return aqi switch
            {
                <=50=>ColorHelper.FromArgb(255,74,222,128),
                <=100=>ColorHelper.FromArgb(255,251,191,36),
                <=150=>ColorHelper.FromArgb(255,251,146,60),
                <=200=>ColorHelper.FromArgb(255,248,113,113),
                <=300=>ColorHelper.FromArgb(255,192,132,252),
                _=>ColorHelper.FromArgb(255,244,114,182)
            };
        }
        return AccentTheme.Color(aqi switch
        {
            <=50=>0x25875Bu,<=100=>0xD7B943u,<=150=>0xA45016u,<=200=>0xB63E46u,<=300=>0x805093u,_=>0x962F60u
        });
    }

    private Color LifeIndexColor(LifeIndexLevel level)
    {
        var dark=ActualTheme==ElementTheme.Dark;
        return level switch
        {
            LifeIndexLevel.Optimal => dark?ColorHelper.FromArgb(255,74,222,128):ColorHelper.FromArgb(255,21,128,61),
            LifeIndexLevel.Positive => dark?ColorHelper.FromArgb(255,45,212,191):ColorHelper.FromArgb(255,15,118,110),
            LifeIndexLevel.Moderate => dark?ColorHelper.FromArgb(255,251,191,36):ColorHelper.FromArgb(255,180,83,9),
            LifeIndexLevel.Caution => dark?ColorHelper.FromArgb(255,251,146,60):ColorHelper.FromArgb(255,194,65,12),
            LifeIndexLevel.Alert => dark?ColorHelper.FromArgb(255,248,113,113):ColorHelper.FromArgb(255,220,38,38),
            LifeIndexLevel.Cool => dark?ColorHelper.FromArgb(255,56,189,248):ColorHelper.FromArgb(255,3,105,161),
            _ => dark?ColorHelper.FromArgb(255,203,213,225):ColorHelper.FromArgb(255,71,85,105)
        };
    }

    private static void SetSolidResource(Button button,string key,Color color)
    {
        if(button.Resources.TryGetValue(key,out var existing)&&existing is SolidColorBrush brush)brush.Color=color;
        else button.Resources[key]=Ui.Brush(color);
    }

    private void StyleMetricPills()
    {
        var dark=ActualTheme==ElementTheme.Dark;
        for(var i=0;i<_metrics.Length;i++)
        {
            var selected=i==_metric;
            var tint=MetricColor(i);
            var button=_metrics[i];
            button.Background=selected
                ?Ui.Brush(ColorHelper.FromArgb(dark?(byte)48:(byte)32,tint.R,tint.G,tint.B))
                :Ui.Brush(Colors.Transparent);
            button.BorderThickness=new Thickness(selected?1:0);
            button.BorderBrush=selected?Ui.Brush(ColorHelper.FromArgb(dark?(byte)95:(byte)72,tint.R,tint.G,tint.B)):Ui.Brush(Colors.Transparent);
            SetSolidResource(button,"ButtonBackgroundPointerOver",ColorHelper.FromArgb(selected?(byte)62:(byte)20,tint.R,tint.G,tint.B));
            SetSolidResource(button,"ButtonBackgroundPressed",ColorHelper.FromArgb(selected?(byte)80:(byte)32,tint.R,tint.G,tint.B));
            if(i==6)
            {
                if(_forecast?.Aqi is {} aqi&&double.IsFinite(aqi))
                {
                    var row=Ui.Row(4);row.HorizontalAlignment=HorizontalAlignment.Center;
                    row.Children.Add(new Ellipse{Width=5,Height=5,Fill=Ui.Brush(AqiColor(aqi,dark)),VerticalAlignment=VerticalAlignment.Center});
                    var text=Ui.Text(Metrics[i],11.5);text.TextWrapping=TextWrapping.NoWrap;
                    text.FontWeight=selected?Microsoft.UI.Text.FontWeights.SemiBold:Microsoft.UI.Text.FontWeights.Normal;
                    row.Children.Add(text);
                    button.Content=row;
                }
                else
                {
                    var text=Ui.Text(Metrics[i],11.5);text.TextWrapping=TextWrapping.NoWrap;
                    text.FontWeight=selected?Microsoft.UI.Text.FontWeights.SemiBold:Microsoft.UI.Text.FontWeights.Normal;
                    button.Content=text;
                }
            }
            else if(button.Content is TextBlock label)
            {
                label.FontWeight=selected?Microsoft.UI.Text.FontWeights.SemiBold:Microsoft.UI.Text.FontWeights.Normal;
            }
        }
    }

    private void ArrangeMetrics(double width)
    {
        if(width<=0)return;
        var count=width>=320?Metrics.Length:4;
        if(_metricRail.ColumnDefinitions.Count==count)return;
        _metricRail.ColumnDefinitions.Clear();
        _metricRail.RowDefinitions.Clear();
        for(var column=0;column<count;column++)
            _metricRail.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        for(var i=0;i<_metrics.Length;i++)
        {
            if(i%count==0)_metricRail.RowDefinitions.Add(new(){Height=GridLength.Auto});
            SetColumn(_metrics[i],i%count);
            SetRow(_metrics[i],i/count);
        }
    }

    internal void Jump(int index,bool instant=false)
    {
        _pendingAnchor=_directoryAnchor=index;
        _pendingAnchorInstant=instant;
        Select(_directory,index);
        var revision=++_scrollRevision;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
        {
            if(revision==_scrollRevision)ApplyPendingAnchor();
        });
    }

    private void CancelScrollIntent()
    {
        ++_scrollRevision;
        _pendingAnchor=_directoryAnchor=null;
    }

    private bool UpdateReturnClearance()
    {
        if(Visibility!=Visibility.Visible||_scroll.ViewportHeight<=0||_centerToggle.ActualHeight<=0||
            _sections.Children[^1] is not FrameworkElement {ActualHeight:>0} lastSection)return false;
        var lastBottom=Offset(_sections.Children.Count-1)+lastSection.ActualHeight;
        var buttonInset=_centerToggle.ActualHeight+_centerToggle.Margin.Bottom;
        var existingSpace=Math.Max(SectionBottomPadding,_scroll.ViewportHeight-lastBottom);
        var padding=existingSpace<buttonInset?buttonInset+4:SectionBottomPadding;
        if(Math.Abs(_sections.Padding.Bottom-padding)<=.5)return false;
        _sections.Padding=new Thickness(0,0,0,padding);
        return true;
    }

    private void ApplyPendingAnchor()
    {
        if(UpdateReturnClearance())return;
        if(_pendingAnchor is not {} index||!IsLoaded||Visibility!=Visibility.Visible||_scroll.ViewportHeight<=0)return;
        if(_sections.Children[index] is not FrameworkElement {ActualHeight:>0})return;
        _pendingAnchor=null;
        var instant=_pendingAnchorInstant;
        _pendingAnchorInstant=false;
        _scroll.ChangeView(null,Math.Min(Offset(index),_scroll.ScrollableHeight),null,instant||!Ui.MotionEnabled);
    }

    private void RestoreOffset(double offset)
    {
        var revision=++_scrollRevision;
        DispatcherQueue.TryEnqueue(()=>
        {
            if(IsLoaded&&revision==_scrollRevision)_scroll.ChangeView(null,Math.Min(offset,_scroll.ScrollableHeight),null,true);
        });
    }

    private double Offset(int index)=>_sections.Children[index].TransformToVisual(_sections).TransformPoint(new Point()).Y;

    private void UpdateDirectory()
    {
        if(!IsLoaded||_directoryAnchor.HasValue)return;
        var active=0;
        if(_scroll.ScrollableHeight>1&&_scroll.VerticalOffset>=_scroll.ScrollableHeight-2)active=2;
        else for(var i=1;i<_directory.Length;i++)if(Offset(i)<=_scroll.VerticalOffset+24)active=i;
        Select(_directory,active);
    }

    private void EnsureTrendChrome()
    {
        if(_trendChromeAttached)return;
        _trendContent.Children.Clear();
        _trendContent.Children.Add(_trendLegendHost);
        _trendContent.Children.Add(_trendChartHost);
        _trendContent.Children.Add(Ui.Hairline());
        var header=Ui.Row(8);
        header.Children.Add(_trendTagPill);
        header.Children.Add(_trendCaption);
        _trendContent.Children.Add(header);
        _trendContent.Children.Add(_trendSlots);
        _trendChromeAttached=true;
    }

    private static double? ShortTermPrecipMm(Forecast f,DateTimeOffset now)
    {
        if(f.ShortTermPrecipitation is not {Intervals.Count:>0} series)return null;
        var next=Precipitation.NextHour(series,now);
        if(next==null||!next.Complete||next.Intervals.Count==0)return null;
        var sum=0d;var count=0;
        foreach(var pt in next.Intervals)
        {
            if(pt.AmountMm is not {} mm||!double.IsFinite(mm)||mm<0)continue;
            var totalSeconds=(pt.End-pt.Start).TotalSeconds;
            if(totalSeconds<=0)continue;
            var overlapStart=pt.Start>next.WindowStart?pt.Start:next.WindowStart;
            var overlapEnd=pt.End<next.WindowEnd?pt.End:next.WindowEnd;
            var overlapSeconds=(overlapEnd-overlapStart).TotalSeconds;
            if(overlapSeconds<=0)continue;
            sum+=mm*(overlapSeconds/totalSeconds);
            count++;
        }
        return count>0?sum:null;
    }

    private double? DayPeriodWindDirection(Forecast f,HourForecast hour,TimeZoneInfo? zone)
    {
        var local=hour.ForecastTime is {} stamp?Local(stamp,zone):hour.Time;
        var detailDay=_details?.Forecast.Days.FirstOrDefault(d=>d.Date.Date==local.Date);
        var forecastDay=f.Days.FirstOrDefault(d=>d.Date.Date==local.Date);
        var daytime=detailDay?.Daytime??forecastDay?.Daytime;
        var nighttime=detailDay?.Nighttime??forecastDay?.Nighttime;
        var isDaytime=local.Hour is >=6 and <18;
        return isDaytime?(daytime?.WindDirection??nighttime?.WindDirection):(nighttime?.WindDirection??daytime?.WindDirection);
    }

    private (double?[]? Series,string Label,string Unit,bool Independent,TrendAxisOptions Axis) SecondarySeries(
        int metric,Forecast f,HourForecast[] hours,HourForecast? nearHour,bool hasCurrent,DateTimeOffset now)
    {
        var degrees=App.Instance.Prefs.Fahrenheit?"°F":"°C";
        double? CurrentDew()=>f.DewPointC??WeatherCenterModel.EstimateDewPointC(f.Temperature,f.Humidity)??nearHour?.DewPointC;
        double? CurrentPrecip()=>f.PrecipitationMm??ShortTermPrecipMm(f,now)??nearHour?.PrecipitationMm;
        double? CurrentGust()=>f.WindGustKmh??nearHour?.WindGustKmh;
        double? CurrentVis()=>f.VisibilityKm??nearHour?.VisibilityKm;
        double? CurrentCloud()=>f.CloudCover??nearHour?.CloudCover;

        return metric switch
        {
            0 => (
                new double?[]{hasCurrent?Degrees(f.FeelsLike):null}
                    .Concat(hours.Select(h=>h.FeelsLike is {} feels?Degrees(feels):(double?)null)).ToArray(),
                "体感",degrees,false,new TrendAxisOptions(AllowNegative:true)
            ),
            1 => (
                new double?[]{hasCurrent?CurrentPrecip():null}
                    .Concat(hours.Select(h=>h.PrecipitationMm)).ToArray(),
                "降水量","mm",true,new TrendAxisOptions(AllowNegative:false,AnchorZero:true,DefaultZeroMax:2)
            ),
            2 => (
                new double?[]{hasCurrent?Wind(CurrentGust()):null}
                    .Concat(hours.Select(h=>Wind(h.WindGustKmh))).ToArray(),
                "阵风",WindLabel(),false,new TrendAxisOptions(AllowNegative:false,AnchorZero:true,DefaultZeroMax:WindDefaultMax())
            ),
            3 => (
                new double?[]{hasCurrent?f.Humidity:null}
                    .Concat(hours.Select(h=>h.Humidity)).ToArray(),
                "湿度","%",true,new TrendAxisOptions(AllowNegative:false,AnchorZero:false,HardMax:100,DefaultZeroMax:100)
            ),
            4 => (
                new double?[]{hasCurrent&&CurrentDew() is {} cd?Degrees(cd):null}
                    .Concat(hours.Select(h=>(h.DewPointC??(h.Humidity is {} rh?WeatherCenterModel.EstimateDewPointC(h.Temperature,rh):null)) is {} dp?Degrees(dp):(double?)null)).ToArray(),
                "露点",degrees,true,new TrendAxisOptions(AllowNegative:true)
            ),
            5 => BuildUvSecondary(hours,hasCurrent,CurrentCloud,CurrentVis),
            6 => (
                new double?[]{hasCurrent?CurrentVis():null}
                    .Concat(hours.Select(h=>h.VisibilityKm)).ToArray(),
                "能见度","km",true,new TrendAxisOptions(AllowNegative:false,AnchorZero:true,DefaultZeroMax:20)
            ),
            _ => (null,"","",false,new TrendAxisOptions())
        };
    }

    private static (double?[]? Series,string Label,string Unit,bool Independent,TrendAxisOptions Axis) BuildUvSecondary(
        HourForecast[] hours,bool hasCurrent,Func<double?> currentCloud,Func<double?> currentVis)
    {
        var clouds=new double?[]{hasCurrent?currentCloud():null}.Concat(hours.Select(h=>h.CloudCover)).ToArray();
        if(clouds.Any(v=>v is {} n&&double.IsFinite(n)))
            return (clouds,"云量","%",true,new TrendAxisOptions(AllowNegative:false,AnchorZero:true,HardMax:100,DefaultZeroMax:100));
        var vis=new double?[]{hasCurrent?currentVis():null}.Concat(hours.Select(h=>h.VisibilityKm)).ToArray();
        return (vis,"能见度","km",true,new TrendAxisOptions(AllowNegative:false,AnchorZero:true,DefaultZeroMax:20));
    }

    private double WindDefaultMax()=>App.Instance.Prefs.WindBeaufort?6:App.Instance.Prefs.WindMetersPerSecond?10:20;

    private TrendAxisOptions PrimaryAxisOptions(int metric)=>metric switch
    {
        0 => new(AllowNegative:true),
        1 => new(AllowNegative:false,AnchorZero:true,HardMax:100,DefaultZeroMax:100),
        2 => new(AllowNegative:false,AnchorZero:true,DefaultZeroMax:WindDefaultMax()),
        3 => new(AllowNegative:false,AnchorZero:false,DefaultZeroMax:1020),
        4 => new(AllowNegative:false,AnchorZero:false,HardMax:100,DefaultZeroMax:100),
        5 => new(AllowNegative:false,AnchorZero:true,DefaultZeroMax:4),
        6 => new(AllowNegative:false,AnchorZero:true,DefaultZeroMax:50),
        _ => new()
    };

    private void RenderTrend(bool animateMetricSwitch,int slideDirection=0)
    {
        _metricRail.Visibility=_forecast==null?Visibility.Collapsed:Visibility.Visible;
        if(_forecast is not {} f)
        {
            _numeric.CancelAll();
            _trendContent.Children.Clear();
            _trendChromeAttached=false;
            _chartKeyHandler=null;
            _trendBadge.Text="";
            _trendContent.Children.Add(_trendEmptyNotice);
            return;
        }

        EnsureTrendChrome();
        StyleMetricPills();

        var zone=WeatherClock.CityZone(f,_city);
        var now=DateTimeOffset.UtcNow;
        var today=WeatherClock.Today(now,zone);
        var fresh=WeatherClock.IsFreshObservation(f,now);
        var isReference=f.Source=="MET Norway";
        var hours=WeatherClock.FutureHours(f with{Hours=WeatherDetails.SupplementHours(f,_details?.Forecast)},zone?.Id,now);
        var air=_details?.HourlyAir??[];
        WeatherAirPoint? Air(HourForecast hour)=>air.FirstOrDefault(a=>
        {
            if(hour.ForecastTime is {} stamp)return Math.Abs((a.Time-stamp).TotalMinutes)<30;
            return Math.Abs((Local(a.Time,zone)-hour.Time).TotalMinutes)<30;
        });
        var hourlyAir=hours.Select(Air).ToArray();
        var hasCurrent=fresh||isReference;
        DateTime HourTime(HourForecast hour)=>hour.ForecastTime is {} stamp?Local(stamp,zone):hour.Time;
        HourForecast? nearHour=null;
        if(hours.Length>0)
        {
            var deltaMinutes=hours[0].ForecastTime is {} firstStamp
                ?Math.Abs((firstStamp-now).TotalMinutes)
                :Math.Abs((hours[0].Time-now.LocalDateTime).TotalMinutes);
            if(deltaMinutes<=95)nearHour=hours[0];
        }

        var readings=new[]{hasCurrent?CurrentValue(f):null}
            .Concat(hours.Select((h,i)=>HourValue(h,hourlyAir[i]))).ToArray();
        string AxisLabel(HourForecast hour)
        {
            var local=HourTime(hour);
            return local.Date>today?$"明天 {local:HH:mm}":local.ToString("HH:mm",CultureInfo.InvariantCulture);
        }
        var labels=new[]{!fresh&&!isReference?"过期":_metric==1?"近 1h":isReference?"参考":"现在"}
            .Concat(hours.Select(AxisLabel)).ToArray();

        var (secondary,secondaryLabel,secondaryUnit,independentSecondary,secondaryAxis)=
            SecondarySeries(_metric,f,hours,nearHour,hasCurrent,now);
        var unit=Unit(f);
        var (lightColor,darkColor)=_metric==6&&f.Aqi is {} aqi&&double.IsFinite(aqi)
            ?(AqiColor(aqi,dark:false),AqiColor(aqi,dark:true))
            :MetricPalette[_metric];
        var (secLight,secDark)=SecondaryPalette[_metric];
        var chart=new WeatherTrendChart(
            readings,labels,unit,secondary,
            lightColor,darkColor,secLight,secDark,
            independentSecondary,
            PrimaryAxisOptions(_metric),
            secondaryAxis);

        var primaryColor=MetricColor(_metric);
        var secondaryColor=SecondaryColor(_metric);
        _trendLegendHost.Child=TrendKey(unit,primaryColor,chart.HasSecondaryData?secondaryLabel:null,secondaryUnit,secondaryColor,independentSecondary);
        _trendChartHost.Content=chart;

        var dark=ActualTheme==ElementTheme.Dark;
        if(AccessibilityMode.HighContrast||!dark&&_metric==6&&f.Aqi is >50 and <=100)
            _trendTagText.ClearValue(TextBlock.ForegroundProperty);
        else _trendTagText.Foreground=Ui.Brush(dark?primaryColor:MetricInk(primaryColor));
        _trendTagPill.Background=Ui.Brush(ColorHelper.FromArgb(dark?(byte)42:(byte)28,primaryColor.R,primaryColor.G,primaryColor.B));

        var mutedDot=dark?ColorHelper.FromArgb(160,186,198,216):ColorHelper.FromArgb(150,100,116,139);
        _trendFields[0].Dot.Fill=Ui.Brush(primaryColor);
        _trendFields[1].Dot.Fill=Ui.Brush(chart.HasSecondaryData?secondaryColor:mutedDot);
        _trendFields[2].Dot.Fill=Ui.Brush(mutedDot);

        var uvUsesCloud=_metric==5&&secondaryLabel=="云量";

        void SelectHour(int index,bool animateNumbers,bool isTabSwitch)
        {
            index=Math.Clamp(index,0,Math.Max(0,readings.Length-1));
            var hour=index==0?null:hours[index-1];
            var expired=index==0&&!fresh&&!isReference;
            var conditionName=f.ConditionText??WeatherNames.Describe(hour?.Code??f.Code);
            _trendTagText.Text=hour!=null?$"{HourTime(hour):HH:mm} 预报":
                expired?"实况过期":_metric==1?"未来 1 小时":isReference?"当前参考":"当前实况";
            var pinNote=_hourPinned&&hour!=null?" · 已锁定":"";
            _trendCaption.Text=hour!=null?$"{HourTime(hour):M/d} · {WeatherNames.Describe(hour.Code)}{pinNote}":
                expired?"滑动曲线查看逐时预报":conditionName;
            _trendBadge.Text="";
            var facts=TrendFacts(f,hour,nearHour,index==0?null:hourlyAir[index-1],readings[index],unit,expired,zone,now,uvUsesCloud);
            for(var i=0;i<_trendFields.Length;i++)
            {
                var (name,value,dot)=_trendFields[i];
                var present=i<facts.Count;
                dot.Visibility=present?Visibility.Visible:Visibility.Collapsed;
                if(i>0)_trendSeparators[i-1].Visibility=present?Visibility.Visible:Visibility.Collapsed;
                name.Text=present?facts[i].Name:"";
                ToolTipService.SetToolTip(name,present?facts[i].Name:null);
                var nextValue=present?facts[i].Value:"";
                _numeric.Set(value,nextValue,animateNumbers,emphasizeSwitch:isTabSwitch);
                ToolTipService.SetToolTip(value,nextValue.Length==0?null:nextValue);
            }
            ToolTipService.SetToolTip(_trendCaption,_trendCaption.Text);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(_trendChartHost,
                $"{_trendTagText.Text}，{string.Join("，",facts.Select(item=>$"{item.Name} {item.Value}"))}");
            chart.ShowPoint(index);
            _hour=index;
        }

        chart.SelectionChanged+=index=>{if(!_hourPinned)SelectHour(index,AnimationsEnabled,isTabSwitch:false);};
        chart.PointClicked+=index=>
        {
            _trendChartHost.Focus(FocusState.Pointer);
            if(_hourPinned&&_hour==index){_hourPinned=false;SelectHour(0,AnimationsEnabled,isTabSwitch:false);}
            else{_hourPinned=index>0;SelectHour(index,AnimationsEnabled,isTabSwitch:false);}
        };
        chart.PointerLeft+=()=>{if(!_hourPinned&&_hour!=0)SelectHour(0,AnimationsEnabled,isTabSwitch:false);};
        _chartKeyHandler=key=>
        {
            if(key==VirtualKey.Left){var next=Math.Max(0,_hour-1);_hourPinned=next>0;SelectHour(next,AnimationsEnabled,isTabSwitch:false);}
            else if(key==VirtualKey.Right){var next=Math.Min(Math.Max(0,readings.Length-1),_hour+1);_hourPinned=next>0;SelectHour(next,AnimationsEnabled,isTabSwitch:false);}
            else if(key==VirtualKey.Home){_hourPinned=false;SelectHour(0,AnimationsEnabled,isTabSwitch:false);}
            else if(key==VirtualKey.End){var last=Math.Max(0,readings.Length-1);_hourPinned=last>0;SelectHour(last,AnimationsEnabled,isTabSwitch:false);}
        };

        var shouldAnimate=animateMetricSwitch&&AnimationsEnabled;
        if(shouldAnimate)
        {
            NumericTextAnimator.Nudge(_trendChartHost,verticalOffset:0,horizontalOffset:slideDirection*10f,durationMs:210);
            NumericTextAnimator.Nudge(_trendLegendHost,verticalOffset:0,horizontalOffset:slideDirection*6f,durationMs:190);
        }
        SelectHour(Math.Clamp(_hour,0,Math.Max(0,readings.Length-1)),shouldAnimate,isTabSwitch:animateMetricSwitch);
    }

    private FrameworkElement TrendKey(string unit,Color primary,string? secondaryLabel,string secondaryUnit,Color secondary,bool splitRight=false)
    {
        FrameworkElement Key(string text,Color color,bool dashed=false)
        {
            var key=Ui.Row(5);
            if(dashed)
            {
                var dash=new Line{X1=0,X2=12,Y1=2,Y2=2,Height=4,Stroke=Ui.Brush(color),StrokeThickness=2,StrokeDashArray=[2,2],VerticalAlignment=VerticalAlignment.Center};
                key.Children.Add(dash);
            }
            else
            {
                key.Children.Add(new Border{Width=10,Height=2.5,CornerRadius=new CornerRadius(2),
                    VerticalAlignment=VerticalAlignment.Center,Background=Ui.Brush(color)});
            }
            var label=Ui.Text(text,11,.74);label.TextWrapping=TextWrapping.NoWrap;
            key.Children.Add(label);
            return key;
        }
        var primaryKey=Key(unit.Length==0?MetricTitle(_metric):$"{MetricTitle(_metric)} ({unit.Trim()})",primary);
        if(string.IsNullOrEmpty(secondaryLabel))return primaryKey;
        var secText=string.IsNullOrWhiteSpace(secondaryUnit)?secondaryLabel:$"{secondaryLabel} ({secondaryUnit.Trim()})";
        var secondaryKey=Key(secText,secondary,dashed:true);
        if(splitRight)
        {
            var bar=new Grid{ColumnSpacing=12};
            bar.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            bar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            bar.Children.Add(primaryKey);
            secondaryKey.HorizontalAlignment=HorizontalAlignment.Right;
            SetColumn(secondaryKey,1);
            bar.Children.Add(secondaryKey);
            return bar;
        }
        var legend=Ui.Row(14);
        legend.Children.Add(primaryKey);
        legend.Children.Add(secondaryKey);
        return legend;
    }

    private static string MetricTitle(int metric)=>metric switch
    {
        0=>"气温",1=>"降水概率",2=>"风速",5=>"紫外线",6=>"空气质量",_=>Metrics[metric]
    };

    private IReadOnlyList<(string Name,string Value)> TrendFacts(
        Forecast f,HourForecast? hour,HourForecast? nearHour,WeatherAirPoint? air,double? value,string unit,
        bool expired,TimeZoneInfo? zone,DateTimeOffset now,bool uvUsesCloud)
    {
        static string Format(double? number,string suffix,bool nonNegative=false,bool tracePrecision=false)
        {
            if(number is not {} n||!double.IsFinite(n))return "—";
            if(nonNegative&&n<0)n=0;
            if(tracePrecision&&n is > 0 and < 0.1)return $"{n:0.##}{suffix}";
            return $"{(Math.Abs(n)<0.05?0:n):0.#}{suffix}";
        }
        var primaryNonNeg=_metric!=0;
        var facts=new List<(string Name,string Value)>{(MetricTitle(_metric),Format(value,unit,nonNegative:primaryNonNeg))};
        if(expired)return facts;
        var degrees=App.Instance.Prefs.Fahrenheit?"°F":"°C";
        double? liveDew=f.DewPointC??WeatherCenterModel.EstimateDewPointC(f.Temperature,f.Humidity)??nearHour?.DewPointC;
        double? liveVis=f.VisibilityKm??nearHour?.VisibilityKm;
        double? liveGust=f.WindGustKmh??nearHour?.WindGustKmh;
        double? livePrecip=f.PrecipitationMm??ShortTermPrecipMm(f,now)??nearHour?.PrecipitationMm;
        double? liveCloud=f.CloudCover??nearHour?.CloudCover;

        double? DewFor(HourForecast? h)=>h==null?liveDew:(h.DewPointC??(h.Humidity is {} rh?WeatherCenterModel.EstimateDewPointC(h.Temperature,rh):null));

        switch(_metric)
        {
            case 0:
                var feels=hour==null?Degrees(f.FeelsLike):hour.FeelsLike is {} temperature?Degrees(temperature):(double?)null;
                var dew=DewFor(hour) is {} dewPoint?Degrees(dewPoint):(double?)null;
                facts.Add(("体感",Format(feels,degrees)));
                facts.Add(("露点",Format(dew,degrees)));
                break;
            case 1:
                var precip=hour==null?livePrecip:hour.PrecipitationMm;
                facts.Add(("降水量",Format(precip," mm",nonNegative:true,tracePrecision:true)));
                facts.Add(("湿度",Format(hour?.Humidity??(hour==null?f.Humidity:null),"%",nonNegative:true)));
                break;
            case 2:
                var gust=hour==null?liveGust:hour.WindGustKmh;
                facts.Add(("阵风",Format(Wind(gust)," "+WindLabel(),nonNegative:true)));
                var bearing=hour==null?f.WindDirection:(hour.WindDirection??DayPeriodWindDirection(f,hour,zone));
                if(WindUnits.Direction(bearing) is {} dir)
                    facts.Add(("风向",dir));
                else
                    facts.Add(("云量",Format(hour==null?liveCloud:hour.CloudCover,"%",nonNegative:true)));
                break;
            case 3:
                facts.Add(("湿度",Format(hour?.Humidity??(hour==null?f.Humidity:null),"%",nonNegative:true)));
                facts.Add(("能见度",Format(hour==null?liveVis:hour.VisibilityKm," km",nonNegative:true)));
                break;
            case 4:
                var humDew=DewFor(hour) is {} dp?Degrees(dp):(double?)null;
                facts.Add(("露点",Format(humDew,degrees)));
                facts.Add(("气温",Format(hour==null?Degrees(f.Temperature):Degrees(hour.Temperature),degrees)));
                break;
            case 5:
                if(uvUsesCloud)
                    facts.Add(("云量",Format(hour==null?liveCloud:hour.CloudCover,"%",nonNegative:true)));
                else
                    facts.Add(("能见度",Format(hour==null?liveVis:hour.VisibilityKm," km",nonNegative:true)));
                var uvVal=hour?.UvIndex??(hour==null?f.UvIndex:null);
                var uvLevel=uvVal is {} u&&double.IsFinite(u)&&u>=0
                    ?u switch{<3=>"弱",<6=>"中等",<8=>"强",<11=>"很强",_=>"极强"}
                    :"—";
                facts.Add(("等级",uvLevel));
                break;
            case 6:
                var vis=hour==null?liveVis:hour.VisibilityKm;
                facts.Add(("能见度",Format(vis," km",nonNegative:true)));
                if(hour==null)
                {
                    if(f.Pm25 is {} pm25)facts.Add(("PM2.5",Format(pm25," μg/m³",nonNegative:true)));
                    else if(f.Pm10 is {} pm10)facts.Add(("PM10",Format(pm10," μg/m³",nonNegative:true)));
                    else facts.Add(("等级",string.IsNullOrWhiteSpace(f.AqiCategory)?"—":f.AqiCategory));
                }
                else if(air?.Pollutants is {Count:>0} pollutants)
                {
                    var top=pollutants.OrderBy(p=>p.Name is "PM2.5" or "PM 2.5"?0:p.Name is "PM10" or "PM 10"?1:2).First();
                    var unitSuffix=string.IsNullOrWhiteSpace(top.Unit)?"":" "+top.Unit.Trim();
                    facts.Add((top.Name,Format(top.Value,unitSuffix,nonNegative:true)));
                }
                else if(!string.IsNullOrWhiteSpace(air?.Category))
                {
                    facts.Add(("等级",air.Category));
                }
                else
                {
                    facts.Add(("湿度",Format(hour.Humidity,"%",nonNegative:true)));
                }
                break;
        }
        return facts;
    }

    private double? CurrentValue(Forecast f)=>_metric switch
    {
        0=>Degrees(f.Temperature),1=>f.Rain,2=>Wind(f.Wind),3=>f.PressureHpa,4=>f.Humidity,5=>f.UvIndex,6=>f.Aqi,_=>null
    };
    private double? HourValue(HourForecast h,WeatherAirPoint? air)=>_metric switch
    {
        0=>Degrees(h.Temperature),1=>h.PrecipitationProbability??h.Rain,2=>Wind(h.WindKmh),3=>h.PressureHpa,
        4=>h.Humidity,5=>h.UvIndex,6=>air?.Aqi,_=>null
    };
    private string Unit(Forecast f)=>_metric switch
    {
        0=>App.Instance.Prefs.Fahrenheit?"°F":"°C",1 or 4=>"%",2=>" "+WindLabel(),
        3=>" hPa",5=>" UVI",6=>" "+f.AqiStandard,_=>""
    };
    private static double Degrees(double temp)=>App.Instance.Prefs.Fahrenheit?temp*1.8+32:temp;
    private static string WindLabel()=>WindUnits.Label(App.Instance.Prefs.WindMetersPerSecond,App.Instance.Prefs.WindBeaufort);
    private static double? Wind(double? speed)=>WindUnits.Value(speed,App.Instance.Prefs.WindMetersPerSecond,App.Instance.Prefs.WindBeaufort);
    private static DateTime Local(DateTimeOffset time,TimeZoneInfo? zone)=>
        zone==null?time.DateTime:TimeZoneInfo.ConvertTime(time,zone).DateTime;

    private Border IndexCategoryBadge(string categoryText,Color tone,bool dark)
    {
        var label=Ui.Text(categoryText,11.5);
        label.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        label.Foreground=Ui.Brush(!dark&&!AccessibilityMode.HighContrast?MetricInk(tone):tone);
        label.TextWrapping=TextWrapping.NoWrap;
        return new Border
        {
            Child=label,
            CornerRadius=new CornerRadius(6),
            Padding=new Thickness(6,1.5,6,1.5),
            VerticalAlignment=VerticalAlignment.Center,
            Background=Ui.Brush(ColorHelper.FromArgb(dark?(byte)36:(byte)22,tone.R,tone.G,tone.B))
        };
    }

    private void RenderIndices(string? keyboardFocus=null,bool animateSwitch=false,int slideDirection=0)
    {
        if(_forecast is not {} f)
        {
            _indexDayViews.Clear();_indexCacheForecast=null;
            _indexBodyStage.Stop(clearAll:true);
            _indices.Children.Clear();
            _indexChromeAttached=false;
            _indexButtons=null;_indexButtonDates=[];
            return;
        }

        if(!_indexChromeAttached)
        {
            _indices.Children.Clear();
            _indices.Children.Add(_indexAirHeaderHost);
            _indices.Children.Add(_indexNoticeHost);
            _indices.Children.Add(_indexPickerHost);
            _indices.Children.Add(_indexBodyStage);
            _indexChromeAttached=true;
        }

        var zone=WeatherClock.CityZone(f,_city);
        var today=WeatherClock.Today(DateTimeOffset.UtcNow,zone);
        var indices=_details?.Indices??[];
        var air=_details?.DailyAir??[];
        var dates=WeatherDetails.IndexDates(_details,today,zone);
        var dark=ActualTheme==ElementTheme.Dark;
        var prefs=App.Instance.Prefs;
        var style=$"{ActualTheme}|{prefs.ChineseFontFamily}|{prefs.WesternFontFamily}|{prefs.FontFamily}|{prefs.LyricsFontSize}|{_indexUiSettings.TextScaleFactor}|{AccessibilityMode.HighContrast}";
        var changed=_indexCacheCity!=_city||!ReferenceEquals(_indexCacheForecast,f)||!ReferenceEquals(_indexCacheDetails,_details)||
            _indexCacheStyle!=style||_indexCacheToday!=today||_indexCacheStatus!=_detailsStatus||_indexCacheRetry!=_canRetry;
        if(changed)
        {
            _indexDayViews.Clear();_indexCacheCity=_city;_indexCacheForecast=f;_indexCacheDetails=_details;_indexCacheStyle=style;
            _indexCacheToday=today;_indexCacheStatus=_detailsStatus;_indexCacheRetry=_canRetry;
        }

        if(_indexSource!=f.Source)
        {
            _indexSource=f.Source;
            _indexBodyStage.MinHeight=0;
        }

        if(changed)
        {
        // Compact current air strip if available
        if(f.Aqi is {} curAqi&&double.IsFinite(curAqi))
        {
            var airRow=new Grid{ColumnSpacing=8};
            airRow.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            airRow.ColumnDefinitions.Add(new(){Width=GridLength.Auto,MaxWidth=170});
            airRow.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            airRow.Children.Add(new Ellipse{Width=7,Height=7,Fill=Ui.Brush(AqiColor(curAqi,dark)),VerticalAlignment=VerticalAlignment.Center});
            var aqiLabel=Ui.Tabular(Ui.Text($"现在 · {f.AqiStandard} {curAqi:0} {WeatherAir.Caption(f)}".TrimEnd(),12));
            aqiLabel.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
            aqiLabel.TextWrapping=TextWrapping.NoWrap;
            aqiLabel.TextTrimming=TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(aqiLabel,aqiLabel.Text);
            SetColumn(aqiLabel,1);
            airRow.Children.Add(aqiLabel);
            var sub=new List<string>();
            if(f.Pm25 is {} pm25&&double.IsFinite(pm25))sub.Add($"PM2.5 {pm25:0.#}");
            if(f.Pm10 is {} pm10&&double.IsFinite(pm10))sub.Add($"PM10 {pm10:0.#}");
            if(sub.Count>0)
            {
                var pollutants=Ui.Tabular(Ui.Text(string.Join(" · ",sub)+" μg/m³",11,.68));
                pollutants.TextWrapping=TextWrapping.NoWrap;
                pollutants.TextTrimming=TextTrimming.CharacterEllipsis;
                ToolTipService.SetToolTip(pollutants,pollutants.Text);
                SetColumn(pollutants,2);
                airRow.Children.Add(pollutants);
            }
            _indexAirHeaderHost.Child=airRow;
            _indexAirHeaderHost.Visibility=Visibility.Visible;
        }
        else
        {
            _indexAirHeaderHost.Child=null;
            _indexAirHeaderHost.Visibility=Visibility.Collapsed;
        }

        if(dates.Length==0||_detailsStatus!=null)
        {
            var emptyRow=new Grid{ColumnSpacing=10};
            emptyRow.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            emptyRow.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            var notice=Ui.StatusText(_detailsStatus??"当前天气来源暂未提供未来 3 天生活指数。",12);
            notice.VerticalAlignment=VerticalAlignment.Center;
            emptyRow.Children.Add(notice);
            if(_canRetry)
            {
                var retry=new Button{Content="重试",FontSize=12,Padding=new Thickness(12,4,12,4),MinHeight=30};
                Ui.CommandFeedback(retry);retry.Click+=(_,_)=>_reload();
                SetColumn(retry,1);emptyRow.Children.Add(retry);
            }
            _indexNoticeHost.Child=emptyRow;
            _indexNoticeHost.Visibility=Visibility.Visible;
        }
        else
        {
            _indexNoticeHost.Child=null;
            _indexNoticeHost.Visibility=Visibility.Collapsed;
        }
        }

        if(dates.Length==0)
        {
            _indexBodyStage.Stop(clearAll:true);
            _indexPickerHost.Visibility=Visibility.Collapsed;
            _indexBodyStage.Visibility=Visibility.Collapsed;
            _indexButtons=null;_indexButtonDates=[];
            return;
        }

        _indexPickerHost.Visibility=Visibility.Visible;
        _indexBodyStage.Visibility=Visibility.Visible;

        var day=dates.Contains(_indexDay??default)?_indexDay!.Value:dates[0];
        var dayIndex=Array.IndexOf(dates,day);
        if(_indexButtons==null||_indexButtonToday!=today||!_indexButtonDates.SequenceEqual(dates))
        {
            _indexPickerHost.Children.Clear();
            _indexPickerHost.ColumnDefinitions.Clear();
            _indexPickerHost.RowDefinitions.Clear();
            _indexButtonDates=dates;
            _indexButtonToday=today;
            _indexButtons=ChoiceRow(_indexPickerHost,dates.Select(d=>$"{WeatherClock.DayLabel(d,today)} {d:M/d}").ToArray(),i=>
            {
                if(i<0||i>=_indexButtonDates.Length)return;
                var targetDate=_indexButtonDates[i];
                var currentIndex=Array.IndexOf(_indexButtonDates,_indexDay??_indexButtonDates[0]);
                if(currentIndex<0)currentIndex=0;
                if(i==currentIndex)return;
                var dir=i>currentIndex?1:-1;
                _indexDay=targetDate;
                _expandedIndex=null;
                RenderIndices(animateSwitch:true,slideDirection:dir);
            });
        }
        Select(_indexButtons,dayIndex);

        if(_indexDayViews.TryGetValue(day,out var cached)&&
            VisualTreeHelper.GetParent(cached.Body)!=null&&!_indexBodyStage.IsCurrent(cached.Body))
            _indexDayViews.Remove(day); // An outgoing animation still owns this view during an immediate reversal.
        if(!_indexDayViews.TryGetValue(day,out var view))
            _indexDayViews[day]=view=BuildIndexDay(day,f,indices,air,zone,dark);
        view.Expand(_expandedIndex,false);
        if(!_indexBodyStage.IsCurrent(view.Body))_indexBodyStage.Show(view.Body,animateSwitch&&AnimationsEnabled,slideDirection);
        if(keyboardFocus is {} type&&view.Buttons.TryGetValue(type,out var target))
        {
            if(target.IsLoaded)target.Focus(FocusState.Keyboard);
            else
            {
                void RestoreFocus(object s,RoutedEventArgs e)
                {
                    target.Loaded-=RestoreFocus;
                    if(_indexBodyStage.IsCurrent(view.Body))target.Focus(FocusState.Keyboard);
                }
                target.Loaded+=RestoreFocus;
            }
        }
    }

    private IndexDayView BuildIndexDay(DateTime day,Forecast f,IReadOnlyList<WeatherLifeIndex> indices,
        IReadOnlyList<WeatherAirPoint> air,TimeZoneInfo? zone,bool dark)
    {
        var body=Ui.Stack(8);
        body.VerticalAlignment=VerticalAlignment.Top;
        if(air.FirstOrDefault(a=>Local(a.Time,zone).Date==day) is {} outlook&&outlook.Aqi is {} predicted&&double.IsFinite(predicted))
        {
            var outlookRow=Ui.Row(6);
            outlookRow.Children.Add(new Ellipse{Width=6,Height=6,Fill=Ui.Brush(AqiColor(predicted,dark)),VerticalAlignment=VerticalAlignment.Center});
            var txt=Ui.Tabular(Ui.Text($"{day:M/d} 预报 · {outlook.Standard??f.AqiStandard} {predicted:0} {outlook.Category}".TrimEnd(),12,.84));
            ToolTipService.SetToolTip(txt,txt.Text);
            outlookRow.Children.Add(txt);body.Children.Add(outlookRow);
        }
        var dayItems=indices.Where(i=>i.Date.Date==day).DistinctBy(i=>i.Type).ToArray();
        var grid=new Grid{ColumnSpacing=6,RowSpacing=6};
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        var states=new Dictionary<string,(Button Button,WeatherLifeIndex Item,Color Tone,int Row)>(StringComparer.Ordinal);
        Action<string?,bool>? updateExpansion=null;
        for(var i=0;i<dayItems.Length;i++)
        {
            var item=dayItems[i];var row=i/2;
            if(i%2==0)grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
            var level=WeatherCenterModel.ClassifyLifeIndex(item.Category,item.Type);
            var tone=LifeIndexColor(level);
            var cell=new Grid{ColumnSpacing=5};
            cell.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            cell.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            cell.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            cell.Children.Add(WeatherAstronomyVisuals.LifeIndexIcon(item.Type,item.Name,tone,13));
            var name=Ui.Text(item.Name,12,.82);name.TextWrapping=TextWrapping.NoWrap;name.TextTrimming=TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(name,item.Name);
            SetColumn(name,1);cell.Children.Add(name);
            var badge=IndexCategoryBadge(item.Category,tone,dark);
            SetColumn(badge,2);cell.Children.Add(badge);
            var button=new Button{Content=cell,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Padding=new Thickness(8,6,8,6),CornerRadius=new CornerRadius(9),BorderThickness=new Thickness(1)};
            Ui.PressFeedback(button);
            Style(button,tone,false);
            ToolTipService.SetToolTip(button,$"{item.Name} · {item.Category}");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,$"{item.Name} {item.Category}");
            button.Click+=(_,_)=>
            {
                if(!_indexBodyStage.IsCurrent(body))return;
                _expandedIndex=_expandedIndex==item.Type?null:item.Type;
                _indexBodyStage.MinHeight=0;
                updateExpansion?.Invoke(_expandedIndex,true);
            };
            states[item.Type]=(button,item,tone,row);
            SetRow(button,row);SetColumn(button,i%2);grid.Children.Add(button);
        }
        if(dayItems.Length==0)body.Children.Add(Ui.Text("该日期暂无生活指数。",12,.72));
        else body.Children.Add(grid);
        string? expanded=null;FrameworkElement? drawer=null;var expandedRow=-1;
        updateExpansion=(requested,animate)=>
        {
            if(requested!=null&&!states.ContainsKey(requested))requested=null;
            if(expanded==requested)return;
            if(expanded!=null&&states.TryGetValue(expanded,out var previous))Style(previous.Button,previous.Tone,false);
            if(drawer!=null){grid.Children.Remove(drawer);grid.RowDefinitions.RemoveAt(expandedRow+1);drawer=null;}
            expanded=requested;expandedRow=expanded==null?-1:states[expanded].Row;
            foreach(var state in states.Values)SetRow(state.Button,state.Row+(expandedRow>=0&&state.Row>expandedRow?1:0));
            if(expanded!=null)
            {
                var selected=states[expanded];Style(selected.Button,selected.Tone,true);
                grid.RowDefinitions.Insert(expandedRow+1,new(){Height=GridLength.Auto});
                drawer=BuildIndexDrawer(selected.Item,dark);
                SetRow(drawer,expandedRow+1);SetColumnSpan(drawer,2);grid.Children.Add(drawer);
                if(animate&&AnimationsEnabled)NumericTextAnimator.Nudge(drawer,verticalOffset:5,durationMs:180);
            }
        };
        return new(body,states.ToDictionary(pair=>pair.Key,pair=>pair.Value.Button,StringComparer.Ordinal),updateExpansion);

        void Style(Button button,Color tone,bool selected)
        {
            button.Background=selected?Ui.Brush(ColorHelper.FromArgb(dark?(byte)34:(byte)22,tone.R,tone.G,tone.B)):
                Ui.Brush(Colors.Transparent);
            button.BorderBrush=selected?Ui.Brush(ColorHelper.FromArgb(dark?(byte)110:(byte)85,tone.R,tone.G,tone.B)):
                Ui.Brush(Colors.Transparent);
            SetSolidResource(button,"ButtonBackgroundPointerOver",ColorHelper.FromArgb(selected?(byte)48:(byte)20,tone.R,tone.G,tone.B));
            SetSolidResource(button,"ButtonBackgroundPressed",ColorHelper.FromArgb(selected?(byte)62:(byte)32,tone.R,tone.G,tone.B));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(button,selected?"已展开":"已折叠");
        }
    }

    private FrameworkElement BuildIndexDrawer(WeatherLifeIndex active,bool dark)
    {
        var activeTone=LifeIndexColor(WeatherCenterModel.ClassifyLifeIndex(active.Category,active.Type));
        var drawerRow=new Grid{ColumnSpacing=8};
        drawerRow.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        drawerRow.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        drawerRow.Children.Add(new Border{Width=3,CornerRadius=new CornerRadius(2),Background=Ui.Brush(activeTone),Margin=new Thickness(0,2,0,2)});
        var detail=Ui.Stack(4);var headingRow=Ui.Row(6);
        headingRow.Children.Add(WeatherAstronomyVisuals.LifeIndexIcon(active.Type,active.Name,activeTone,14));
        var headingName=Ui.Text(active.Name,12);headingName.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        headingRow.Children.Add(headingName);headingRow.Children.Add(IndexCategoryBadge(active.Category,activeTone,dark));
        detail.Children.Add(headingRow);detail.Children.Add(Ui.Text(string.IsNullOrWhiteSpace(active.Text)?"此指数暂无详细说明。":active.Text,12,.82));
        SetColumn(detail,1);drawerRow.Children.Add(detail);
        return new Border{Padding=new Thickness(10,8,10,8),CornerRadius=new CornerRadius(9),
            Background=Ui.Brush(ColorHelper.FromArgb(dark?(byte)26:(byte)16,activeTone.R,activeTone.G,activeTone.B)),
            BorderThickness=new Thickness(1),BorderBrush=Ui.Brush(ColorHelper.FromArgb(dark?(byte)52:(byte)36,activeTone.R,activeTone.G,activeTone.B)),Child=drawerRow};
    }

    private void RenderDays(bool animateSwitch,int slideDirection=0)
    {
        _numeric.CancelMany(_dayAnimatedTexts);
        _dayAnimatedTexts.Clear();
        var days=_forecast is {} forecast?WeatherClock.UpcomingDays(forecast,_city,DateTimeOffset.UtcNow,10).ToArray():[];
        if(days.Length==0)
        {
            _dayBodyStage.Stop(clearAll:true);
            _days.Children.Clear();
            _dayChromeAttached=false;
            _dayButtons=null;_dayButtonDates=[];
            _daysBadge.Text="";
            _days.Children.Add(Ui.Text("当前没有逐日预报",12,.72));
            return;
        }
        var index=Array.FindIndex(days,d=>d.Date.Date==_day?.Date);if(index<0)index=0;
        var zone=WeatherClock.CityZone(_forecast,_city);
        var now=DateTimeOffset.UtcNow;
        var today=WeatherClock.Today(now,zone);
        var day=days[index];
        var dark=ActualTheme==ElementTheme.Dark;
        _daysBadge.Text=$"{WeatherClock.DayLabel(day.Date,today)} {day.Date:M/d} · 第 {index+1}/{days.Length} 天";

        if(!_dayChromeAttached)
        {
            _days.Children.Clear();
            _days.Children.Add(_dayPickerHost);
            _days.Children.Add(Ui.Hairline());
            _days.Children.Add(_dayBodyStage);
            _dayChromeAttached=true;
        }

        if(_daySource!=_forecast?.Source)
        {
            _daySource=_forecast?.Source;
            _dayBodyStage.MinHeight=0;
        }

        var dates=days.Select(d=>d.Date).ToArray();
        if(_dayButtons==null||_dayButtonToday!=today||!_dayButtonDates.SequenceEqual(dates))
        {
            _dayPickerHost.Children.Clear();
            _dayPickerHost.ColumnDefinitions.Clear();
            _dayPickerHost.RowDefinitions.Clear();
            _dayButtonDates=dates;
            _dayButtonToday=today;
            string DateLabel(DayForecast date)=>$"{WeatherClock.DayLabel(date.Date,today)} {date.Date:M/d}";
            _dayButtons=ChoiceRow(_dayPickerHost,days.Select(DateLabel).ToArray(),
                i=>
                {
                    if(i<0||i>=_dayButtonDates.Length)return;
                    var targetDate=_dayButtonDates[i];
                    var currentIndex=Array.IndexOf(_dayButtonDates,_day??_dayButtonDates[0]);
                    if(currentIndex<0)currentIndex=0;
                    if(i==currentIndex)return;
                    var dir=i>currentIndex?1:-1;
                    _day=targetDate;
                    RenderDays(animateSwitch:true,slideDirection:dir);
                },5,datePicker:true);
        }
        Select(_dayButtons,index,datePicker:true);

        var shouldAnimate=animateSwitch&&AnimationsEnabled;
        var body=Ui.Stack(10);
        body.VerticalAlignment=VerticalAlignment.Top;

        var detail=_details?.Forecast.Days.FirstOrDefault(d=>d.Date.Date==day.Date.Date)??day;
        var range=new Grid{ColumnSpacing=10};
        range.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        range.ColumnDefinitions.Add(new(){Width=new GridLength(36)});
        range.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        range.ColumnDefinitions.Add(new(){Width=new GridLength(36)});
        var headline=Ui.Row(7);
        headline.Children.Add(new WeatherGlyph(day.Code,true,26));
        var cond=Ui.Text(WeatherNames.Describe(day.Code),14);cond.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        headline.Children.Add(cond);
        range.Children.Add(headline);

        var lowText=App.Instance.Temperature(day.Min);
        var highText=App.Instance.Temperature(day.Max);
        var low=Ui.Tabular(Ui.Text(lowText,13,.68));low.HorizontalAlignment=HorizontalAlignment.Right;low.TextWrapping=TextWrapping.NoWrap;
        SetColumn(low,1);range.Children.Add(low);
        var track=TemperaturePalette.RangeTrack(day.Min,day.Max,days.Min(d=>d.Min),days.Max(d=>d.Max),
            ColorHelper.FromArgb(28,128,128,142));
        SetColumn(track,2);range.Children.Add(track);
        var high=Ui.Tabular(Ui.Text(highText,13));high.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;high.HorizontalAlignment=HorizontalAlignment.Right;high.TextWrapping=TextWrapping.NoWrap;
        SetColumn(high,3);range.Children.Add(high);
        body.Children.Add(range);

        if(shouldAnimate&&_prevDayLow!=null){_dayAnimatedTexts.Add(low);_numeric.Set(low,lowText,true,emphasizeSwitch:false,previousTextOverride:_prevDayLow,allowNudge:false);}
        if(shouldAnimate&&_prevDayHigh!=null){_dayAnimatedTexts.Add(high);_numeric.Set(high,highText,true,emphasizeSwitch:false,previousTextOverride:_prevDayHigh,allowNudge:false);}
        _prevDayLow=lowText;_prevDayHigh=highText;

        void AddDetailPair(FrameworkElement? first,FrameworkElement? second)
        {
            if(first==null&&second==null)return;
            body.Children.Add(Ui.Hairline());
            if(first==null||second==null)
            {
                body.Children.Add((first??second)!);
                return;
            }

            var pair=new Grid{ColumnSpacing=12};
            pair.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            pair.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            pair.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            pair.Children.Add(first);
            var separator=Ui.Hairline(vertical:true);
            separator.Margin=new Thickness(0,2,0,2);
            SetColumn(separator,1);pair.Children.Add(separator);
            SetColumn(second,2);pair.Children.Add(second);
            body.Children.Add(pair);
        }

        StackPanel DetailCard(string title,UIElement? titleIcon=null)
        {
            var card=Ui.Stack(5);
            if(titleIcon!=null)
            {
                var headRow=Ui.Row(5);
                headRow.Children.Add(titleIcon);
                var name=Ui.Text(title,12);
                name.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
                headRow.Children.Add(name);
                card.Children.Add(headRow);
            }
            else
            {
                var name=Ui.Text(title,12);
                name.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
                card.Children.Add(name);
            }
            return card;
        }

        void AddFact(StackPanel card,string label,string? value,UIElement? icon=null)
        {
            if(string.IsNullOrWhiteSpace(value))return;
            var fact=new Grid{ColumnSpacing=8};
            fact.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            fact.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            if(icon!=null)
            {
                var leftRow=Ui.Row(5);
                leftRow.Children.Add(icon);
                leftRow.Children.Add(Ui.Text(label,11,.68));
                fact.Children.Add(leftRow);
            }
            else
            {
                fact.Children.Add(Ui.Text(label,11,.68));
            }
            var reading=Ui.Tabular(Ui.Text(value,12));
            reading.TextAlignment=TextAlignment.Right;
            SetColumn(reading,1);fact.Children.Add(reading);
            card.Children.Add(fact);
        }

        StackPanel? PeriodCard(string title,WeatherPeriod? period,bool isDayCard)
        {
            if(period==null)return null;
            var card=DetailCard(title,isDayCard?WeatherAstronomyVisuals.DaytimeIcon(dark):WeatherAstronomyVisuals.NighttimeIcon(dark));
            AddFact(card,"天气",period.Text);
            var app=App.Instance;
            if(period.Min is {} min&&period.Max is {} max&&min!=max)
                AddFact(card,"气温",$"{app.Temperature(min)} 至 {app.Temperature(max)}");
            else if((period.Max??period.Min) is {} temperature)
                AddFact(card,"气温",app.Temperature(temperature));
            if(period.Humidity is {} humidity)AddFact(card,"相对湿度",$"{humidity:0}%");
            var direction=WindUnits.Direction(period.WindDirection);
            AddFact(card,"风",Wind(period.WindKmh) is {} wind?$"{wind:0.#} {WindLabel()} {direction}".TrimEnd():direction);
            if(period.PrecipitationProbability is {} rain)AddFact(card,"降水概率",$"{rain:0}%");
            return card.Children.Count>1?card:null;
        }

        var daytime=PeriodCard("白天",detail.Daytime??day.Daytime,isDayCard:true);
        var nighttime=PeriodCard("夜间",detail.Nighttime??day.Nighttime,isDayCard:false);
        AddDetailPair(daytime,nighttime);

        // Local civil dates matter for events that occur after midnight.
        DateTimeOffset? Event(string? text)
        {
            if(TimeOnly.TryParseExact(text,["HH:mm","HH:mm:ss"],CultureInfo.InvariantCulture,
                DateTimeStyles.None,out var time))text=$"{day.Date:yyyy-MM-dd}T{time:HH:mm:ss}";
            return WeatherClock.Timestamp(text,zone);
        }
        string Time(DateTimeOffset? value)
        {
            if(value is not {} instant)return "—";
            var local=WeatherClock.Local(instant,zone);
            var prefix=(local.Date-day.Date.Date).Days switch {0=>"",1=>"次日 ",-1=>"前日 ",_=>$"{local:M/d} "};
            return prefix+local.ToString("HH:mm",CultureInfo.InvariantCulture);
        }
        void EventTimes(StackPanel card,string leftLabel,string rightLabel,DateTimeOffset? left,DateTimeOffset? right)
        {
            var grid=new Grid{ColumnSpacing=4};
            for(var i=0;i<2;i++)
            {
                grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
                var column=Ui.Stack(3);
                var label=Ui.Text(i==0?leftLabel:rightLabel,11,.74);
                var value=Ui.Tabular(Ui.Text(Time(i==0?left:right),12.5));
                value.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
                label.TextAlignment=value.TextAlignment=i==0?TextAlignment.Left:TextAlignment.Right;
                column.Children.Add(label);column.Children.Add(value);
                SetColumn(column,i);grid.Children.Add(column);
            }
            card.Children.Add(grid);
            card.Children.Add(Ui.Hairline());
        }

        var astro=detail.Astro??day.Astro;
        var sunrise=Event(astro?.Sunrise??day.Astro?.Sunrise);
        var sunset=Event(astro?.Sunset??day.Astro?.Sunset);
        StackPanel? sun=null;
        if(sunrise!=null||sunset!=null)
        {
            sun=DetailCard("太阳",WeatherAstronomyVisuals.DaylightIcon(dark));
            var liveNow=day.Date.Date==today?now:(DateTimeOffset?)null;
            sun.Children.Add(WeatherAstronomyVisuals.SolarArc(sunrise,sunset,liveNow,dark));
            EventTimes(sun,"日出","日落",sunrise,sunset);
            var length="—";
            if(sunrise is {} rise&&sunset is {} set&&set>rise&&set-rise<TimeSpan.FromDays(1))
            {
                var duration=set-rise;
                length=$"{duration.Hours} 小时 {duration.Minutes} 分";
            }
            AddFact(sun,"白昼时长",length);
        }

        var moon=DetailCard("月亮",WeatherAstronomyVisuals.NighttimeIcon(dark));
        var moonrise=Event(astro?.Moonrise??day.Astro?.Moonrise);
        var moonset=Event(astro?.Moonset??day.Astro?.Moonset);
        var phase=DailyMoon.ForDate(day.Date,zone);
        var phaseRow=Ui.Row(10);
        phaseRow.Height=50;
        phaseRow.Children.Add(WeatherAstronomyVisuals.MoonPhaseDisc(phase,dark));
        var phaseText=Ui.Stack(2);
        phaseText.VerticalAlignment=VerticalAlignment.Center;
        var phaseTitle=Ui.Text(phase.Name,13.5);
        phaseTitle.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        phaseText.Children.Add(phaseTitle);
        phaseText.Children.Add(Ui.Tabular(Ui.Text($"亮面约 {phase.Illumination*100:0.#}%",11,.75)));
        phaseRow.Children.Add(phaseText);
        ToolTipService.SetToolTip(phaseRow,"按当地时间 20:00 估算月相和亮面比例");
        moon.Children.Add(phaseRow);
        EventTimes(moon,"月升","月落",moonrise,moonset);
        AddFact(moon,"月相变化",phase.Trend);
        AddDetailPair(sun,moon);

        // 3-column summary footer strip
        var footerItems=new (string Label,string Value)[]
        {
            ("降水概率",(detail.Rain??day.Rain) is {} r?$"{r:0}%":"—"),
            ("最高阵风",Wind(detail.WindGustMaxKmh??day.WindGustMaxKmh) is {} g?$"{g:0.#} {WindLabel()}":"—"),
            ("最高紫外",(detail.UvIndexMax??day.UvIndexMax) is {} u?$"{u:0.#} UVI":"—")
        };
        body.Children.Add(Ui.Hairline());
        var footer=new Grid{ColumnSpacing=0};
        for(var i=0;i<footerItems.Length;i++)
        {
            if(i>0)footer.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            footer.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            if(i>0){var sep=Ui.Hairline(vertical:true);sep.Margin=new Thickness(0,3,0,3);SetColumn(sep,i*2-1);footer.Children.Add(sep);}
            var box=Ui.Stack(2);box.Padding=new Thickness(i==0?2:10,2,4,2);
            box.Children.Add(Ui.Text(footerItems[i].Label,10.5,.65));
            var v=Ui.Tabular(Ui.Text(footerItems[i].Value,13.5));v.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
            box.Children.Add(v);
            SetColumn(box,i*2);footer.Children.Add(box);
            if(shouldAnimate&&_prevDayFooter[i]!=null)
            {
                _dayAnimatedTexts.Add(v);
                _numeric.Set(v,footerItems[i].Value,true,emphasizeSwitch:false,previousTextOverride:_prevDayFooter[i],allowNudge:false);
            }
            _prevDayFooter[i]=footerItems[i].Value;
        }
        body.Children.Add(footer);

        _dayBodyStage.Show(body,shouldAnimate,slideDirection);
    }

    private void AddSection(string title,StackPanel contents,TextBlock? trailing)
    {
        var group=Ui.Stack(6);
        var head=new Grid();
        head.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        head.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var label=Ui.Text(title,12.5,.72);label.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;label.Margin=new Thickness(2,0,0,0);
        head.Children.Add(label);
        if(trailing!=null){trailing.HorizontalAlignment=HorizontalAlignment.Right;trailing.VerticalAlignment=VerticalAlignment.Center;SetColumn(trailing,1);head.Children.Add(trailing);}
        group.Children.Add(head);
        group.Children.Add(Ui.DataCard(contents,12,12));
        _sections.Children.Add(group);
    }

    private static Button[] ChoiceRow(Grid grid,string[] labels,Action<int> choose,int columns=int.MaxValue,bool datePicker=false)
    {
        columns=Math.Min(columns,labels.Length);
        for(var column=0;column<columns;column++)grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        var result=new Button[labels.Length];
        for(var i=0;i<labels.Length;i++)
        {
            var index=i;
            if(i%columns==0)grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
            var label=Ui.Text(labels[i],datePicker?12:11.5);label.TextWrapping=TextWrapping.NoWrap;label.TextTrimming=TextTrimming.CharacterEllipsis;
            var button=new Button{Content=label,Padding=new Thickness(datePicker?3:4,4,datePicker?3:4,4),MinHeight=26,MinWidth=0,HorizontalAlignment=HorizontalAlignment.Stretch,
                HorizontalContentAlignment=HorizontalAlignment.Center,CornerRadius=new CornerRadius(11),BorderThickness=new Thickness(0)};
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,labels[i]);
            ToolTipService.SetToolTip(button,labels[i]);
            Ui.PressFeedback(button);
            button.Click+=(_,_)=>choose(index);result[i]=button;
            SetRow(button,i/columns);SetColumn(button,i%columns);grid.Children.Add(button);
        }
        return result;
    }

    private static void Select(Button[] buttons,int index,bool datePicker=false)
    {
        for(var i=0;i<buttons.Length;i++)
        {
            var selected=i==index;
            if(buttons[i].Tag is bool previous&&previous==selected)continue;
            buttons[i].Tag=selected;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(buttons[i],selected?"已选中":"");
            Ui.SelectionState(buttons[i],selected);
            if(!datePicker&&buttons[i].Content is TextBlock label)
                label.FontWeight=selected?Microsoft.UI.Text.FontWeights.SemiBold:Microsoft.UI.Text.FontWeights.Normal;
        }
    }
}
