using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;
using Windows.System;

namespace LumiBar;

internal sealed partial class LyricLibraryWindow : Window
{
    private const int MinimumWidth=520,MinimumHeight=520;
    private readonly Grid _root=new(),_shell=new();
    internal DesktopGlassMaterial DesktopGlass { get; } = new();
    private readonly ColumnDefinition _captionInset=new(){Width=new GridLength(0)};
    private readonly Grid _titleHeader=new(){ColumnSpacing=9,MinHeight=42};
    private (RectInt32 Locate,RectInt32 Switch)? _captionControls;
    private readonly Button _clearSearch=new();
    private readonly Button _filterOptions=new();
    private readonly List<(int Mode,Button Button,TextBlock Count)> _quickFilters=[];
    private Button? _cleanupDuplicates;
    private string? _currentRowKey;
    private bool _currentRowPlaying;
    private bool _usesCustomTitleBar;
    private readonly StackPanel _wordPanel=Ui.Stack(3);
    private readonly StackPanel _songEmptyPanel=Ui.Stack(12);
    private readonly Button _clearFilters=new(){Content="清除筛选",HorizontalAlignment=HorizontalAlignment.Center,Visibility=Visibility.Collapsed};
    private readonly TextBlock _readNotice=Ui.StatusText("",12);
    private string _readMessage="";
    private readonly Button _readRetry=new(){Content="重试",MinWidth=54};
    private readonly Grid _readWarning=new(){Visibility=Visibility.Collapsed,ColumnSpacing=8};
    private readonly Button _showDeleted=new(){Content="查看已删除",HorizontalAlignment=HorizontalAlignment.Center,Visibility=Visibility.Collapsed};
    private readonly Button _emptyAction=new(){HorizontalAlignment=HorizontalAlignment.Center};
    private readonly Grid _layout=new(){ColumnSpacing=18};
    private readonly Grid _sidebar=new(){RowSpacing=9};
    private readonly Grid _detail=new();
    private readonly Border _sidebarSurface;
    private Border _readingCard=null!;
    private readonly Button _paneSwitch=new(){Visibility=Visibility.Collapsed};
    private readonly TextBlock _songsEmpty=Ui.Text("",13,.82),_timelineEmpty=Ui.Text("",13,.82);
    private bool _compact,_narrowTitle,_showCompactDetail,_showWordInspector=true;
    private readonly Button _wordInspectorToggle=new(){Content="展开逐字时间",Visibility=Visibility.Collapsed};
    private readonly ListView _wordInspector=new(){Height=64,Visibility=Visibility.Collapsed,
        SelectionMode=ListViewSelectionMode.Single};
    private readonly LibrarySearchBox _search=new(){PlaceholderText="搜索歌名、歌手或专辑"};
    private readonly ComboBox _filter=new(){HorizontalAlignment=HorizontalAlignment.Stretch};
    private readonly ComboBox _sort=new(){HorizontalAlignment=HorizontalAlignment.Stretch};
    private readonly ComboBox _source=new(){HorizontalAlignment=HorizontalAlignment.Stretch};
    private readonly ListView _songs=new(){SelectionMode=ListViewSelectionMode.Single};
    private readonly Dictionary<string,CancellationTokenSource> _songArtworkRequests=new(StringComparer.Ordinal);
    private readonly Dictionary<string,long> _songArtworkRetry=new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _songArtworkLifetime=new();
    private readonly bool _allowArtworkLookup=!Environment.GetCommandLineArgs().Any(arg=>arg.StartsWith("--inspect-",StringComparison.Ordinal));
    private readonly ListView _timeline=new(){SelectionMode=ListViewSelectionMode.Single};
    private readonly TextBlock _now=Ui.Text("",12),_feedback=Ui.Text("",12,.88);
    private readonly Border[] _nowBars=Enumerable.Range(0,3).Select(_=>new Border
    {Width=2,Height=3,CornerRadius=new CornerRadius(1),Background=Ui.AccentBrush(),VerticalAlignment=VerticalAlignment.Bottom}).ToArray();
    private readonly FontIcon _pausedIcon=Ui.Icon("\uE769",11);
    private readonly StackPanel _meter=Ui.Row(2);
    private bool _meterActive,_foreground;
    private readonly StackPanel _detailHeading=Ui.Stack(5),_batchBar=Ui.Stack(5);
    private readonly LibraryActionsPanel _actions=new();
    private readonly Button _follow=new(){Content="跟随播放"};
    private readonly Button _locate=new(){Content="定位当前曲"};
    private readonly HashSet<string> _checked=new(StringComparer.Ordinal);
    private LyricLibraryEntry[] _memory=[],_shown=[];
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<LyricLibraryEntry,LibraryRowInfo> _rowInfo=new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _queryTimer;
    private LyricLibraryEntry[]? _indexedSnapshot;
    private int _indexedSort=-1;
    private LyricLibraryEntry[] _orderedSongs=[];
    private string[] _indexedSources=[];
    private sealed class LibraryRowInfo(LyricLibraryEntry item)
    {
        public readonly string SearchText=$"{item.Title} {item.Artist} {item.Album}";
        public readonly string Source=ShortSource(item.Source);
        public readonly bool Timed=!item.Instrumental&&item.Lines?.Any(line=>double.IsFinite(line.Seconds))==true;
        public readonly bool Translated=!item.Instrumental&&item.HasTranslation;
        // Bits follow Filters. "Adjusted" is computed live because offsets are independent.
        private int _filterMask;
        public int FilterMask=>_filterMask!=0?_filterMask:_filterMask=BuildMask();
        private int BuildMask()
        {
            if(item.Deleted)return 1<<9;
            var bits=1;
            if(item.Locked)bits|=1<<5;
            if(item.Instrumental)return bits|1<<2;
            bits|=item.HasLyrics?1<<7:1<<1;
            if(item.DisplayAsWordTimed)bits|=1<<4;
            else if(Timed)bits|=1<<3;
            if(Translated)bits|=1<<8;
            return bits;
        }
        public SongRow? Row;
        public bool Adjusted;
    }
    private LibraryRowInfo Info(LyricLibraryEntry item)=>_rowInfo.GetValue(item,static entry=>new(entry));
    private LyricLibraryEntry? _entry;
    private TextBox? _editor;
    private TextBlock? _offsetReadout;
    private Button? _earlier,_later,_offsetButton;
    private Button? _chooseLyrics,_editLyrics;
    private Border? _offsetResetIcon;
    private bool _offsetHovered,_compactFollow,_wordInspectorAvailable;
    private TextBlock? _detailTitle,_detailMetadata;
    private LibraryActionsPanel? _detailTags;
    private string[] _tagLabels=[];
    private readonly Grid _toolStrip=new(){ColumnSpacing=8};
    private readonly ContentControl _timeSlot=new();
    private readonly Grid _readingStage=new();
    private Border? _heroGlow;
    private Windows.UI.Color? _lastHeroColor;
    private readonly Border _feedbackStrip=new(){Padding=new Thickness(10,5,10,5),CornerRadius=new CornerRadius(9),Visibility=Visibility.Collapsed};
    private readonly Grid _feedbackHost=new();
    private readonly RectangleGeometry _feedbackClip=new();
    private Storyboard? _feedbackExit;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _feedbackDismissal;
    private enum FeedbackKind { Notice, Warning, Error, Progress }
    private FeedbackKind _feedbackKind;
    private readonly FontIcon _feedbackIcon=Ui.Icon("\uE946",12);
    private readonly Button _feedbackClose;
    private StackPanel? _timingTools;
    private LyricLine[]? _renderedLines;
    private Brush? _activeLineBrush;
    private readonly SolidColorBrush _karaokeInk=new();
    private string? _renderedKey;
    private bool _renderedInstrumental,_renderedDeleted;
    private SongRow[] _songRows=[];
    private string[] _sources=[];
    private string? _pendingKey;
    private bool _pendingRefresh,_refreshing,_opening,_locating,_selecting,_hasLoaded,_closed;
    private ContentControl? _artworkSlot;
    private byte[]? _displayedCover;
    private string? _displayedArtworkKey;
    private Image? _heroCoverImage;
    private bool? _displayedCoverGlow;
    private string? _original;
    private bool _editorTtml,_ignoreSelection,_multiple,_initialized,_busy,_followEnabled=true;
    private int _followed=-1,_refreshRevision;
    private int _filterMode,_sortMode;
    private string? _sourceFilter;
    private CancellationTokenSource? _batch;
    private static readonly string[] Filters=["全部","缺词","纯音乐","逐行","逐字","已锁定","已调整","有歌词","有译文","已删除"];
    private App Owner=>App.Instance;
    private LyricsService Service=>Owner.Lyrics;
    internal bool IsOpen=>!_closed&&AppWindow?.IsVisible==true;
    internal bool IsMinimized=>AppWindow?.Presenter is OverlappedPresenter {State:OverlappedPresenterState.Minimized};
    internal bool BlocksExternalShutdown=>IsDirty||OperationInProgress;
    private bool IsDirty=>EditorHasChanges();

    internal LyricLibraryWindow()
    {
        Title=$"{Brand.Name} · 歌词管理";
        SystemBackdrop=new DesktopAcrylicBackdrop();
        _usesCustomTitleBar=AppWindowTitleBar.IsCustomizationSupported();
        if(_usesCustomTitleBar)ExtendsContentIntoTitleBar=true;
        _root.Padding=new Thickness(18,_usesCustomTitleBar?3:12,18,14);
        _root.RowDefinitions.Add(new(){Height=GridLength.Auto});
        _root.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        _root.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var heading=_titleHeader;
        heading.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        heading.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        heading.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        heading.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        heading.ColumnDefinitions.Add(_captionInset);
        var drag=Ui.Row(9);
        drag.Background=Ui.Brush(Colors.Transparent);
        drag.VerticalAlignment=VerticalAlignment.Stretch;
        var logo=Ui.Icon("\uE8D6",16);
        logo.VerticalAlignment=VerticalAlignment.Center;
        drag.Children.Add(logo);
        var title=Ui.Text("歌词管理",19);title.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        title.TextWrapping=TextWrapping.NoWrap;title.VerticalAlignment=VerticalAlignment.Center;
        drag.Children.Add(title);
        heading.Children.Add(drag);
        var dragSpace=new Grid{Background=Ui.Brush(Colors.Transparent)};
        heading.Background=Ui.Brush(Colors.Transparent);
        Grid.SetColumn(dragSpace,2);heading.Children.Add(dragSpace);
        Grid.SetColumn(_paneSwitch,3);heading.Children.Add(_paneSwitch);
        Grid.SetColumn(_locate,1);heading.Children.Add(_locate);
        ConfigureButton(_paneSwitch);
        ConfigureButton(_locate,"跳到当前播放的歌曲");
        _locate.Padding=new Thickness(9,4,9,4);
        _locate.CornerRadius=new CornerRadius(14);
        _locate.MinWidth=0;
        _locate.MaxWidth=210;
        _locate.Background=Ui.AccentBrush(22);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_locate,"定位当前曲");
        var nowBar=new Grid{ColumnSpacing=7};
        nowBar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        nowBar.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        var playbackIcon=new Grid{Width=12,Height=12,VerticalAlignment=VerticalAlignment.Center};
        foreach(var bar in _nowBars)_meter.Children.Add(bar);
        playbackIcon.Children.Add(_meter);playbackIcon.Children.Add(_pausedIcon);
        nowBar.Children.Add(playbackIcon);
        Grid.SetColumn(_now,1);nowBar.Children.Add(_now);
        _now.TextWrapping=TextWrapping.NoWrap;_now.MaxLines=1;_now.TextTrimming=TextTrimming.CharacterEllipsis;
        _locate.Content=nowBar;
        ConfigureButton(_clearFilters,"清除关键词、歌词状态和来源筛选");
        ConfigureButton(_showDeleted);
        ConfigureButton(_emptyAction);
        _clearFilters.Click+=(_,_)=>ResetFilters();
        _showDeleted.Click+=(_,_)=>{ResetFilters(apply:false);_filterMode=9;ApplyFilter();};
        _emptyAction.Click+=async(_,_)=>await RunAction("打开歌词操作",async()=>
        {
            if(_entry is not {} entry)return;
            if(entry.Deleted)await RestoreDeleted(entry,true);
            else if(entry.Instrumental)await ToggleInstrumental(entry);
            else await Import(entry);
        });
        _paneSwitch.Click+=(_,_)=>ShowCompactPane(!_showCompactDetail);
        _locate.Click+=async(_,_)=>await RunAction("定位当前曲",()=>Locate());
        _root.Children.Add(heading);
        StyleLibraryList(_songs);
        StyleLibraryList(_timeline,showSelectionIndicator:false);
        StyleLibraryList(_wordInspector);
        ConfigureButton(_follow,"保持当前播放的歌词可见");
        _follow.CornerRadius=new CornerRadius(14);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_follow,"跟随播放");

        _layout.ColumnDefinitions.Add(new(){Width=new GridLength(306)});
        _layout.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        _layout.Margin=new Thickness(0,12,0,0);
        Grid.SetRow(_layout,1);_root.Children.Add(_layout);
        _songs.ItemTemplate=SongTemplate();
        _timeline.ItemTemplate=LineTemplate();
        _sidebarSurface=Ui.DataCard(_sidebar,10,15);
        _layout.Children.Add(_sidebarSurface);
        Grid.SetColumn(_detail,1);_layout.Children.Add(_detail);
        var feedbackLayout=new Grid{ColumnSpacing=7};
        feedbackLayout.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        feedbackLayout.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        feedbackLayout.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        feedbackLayout.Children.Add(_feedbackIcon);
        Grid.SetColumn(_feedback,1);feedbackLayout.Children.Add(_feedback);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(_feedback,
            Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        _feedbackClose=new Button{Content=Ui.Icon("\uE711",10),Background=Ui.Brush(Colors.Transparent),
            BorderThickness=new Thickness(0),VerticalAlignment=VerticalAlignment.Center};
        ConfigureButton(_feedbackClose,"关闭提示");
        _feedbackClose.MinHeight=22;_feedbackClose.MinWidth=24;_feedbackClose.Padding=new Thickness(4,1,4,1);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_feedbackClose,"关闭提示");
        _feedbackClose.Click+=(_,_)=>DismissFeedback();
        Grid.SetColumn(_feedbackClose,2);feedbackLayout.Children.Add(_feedbackClose);
        _feedbackStrip.Child=feedbackLayout;
        _feedbackStrip.Margin=new Thickness(0,10,0,0);
        Grid.SetRow(_feedbackHost,2);
        _feedback.MaxLines=2;_feedback.TextTrimming=TextTrimming.CharacterEllipsis;
        _feedbackHost.Children.Add(_feedbackStrip);
        _feedbackHost.Clip=_feedbackClip;
        _feedbackHost.SizeChanged+=(_,args)=>_feedbackClip.Rect=new Windows.Foundation.Rect(0,0,args.NewSize.Width,args.NewSize.Height);
        _root.Children.Add(_feedbackHost);
        BuildSidebar();BuildDetail();
        _root.KeyboardAcceleratorPlacementMode=KeyboardAcceleratorPlacementMode.Hidden;
        var searchKey=new KeyboardAccelerator{Key=VirtualKey.F,Modifiers=VirtualKeyModifiers.Control};
        searchKey.Invoked+=(_,e)=>
        {
            if(OperationInProgress){e.Handled=true;return;}
            ShowCompactPane(false,false);
            _search.Focus(FocusState.Programmatic);_search.SelectAll();e.Handled=true;
        };
        _root.KeyboardAccelerators.Add(searchKey);
        var save=new KeyboardAccelerator{Key=VirtualKey.S,Modifiers=VirtualKeyModifiers.Control,ScopeOwner=_root};
        save.Invoked+=async(_,e)=>
        {
            if(_editor==null||OperationInProgress)return;
            e.Handled=true;
            await RunAction("保存歌词",SaveEditor);
        };
        _root.KeyboardAccelerators.Add(save);
        _root.KeyDown+=async(_,args)=>
        {
            if(args.Key!=VirtualKey.Escape||OperationInProgress)return;
            if(_editor!=null){args.Handled=true;await RunAction("取消编辑",CancelEditor);}
            else if(_multiple){args.Handled=true;await SetMultiple(false);}
        };
        AttachTextEscape(_search,()=>
        {
            if(_search.Text.Length>0)_search.Text="";
            else _songs.Focus(FocusState.Programmatic);
            return Task.CompletedTask;
        });
        _root.SizeChanged+=(_,e)=>ArrangePanes(e.NewSize.Width);
        _root.ActualThemeChanged+=(_,_)=>RefreshVisualTheme();
        DesktopGlass.Attach(_shell);
        _shell.Children.Add(_root);
        Content=_shell;
        if(_usesCustomTitleBar)
        {
            SetTitleBar(heading);
            heading.LayoutUpdated+=(_,_)=>UpdateCaptionControls(drag);
            UpdateCaptionInsets();
        }
        _root.Loaded+=(_,_)=>{ApplyLibraryFont(_root);RefreshVisualTheme();};
        if(AppWindow.Presenter is OverlappedPresenter presenter)
        {
            var hwnd=WinRT.Interop.WindowNative.GetWindowHandle(this);
            void SetMinimum()
            {
                var scale=Math.Max(.75,Native.GetDpiForWindow(hwnd)/96d);
                var area=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary).WorkArea;
                var width=Math.Min(area.Width,(int)Math.Round(MinimumWidth*scale));
                var height=Math.Min(area.Height,(int)Math.Round(MinimumHeight*scale));
                if(presenter.PreferredMinimumWidth!=width)presenter.PreferredMinimumWidth=width;
                if(presenter.PreferredMinimumHeight!=height)presenter.PreferredMinimumHeight=height;
            }
            SetMinimum();
            _root.Loaded+=(_,_)=>{if(_root.XamlRoot is {} xaml)xaml.Changed+=(_,_)=>SetMinimum();};
            AppWindow.Changed+=(_,args)=>
            {
                if(args.DidPositionChange)SetMinimum();
                if(args.DidSizeChange||args.DidPositionChange||args.DidPresenterChange)UpdateCaptionInsets();
            };
        }
        Activated+=(_,e)=>
        {
            _foreground=e.WindowActivationState!=WindowActivationState.Deactivated;
            if(_foreground)
            {
                if(Owner.SettingsWindow.IsOpen)Owner.SettingsWindow.YieldTopmost();
                if(Owner.MusicWindow.IsOpen)Owner.MusicWindow.YieldTopmost();
            }
            UpdatePlayback();
            if(_foreground&&_followEnabled)RevealActiveLine();
        };
        Closed+=(_,_)=>{_closed=true;_refreshRevision++;_pendingRefresh=false;_songArtworkLifetime.Cancel();StopFeedbackDismissal();};
        AppWindow.Closing+=async(_,e)=>
        {
            if(Owner.Exiting)return;
            e.Cancel=true;
            try
            {
                if(!await ConfirmDiscard())return;
                EndEditor();ExitMultiple();ClearFeedback();
                foreach(var request in _songArtworkRequests.Values.ToArray())request.Cancel();
                _queryTimer?.Stop();_rowInfo.Clear();
                foreach(var row in _songRows){row.SetArtwork(null);row.NativeArtwork=null;}
                _artworkSlot?.ClearValue(ContentControl.ContentProperty);
                _heroCoverImage=null;_displayedCover=null;_displayedCoverGlow=null;_displayedArtworkKey=null;
                AppWindow.Hide();
            }
            catch(Exception ex){Fail("关闭歌词管理失败，草稿已保留",ex);}
        };
    }

    internal void ApplyTheme()
    {
        var theme=Owner.Prefs.Theme switch{"Light"=>ElementTheme.Light,"Dark"=>ElementTheme.Dark,_=>ElementTheme.Default};
        _shell.RequestedTheme=_root.RequestedTheme=theme;
        ApplyLibraryFont(_root);
        ApplyLibraryFont(_filter);ApplyLibraryFont(_sort);ApplyLibraryFont(_source);
        RefreshVisualTheme();
    }

    internal void ApplyGlass() => DesktopGlass.Refresh(_root.ActualTheme, Owner.Prefs.GlassOpacity,
        _lastHeroColor ?? AccentTheme.Color(AccentTheme.Current.Middle));

    private void RefreshVisualTheme()
    {
        var dark=_root.ActualTheme==ElementTheme.Dark;
        var highContrast=AccessibilityMode.HighContrast;
        ApplyGlass();
        RefreshTitleBar();
        UpdateCaptionInsets();
        _activeLineBrush=Ui.AccentBrush(highContrast?(byte)0:dark?(byte)27:(byte)19);
        _karaokeInk.Color=AccentTheme.Color(dark?AccentTheme.Current.DarkInk:AccentTheme.Current.LightInk);
        UpdateSongMarkers(Owner.Track,refresh:true);
        if(_followed>=0&&_followed<_timeline.Items.Count&&_timeline.Items[_followed] is LineRow active)
        {
            active.SetActive(_activeLineBrush);
            active.RefreshKaraokeAppearance();
        }
        if(_heroGlow!=null)_heroGlow.Background=Glow(_lastHeroColor??AccentTheme.Color(AccentTheme.Current.Middle),dark?(byte)34:(byte)22);
        if(_detailTags!=null&&_entry is {} current)
        {
            _tagLabels=[];
            UpdateDetailMetadata(current);
        }
        UpdateFeedbackStrip();
    }

    private static LinearGradientBrush Glow(Windows.UI.Color color,byte opacity) =>
        DesktopGlassMaterial.Gradient(color, opacity);

    private void RefreshTitleBar()
    {
        if(!AppWindowTitleBar.IsCustomizationSupported()||AppWindow is not {} window)return;
        var dark=_root.ActualTheme==ElementTheme.Dark;
        var bar=window.TitleBar;
        var clear=_usesCustomTitleBar?Colors.Transparent:dark?ColorHelper.FromArgb(255,31,34,48):ColorHelper.FromArgb(255,245,246,250);
        bar.BackgroundColor=bar.ButtonBackgroundColor=bar.InactiveBackgroundColor=bar.ButtonInactiveBackgroundColor=clear;
        bar.ForegroundColor=bar.ButtonForegroundColor=dark?Colors.White:Colors.Black;
    }

    private void UpdateCaptionInsets()
    {
        if(!_usesCustomTitleBar||AppWindow is not {} window)return;
        var scale=_root.XamlRoot?.RasterizationScale??1;
        _captionInset.Width=new GridLength(Math.Max(0,window.TitleBar.RightInset/scale-_root.Padding.Right));
        _titleHeader.MinHeight=Math.Max(42,window.TitleBar.Height/scale);
    }

    private void UpdateCaptionControls(FrameworkElement fallback)
    {
        if(!_usesCustomTitleBar||_titleHeader.XamlRoot is not {} root)return;
        var scale=root.RasterizationScale;
        RectInt32 Bounds(FrameworkElement element)
        {
            if(element.Visibility!=Visibility.Visible||element.ActualWidth<=0)return default;
            var origin=element.TransformToVisual(_shell).TransformPoint(new(0,0));
            var x=(int)Math.Floor(origin.X*scale);
            var y=(int)Math.Floor(origin.Y*scale);
            return new RectInt32(x,y,(int)Math.Ceiling((origin.X+element.ActualWidth)*scale)-x,
                (int)Math.Ceiling((origin.Y+element.ActualHeight)*scale)-y);
        }

        var controls=(Locate:Bounds(_locate),Switch:Bounds(_paneSwitch));
        if(_captionControls is {} previous&&previous.Equals(controls))return;
        try
        {
            InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(
                NonClientRegionKind.Passthrough,new[]{controls.Locate,controls.Switch}.Where(rect=>rect.Width>0).ToArray());
            _captionControls=controls;
        }
        catch(System.Runtime.InteropServices.COMException)
        {
            // Keep the title itself draggable if pass-through regions are unavailable.
            SetTitleBar(fallback);
            _captionControls=controls;
        }
    }

    private void StopFeedbackDismissal()
    {
        _feedbackDismissal?.Stop();
        _feedbackDismissal=null;
        var previous=_feedbackExit;
        _feedbackExit=null;
        previous?.Stop();
    }

    private void ShowFeedback(string message,FeedbackKind kind=FeedbackKind.Notice)
    {
        if(message.Length!=0&&!IsOpen)return;
        StopFeedbackDismissal();
        _feedbackKind=kind;
        _feedback.Text=message;
        UpdateFeedbackStrip();
        if(message.Length==0||kind==FeedbackKind.Progress)return;
        var timer=DispatcherQueue.CreateTimer();
        timer.Interval=TimeSpan.FromSeconds(kind switch{FeedbackKind.Warning=>6,FeedbackKind.Error=>9,_=>3});
        timer.IsRepeating=false;
        timer.Tick+=(sender,_)=>
        {
            if(!ReferenceEquals(_feedbackDismissal,sender))return;
            _feedbackDismissal=null;
            DismissFeedback();
        };
        _feedbackDismissal=timer;
        timer.Start();
    }

    private void ClearFeedback()=>ShowFeedback("");

    private void DismissFeedback()
    {
        if(_feedback.Text.Length==0||_feedbackExit!=null)return;
        StopFeedbackDismissal();
        if(!Ui.MotionEnabled||!IsOpen||_feedbackHost.ActualHeight<=0)
        {
            ClearFeedback();
            return;
        }
        var exit=new Storyboard();
        var duration=new Duration(TimeSpan.FromMilliseconds(180));
        var easing=new QuadraticEase{EasingMode=EasingMode.EaseInOut};
        var height=new DoubleAnimation{From=_feedbackHost.ActualHeight,To=0,Duration=duration,
            EasingFunction=easing,EnableDependentAnimation=true};
        var opacity=new DoubleAnimation{From=1,To=0,Duration=duration,EasingFunction=easing};
        Storyboard.SetTarget(height,_feedbackHost);
        Storyboard.SetTargetProperty(height,"Height");
        Storyboard.SetTarget(opacity,_feedbackHost);
        Storyboard.SetTargetProperty(opacity,"Opacity");
        exit.Children.Add(height);
        exit.Children.Add(opacity);
        exit.Completed+=(_,_)=>
        {
            if(ReferenceEquals(_feedbackExit,exit))ClearFeedback();
        };
        _feedbackExit=exit;
        exit.Begin();
    }

    private void UpdateFeedbackStrip()
    {
        var message=_feedback.Text;
        _feedbackStrip.Visibility=message.Length==0?Visibility.Collapsed:Visibility.Visible;
        _feedbackClose.Visibility=_feedbackKind==FeedbackKind.Progress?Visibility.Collapsed:Visibility.Visible;
        ToolTipService.SetToolTip(_feedback,message);
        if(message.Length==0)return;
        var error=_feedbackKind==FeedbackKind.Error;
        var warning=_feedbackKind==FeedbackKind.Warning;
        _feedbackIcon.Glyph=error?"\uEA39":warning?"\uE7BA":"\uE946";
        if(AccessibilityMode.HighContrast)
        {
            _feedbackStrip.Background=null;
            return;
        }
        var color=error?ColorHelper.FromArgb(255,215,91,109):warning?
            ColorHelper.FromArgb(255,199,145,64):AccentTheme.Color(AccentTheme.Current.Middle);
        _feedbackStrip.Background=Ui.Brush(ColorHelper.FromArgb(18,color.R,color.G,color.B));
    }

    private void AttachTextEscape(TextBox input,Func<Task> handle)=>
        AttachTextShortcut(input,VirtualKey.Escape,"退出输入",handle);

    private void AttachTextShortcut(TextBox input,VirtualKey shortcut,string label,Func<Task> handle)
    {
        var revision=0;
        var composing=false;
        input.TextCompositionStarted+=(_,_)=>{revision++;composing=true;};
        input.TextCompositionEnded+=(_,_)=>
        {
            var completed=revision;
            input.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                ()=>{if(completed==revision)composing=false;});
        };
        input.KeyDown+=async(_,e)=>
        {
            if(e.Handled||e.Key!=shortcut||composing)return;
            e.Handled=true;
            await RunAction(label,handle);
        };
    }

    internal async Task Show(Window anchor,bool locate,bool chooseSource=false)
    {
        if(_opening||_locating||_selecting||OperationInProgress){ShowAndActivate();return;}
        _opening=true;
        try
        {
            ApplyTheme();
            if(!_initialized)
            {
                _initialized=true;
                var area=DisplayArea.GetFromWindowId(anchor.AppWindow.Id,DisplayAreaFallback.Primary).WorkArea;
                var scale=Math.Max(.75,Native.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(anchor))/96d);
                var width=Math.Min(area.Width,(int)Math.Round(880*scale));
                var height=Math.Min(area.Height,(int)Math.Round(670*scale));
                AppWindow.MoveAndResize(new RectInt32(area.X+(area.Width-width)/2,area.Y+(area.Height-height)/2,width,height));
            }
            var opening=!IsOpen;
            ShowAndActivate();
            if(!_hasLoaded||!locate&&!chooseSource)await RefreshEntries();
            if(locate||chooseSource)await Locate(chooseSource);
            if(opening&&_editor==null)
            {
                if(_compact&&_showCompactDetail)_paneSwitch.Focus(FocusState.Programmatic);
                else _songs.Focus(FocusState.Programmatic);
            }
            UpdatePlayback();
        }
        finally{_opening=false;FlushPendingRefresh();}
    }

    private void ShowAndActivate()
    {
        if(Owner.SettingsWindow.IsOpen)Owner.SettingsWindow.YieldTopmost();
        if(Owner.MusicWindow.IsOpen)Owner.MusicWindow.YieldTopmost();
        AppWindow.Show();
        if(AppWindow.Presenter is OverlappedPresenter {State:OverlappedPresenterState.Minimized} presenter)
            presenter.Restore();
        Activate();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,LoadVisibleSongArtwork);
    }

    private void ArrangePanes(double width)
    {
        var compact=width<710;
        if(compact!=_compact)_root.Padding=compact?new Thickness(12,_usesCustomTitleBar?3:10,12,12):new Thickness(18,_usesCustomTitleBar?3:12,18,14);
        _narrowTitle=width<620;
        _locate.MaxWidth=_narrowTitle?Math.Clamp(width-438,76,112):compact?Math.Clamp(width-370,90,136):210;
        _titleHeader.ColumnDefinitions[2].MinWidth=_narrowTitle?40:0;
        _compact=compact;
        _layout.ColumnSpacing=_compact?0:18;
        _layout.ColumnDefinitions[0].Width=_compact?new GridLength(1,GridUnitType.Star):new GridLength(Math.Clamp(width*.34,248,314));
        _layout.ColumnDefinitions[1].Width=_compact?new GridLength(0):new GridLength(1,GridUnitType.Star);
        Grid.SetColumn(_detail,_compact?0:1);
        UpdatePaneVisibility();
        UpdateCaptionInsets();
        UpdateNowPlayingLabel(Owner.Track);
    }

    private void UpdatePaneVisibility()
    {
        var details=_showCompactDetail&&!_multiple&&_entry!=null;
        _sidebarSurface.Visibility=!_compact||!details?Visibility.Visible:Visibility.Collapsed;
        _detail.Visibility=!_compact||details?Visibility.Visible:Visibility.Collapsed;
        _paneSwitch.Visibility=_compact&&!_multiple&&_entry!=null?Visibility.Visible:Visibility.Collapsed;
        _paneSwitch.Content=details?"歌曲列表":"歌词详情";
    }

    private void ShowCompactPane(bool detail,bool focus=true)
    {
        _showCompactDetail=detail;
        UpdatePaneVisibility();
        if(!_compact||!focus)return;
        if(detail)
        {
            if(_editor!=null)RestoreEditorFocus();
            else _paneSwitch.Focus(FocusState.Programmatic);
        }
        else _songs.Focus(FocusState.Programmatic);
    }

    private void BuildSidebar()
    {
        for(var i=0;i<5;i++)_sidebar.RowDefinitions.Add(new(){Height=i==2?new GridLength(1,GridUnitType.Star):GridLength.Auto});
        var searchIdle=Ui.AccentBrush(13);
        var searchFocused=Ui.AccentBrush(42);
        var searchHost=new Grid{MinHeight=36,CornerRadius=new CornerRadius(10),Background=searchIdle};
        var search=new Grid{ColumnSpacing=4,Padding=new Thickness(8,0,3,0)};
        searchHost.Children.Add(search);
        search.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        search.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        search.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var searchIcon=Ui.Icon("\uE721",13);searchIcon.Opacity=.72;searchIcon.VerticalAlignment=VerticalAlignment.Center;
        search.Children.Add(searchIcon);
        _search.Background=Ui.Brush(Colors.Transparent);
        _search.BorderThickness=new Thickness(0);
        _search.Padding=new Thickness(5,8,3,8);
        _search.VerticalContentAlignment=VerticalAlignment.Center;
        _search.MinHeight=36;
        var focusOutline=new Border{CornerRadius=searchHost.CornerRadius,BorderThickness=new Thickness(1),
            BorderBrush=Ui.AccentBrush(120),Visibility=Visibility.Collapsed,IsHitTestVisible=false};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_search,"搜索歌曲");
        Grid.SetColumn(_search,1);search.Children.Add(_search);
        ConfigureButton(_clearSearch,"清除搜索");
        _clearSearch.Content=Ui.Icon("\uE711",11);
        _clearSearch.Padding=new Thickness(5);
        _clearSearch.MinHeight=30;
        _clearSearch.VerticalAlignment=VerticalAlignment.Center;
        _clearSearch.Visibility=Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_clearSearch,"清除搜索");
        _clearSearch.Click+=(_,_)=>{_search.Text="";_search.Focus(FocusState.Programmatic);};
        Grid.SetColumn(_clearSearch,2);search.Children.Add(_clearSearch);
        searchHost.Children.Add(focusOutline);
        void UpdateSearchClear()
        {
            var focused=_search.FocusState!=FocusState.Unfocused;
            _clearSearch.Visibility=_search.Text.Length>0&&!focused?Visibility.Visible:Visibility.Collapsed;
            var cue=focused&&!AccessibilityMode.HighContrast;
            searchHost.Background=cue?searchFocused:searchIdle;
            focusOutline.Visibility=cue?Visibility.Visible:Visibility.Collapsed;
        }
        _search.GotFocus+=(_,_)=>UpdateSearchClear();
        _search.LostFocus+=(_,_)=>UpdateSearchClear();
        _search.TextChanged+=(_,_)=>
        {
            UpdateSearchClear();
            if(_ignoreSelection||OperationInProgress)return;
            if(_memory.Length<200||_search.Text.Length==0){ApplyFilter();return;}
            if(_queryTimer==null)
            {
                _queryTimer=DispatcherQueue.CreateTimer();
                _queryTimer.Interval=TimeSpan.FromMilliseconds(65);
                _queryTimer.IsRepeating=false;
                _queryTimer.Tick+=(_,_)=>{if(!_closed&&!OperationInProgress&&!_ignoreSelection)ApplyFilter();};
            }
            _queryTimer.Stop();_queryTimer.Start();
        };
        _sidebar.Children.Add(searchHost);

        foreach(var label in Filters)_filter.Items.Add(label);_filter.SelectedIndex=0;
        foreach(var item in new[]{"最近更新","歌名","歌手","专辑"})_sort.Items.Add(item);_sort.SelectedIndex=0;
        _source.ItemsSource=new[]{"所有来源"};_source.SelectedIndex=0;
        _filter.SelectionChanged+=(_,_)=>{if(!_ignoreSelection&&_filter.SelectedIndex>=0){_filterMode=_filter.SelectedIndex;ApplyFilter();}};
        _sort.SelectionChanged+=(_,_)=>{if(!_ignoreSelection&&_sort.SelectedIndex>=0){_sortMode=_sort.SelectedIndex;ApplyFilter();}};
        _source.SelectionChanged+=(_,_)=>{if(!_ignoreSelection){_sourceFilter=_source.SelectedIndex>0&&_source.SelectedIndex<=_sources.Length?_sources[_source.SelectedIndex-1]:null;ApplyFilter();}};
        _filter.Header="歌词状态";_sort.Header="排序方式";_source.Header="歌词来源";
        var filters=Ui.Stack(9);
        filters.Width=218;
        filters.Children.Add(_filter);filters.Children.Add(_source);filters.Children.Add(_sort);
        var reset=ButtonFor("恢复全部",()=>{ResetFilters();return Task.CompletedTask;});
        filters.Children.Add(reset);
        _filterOptions.Content=Ui.Icon("\uE71C",14);
        ConfigureButton(_filterOptions,"按歌词状态、来源筛选，或更改排序");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_filterOptions,"筛选与排序");
        _filterOptions.Width=34;
        _filterOptions.Padding=new Thickness(0);
        _filterOptions.VerticalAlignment=VerticalAlignment.Top;
        var filterPopup=new Flyout{Content=filters};
        _cleanupDuplicates=ButtonFor("清理无词重复项",async()=>
        {
            filterPopup.Hide();
            await CleanStaleDuplicates();
        },"检查空白重复记录，可以从已删除中恢复","\uE74D");
        _cleanupDuplicates.Visibility=Visibility.Collapsed;
        _cleanupDuplicates.Background=Ui.Brush(Colors.Transparent);
        _cleanupDuplicates.BorderThickness=new Thickness(0);
        _cleanupDuplicates.HorizontalAlignment=HorizontalAlignment.Left;
        filters.Children.Add(_cleanupDuplicates);
        var cleanupPreviewRevision=0;
        filterPopup.Opening+=(_,_)=>ApplyLibraryFont(filters);
        filterPopup.Opened+=async(_,_)=>
        {
            var revision=++cleanupPreviewRevision;
            var cleanup=_cleanupDuplicates;
            if(_multiple||_editor!=null||cleanup==null)return;
            try
            {
                var offsets=SavedLyricOffsetKeys();
                var active=Owner.Track?.Key;
                var candidates=await Task.Run(()=>Service.StalePlaceholderSnapshot(offsets,active));
                if(revision==cleanupPreviewRevision&&IsOpen&&!_multiple&&_editor==null&&candidates.Length>0)
                    cleanup.Visibility=Visibility.Visible;
            }
            catch(Exception ex){App.Log("lyric library cleanup preview",ex);}
        };
        filterPopup.Closed+=(_,_)=>
        {
            cleanupPreviewRevision++;
            _cleanupDuplicates.Visibility=Visibility.Collapsed;
        };
        _filterOptions.Flyout=filterPopup;
        var summary=new Grid{ColumnSpacing=8};
        summary.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        summary.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var shortcuts=new LibraryActionsPanel{Gap=4};
        foreach(var mode in new[]{0,4,3,1})
        {
            var button=new Button();
            ConfigureButton(button);
            button.Padding=new Thickness(4,3,4,3);
            var label=Ui.Row(3);
            var count=Ui.Tabular(Ui.Text("",11,.82));
            label.Children.Add(Ui.Text(Filters[mode],11));label.Children.Add(count);
            button.Content=label;
            button.Click+=(_,_)=>{_filterMode=mode;ApplyFilter();};
            _quickFilters.Add((mode,button,count));
            shortcuts.Children.Add(button);
        }
        summary.Children.Add(shortcuts);
        Grid.SetColumn(_filterOptions,1);summary.Children.Add(_filterOptions);
        Grid.SetRow(summary,1);_sidebar.Children.Add(summary);
        Grid.SetRow(_songs,2);_sidebar.Children.Add(_songs);
        _songsEmpty.TextAlignment=TextAlignment.Center;
        _songsEmpty.Margin=new Thickness(10,0,10,0);
        _songsEmpty.IsHitTestVisible=false;
        _songEmptyPanel.Visibility=Visibility.Collapsed;
        _songEmptyPanel.VerticalAlignment=VerticalAlignment.Center;
        _songEmptyPanel.Children.Add(EmptyGlyph("\uE721"));
        _songEmptyPanel.Children.Add(_songsEmpty);_songEmptyPanel.Children.Add(_clearFilters);_songEmptyPanel.Children.Add(_showDeleted);
        Grid.SetRow(_songEmptyPanel,2);_sidebar.Children.Add(_songEmptyPanel);
        _songs.SelectionChanged+=SongSelectionChanged;
        _songs.ContainerContentChanging+=(list,args)=>
        {
            if(args.InRecycleQueue)
            {
                if(args.Item is SongRow previous&&_songArtworkRequests.TryGetValue(previous.Key,out var request))request.Cancel();
                return;
            }
            if(args.Phase!=0||args.ItemContainer is not ListViewItem container)return;
            container.ContextFlyout??=SongInfoMenu(()=> (container.Content as SongRow)?.Key,includeLibraryActions:true);
            if(args.Item is SongRow row)_=LoadSongArtwork(row);
        };
        _songs.IsItemClickEnabled=true;
        _songs.ItemClick+=(_,e)=>
        {
            if(!_multiple&&!OperationInProgress&&!_selecting&&e.ClickedItem is SongRow row&&row.Key==_entry?.Key)
                ShowCompactPane(true);
        };
        var deleteKey=new KeyboardAccelerator{Key=VirtualKey.Delete,ScopeOwner=_songs};
        _songs.KeyboardAcceleratorPlacementMode=KeyboardAcceleratorPlacementMode.Hidden;
        deleteKey.Invoked+=async(_,args)=>
        {
            args.Handled=true;
            if(!OperationInProgress)await RunAction("删除歌词记录",()=>Delete(_multiple?CheckedEntries():_entry is {Deleted:false} item?[item]:[]));
        };
        _songs.KeyboardAccelerators.Add(deleteKey);
        _readWarning.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        _readWarning.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        _readWarning.Children.Add(_readNotice);Grid.SetColumn(_readRetry,1);_readWarning.Children.Add(_readRetry);
        ConfigureButton(_readRetry,"重新读取歌词库");
        _readRetry.Click+=async(_,_)=>{if(_editor==null&&!BlocksRefresh&&!_refreshing)await RefreshEntries(retry:true);};
        Grid.SetRow(_readWarning,3);_sidebar.Children.Add(_readWarning);
        Grid.SetRow(_batchBar,4);_sidebar.Children.Add(_batchBar);
        BuildBatchBar();
    }

    private void BuildDetail()
    {
        _detail.RowDefinitions.Add(new(){Height=GridLength.Auto});
        _detail.RowDefinitions.Add(new(){Height=GridLength.Auto});
        _detail.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        _detail.Children.Add(_detailHeading);
        _toolStrip.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        _toolStrip.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        _toolStrip.Children.Add(_actions);
        _follow.HorizontalAlignment=HorizontalAlignment.Right;
        _follow.VerticalAlignment=VerticalAlignment.Top;
        Grid.SetColumn(_follow,1);_toolStrip.Children.Add(_follow);
        _toolStrip.SizeChanged+=(_,args)=>ArrangeFollowButton(args.NewSize.Width);
        _toolStrip.Margin=new Thickness(0,10,0,0);
        Grid.SetRow(_toolStrip,1);_detail.Children.Add(_toolStrip);
        _readingStage.Children.Add(_timeline);
        var readingContent=new Grid();
        readingContent.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        readingContent.RowDefinitions.Add(new(){Height=GridLength.Auto});
        readingContent.Children.Add(_readingStage);
        _readingCard=Ui.DataCard(readingContent,9,15);
        Grid.SetRow(_readingCard,2);_detail.Children.Add(_readingCard);
        _timelineEmpty.TextAlignment=TextAlignment.Center;
        _timelineEmpty.Margin=new Thickness(24,0,24,0);
        _timelineEmpty.IsHitTestVisible=false;
        var empty=Ui.Stack(12);
        empty.VerticalAlignment=VerticalAlignment.Center;
        empty.Visibility=Visibility.Collapsed;
        empty.Children.Add(EmptyGlyph("\uE8A9"));
        empty.Children.Add(_timelineEmpty);empty.Children.Add(_emptyAction);
        _timelineEmpty.RegisterPropertyChangedCallback(UIElement.VisibilityProperty,(_,_)=>empty.Visibility=_timelineEmpty.Visibility);
        _readingStage.Children.Add(empty);
        _wordInspector.ItemTemplate=WordTimeTemplate();
        _wordInspector.ItemsPanel=HorizontalWordTimePanel();
        ScrollViewer.SetHorizontalScrollMode(_wordInspector,ScrollMode.Enabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(_wordInspector,ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollMode(_wordInspector,ScrollMode.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_wordInspector,ScrollBarVisibility.Disabled);
        _wordPanel.Visibility=Visibility.Collapsed;
        var wordContent=Ui.Stack(4);
        var wordHeader=new Grid{ColumnSpacing=8};
        wordHeader.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        wordHeader.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var wordTitle=Ui.Text("逐字时间",12,.82);wordTitle.VerticalAlignment=VerticalAlignment.Center;
        wordHeader.Children.Add(wordTitle);
        ConfigureToolbarIcon(_wordInspectorToggle,"\uE70E","收起逐字时间");
        _wordInspectorToggle.Width=28;_wordInspectorToggle.Height=26;_wordInspectorToggle.MinHeight=26;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_wordInspectorToggle,"收起逐字时间");
        Grid.SetColumn(_wordInspectorToggle,1);wordHeader.Children.Add(_wordInspectorToggle);
        wordContent.Children.Add(wordHeader);
        wordContent.Children.Add(_wordInspector);
        _wordPanel.Children.Add(Ui.DataCard(wordContent,8,13));
        AttachWordWheel(_wordInspector);
        _wordPanel.Margin=new Thickness(0,8,0,0);
        Grid.SetRow(_wordPanel,1);readingContent.Children.Add(_wordPanel);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_wordInspector,"逐字时间刻度");
        _wordInspectorToggle.Click+=(_,_)=>{_showWordInspector=!_showWordInspector;UpdateWordInspector();};
        _timeline.SelectionChanged+=(_,_)=>{_showWordInspector=true;UpdateWordInspector();};
        _timeline.IsItemClickEnabled=true;
        _timeline.ItemClick+=(_,_)=>UpdateWordInspector();
        _timeline.ContextRequested+=(_,args)=>
        {
            var hasPointer=args.TryGetPosition(_timeline,out var point);
            var target=TimelineTarget(args.OriginalSource as DependencyObject);
            if(target<0&&!hasPointer)target=_timeline.SelectedIndex;
            if(target<0||_entry is not {HasLyrics:true,Deleted:false}||_editor!=null)return;
            args.Handled=true;
            var menu=LyricContextMenu(target);
            if(hasPointer)
                menu.ShowAt(_timeline,new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions{Position=point});
            else menu.ShowAt(_timeline);
        };
        _wordInspector.DoubleTapped+=async(_,_)=>await RunAction("跳到选中词",JumpToWord);
        var jumpWord=new KeyboardAccelerator{Key=VirtualKey.Enter,ScopeOwner=_wordInspector};
        _wordInspector.KeyboardAcceleratorPlacementMode=KeyboardAcceleratorPlacementMode.Hidden;
        jumpWord.Invoked+=async(_,e)=>{e.Handled=true;await RunAction("跳到选中词",JumpToWord);};
        _wordInspector.KeyboardAccelerators.Add(jumpWord);
        UpdateFollowButton();
        _follow.Click+=(_,_)=>{_followEnabled=!_followEnabled;UpdateFollowButton();UpdatePlayback();if(_followEnabled)RevealActiveLine();};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(_timeline,"播放这首歌时，双击同步歌词可跳到对应时间。");
        _timeline.DoubleTapped+=async(_,args)=>
        {
            var index=TimelineTarget(args.OriginalSource as DependencyObject);
            if(index<0)return;
            args.Handled=true;
            await RunAction("跳到这句",()=>JumpToLine(index));
        };
        var jumpLine=new KeyboardAccelerator{Key=VirtualKey.Enter,ScopeOwner=_timeline};
        _timeline.KeyboardAcceleratorPlacementMode=KeyboardAcceleratorPlacementMode.Hidden;
        jumpLine.Invoked+=async(_,e)=>{e.Handled=true;await RunAction("跳到这句",()=>JumpToLine());};
        _timeline.KeyboardAccelerators.Add(jumpLine);
    }

    private void ArrangeFollowButton(double width)
    {
        var compact=width<480;
        if(compact!=_compactFollow)
        {
            _compactFollow=compact;
            _follow.Width=compact?34:double.NaN;
            _follow.Padding=compact?new Thickness(0):new Thickness(9,5,9,5);
            UpdateFollowButton();
        }
        Fit(_chooseLyrics,"切换歌词","\uE8A9");
        Fit(_editLyrics,"编辑","\uE70F");

        void Fit(Button? button,string label,string glyph)
        {
            if(button==null)return;
            var iconOnly=width<430;
            if(Equals(button.Tag,iconOnly))return;
            button.Tag=iconOnly;
            button.Content=iconOnly?Ui.Icon(glyph,14):ButtonLabel(label,glyph);
            button.Width=iconOnly?34:double.NaN;
            button.Padding=iconOnly?new Thickness(0):new Thickness(7,5,7,5);
        }
    }

    private void UpdateFollowButton()
    {
        var statusIcon=_followEnabled?"\uE73A":"\uE739";
        _follow.Content=_compactFollow?Ui.Icon(statusIcon,14):ButtonLabel("跟随播放",statusIcon);
        var description=_followEnabled?"当前已开启。点击后可自由浏览歌词。":"当前已关闭。点击后滚动到正在播放的歌词。";
        ToolTipService.SetToolTip(_follow,description);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(_follow,description);
        if(AccessibilityMode.HighContrast)return;
        _follow.Background=_followEnabled?Ui.AccentBrush(27):Ui.Brush(Colors.Transparent);
        _follow.Resources["ButtonBackgroundPointerOver"]=Ui.AccentBrush(_followEnabled?(byte)40:(byte)24);
        _follow.Resources["ButtonBackgroundPressed"]=Ui.AccentBrush(_followEnabled?(byte)52:(byte)38);
    }

    private void UpdateOffsetResetVisual()
    {
        if(_offsetButton is not {} button||_offsetReadout is not {} readout||_offsetResetIcon is not {} reset)return;
        var reveal=button.IsTabStop&&(_offsetHovered||button.FocusState==FocusState.Keyboard);
        var state=reveal?Visibility.Visible:Visibility.Collapsed;
        if(reset.Visibility==state)return;
        reset.Visibility=state;
        readout.Visibility=reveal?Visibility.Collapsed:Visibility.Visible;
    }

    private bool BlocksRefresh=>OperationInProgress||IsDirty||_locating||_selecting;

    private void SyncReadWarning()
    {
        _readRetry.IsEnabled=!_refreshing&&_editor==null&&!OperationInProgress&&!_locating&&!_selecting;
        if(_readWarning.Visibility!=Visibility.Visible)return;
        _readNotice.Text=_editor==null?_readMessage:_readMessage+"，结束编辑后可重试";
    }

    private async Task RefreshEntries(string? selectKey=null,bool force=false,bool keepSelection=false,bool retry=false)
    {
        if(_closed||Owner.Exiting)return;
        if(!force&&(BlocksRefresh||_refreshing&&selectKey==null))
        {
            _pendingKey=selectKey??_pendingKey;
            _pendingRefresh=true;
            return;
        }
        if(selectKey!=null)_pendingKey=null;
        var revision=++_refreshRevision;
        _refreshing=true;
        try
        {
            _readRetry.IsEnabled=false;
            if(retry)_readNotice.Text="正在重新读取歌词库…";
            var load=Task.Run(()=>Service.Library.ReadSnapshot(includeDeleted:true,retry:retry));
            if(!_hasLoaded&&await Task.WhenAny(load,Task.Delay(220))!=load&&revision==_refreshRevision&&IsOpen)
            {
                _clearFilters.Visibility=_showDeleted.Visibility=Visibility.Collapsed;
                _songsEmpty.Text="正在读取歌词库…";
                _songEmptyPanel.Visibility=Visibility.Visible;
            }
            var (entries,complete)=await load;
            if(revision!=_refreshRevision)return;
            if(!force&&BlocksRefresh)
            {
                _pendingKey=selectKey??_pendingKey;
                _pendingRefresh=true;
                return;
            }
            _hasLoaded=true;
            var previous=_entry;
            var key=selectKey??previous?.Key;
            var protectedKeys=Owner.Prefs.LyricsOffsets.Where(pair=>pair.Value!=0).Select(pair=>pair.Key).ToHashSet(StringComparer.Ordinal);
            if((keepSelection?key:selectKey) is {} protectedKey)protectedKeys.Add(protectedKey);
            entries=LyricLibraryDisplay.WithoutStalePlaceholders(entries,protectedKeys);
            _memory=entries;
            _readWarning.Visibility=complete?Visibility.Collapsed:Visibility.Visible;
            if(complete)
            {
                var artworkKeys=entries.Where(item=>!item.Deleted).Select(LibraryArtworkCache.Key).ToHashSet(StringComparer.Ordinal);
                _=Task.Run(()=>Service.Artwork.Prune(artworkKeys));
            }
            else _readMessage=entries.Length==0?"暂时无法读取歌词库":"部分记录无法读取，已保留可用歌曲";
            var selected=entries.FirstOrDefault(entry=>entry.Key==key);
            _entry=selected;
            if(!keepSelection&&(_entry==null||(_filterMode!=9&&_entry.Deleted&&previous?.Deleted!=true)))
                _entry=entries.Where(entry=>!entry.Deleted).OrderByDescending(entry=>entry.Updated).FirstOrDefault();
            if(previous?.Key!=_entry?.Key&&_feedbackKind!=FeedbackKind.Progress)ClearFeedback();
            ApplyFilter();
            if(_editor!=null&&!IsDirty)
            {
                if(_entry is {Deleted:false} active&&active.Key==_editorEntry?.Key)RefreshCleanEditor(active);
                else EndEditor();
            }
            if(_editor==null)RefreshDetail();
        }
        catch(Exception ex)
        {
            if(revision==_refreshRevision&&IsOpen)
            {
                _readMessage="暂时无法读取歌词库";
                _readWarning.Visibility=Visibility.Visible;
                if(!_hasLoaded)_songEmptyPanel.Visibility=Visibility.Collapsed;
                App.Log("lyrics library read",ex);
            }
        }
        finally
        {
            if(revision==_refreshRevision)
            {
                _refreshing=false;
                SyncReadWarning();
                FlushPendingRefresh();
            }
        }
    }

    private void FlushPendingRefresh()
    {
        if(!_pendingRefresh||!IsOpen||BlocksRefresh||_refreshing)return;
        var key=_pendingKey;
        _pendingKey=null;_pendingRefresh=false;
        _=RefreshEntries(key);
    }

    private void RefreshAfterConflict(string action)
    {
        ShowFeedback($"{action}时歌词有新版本，已请求刷新。请核对后重试。",FeedbackKind.Warning);
        LibraryChanged();
    }

    private void SetInteractionEnabled()
    {
        var enabled=!OperationInProgress&&!_locating&&!_selecting;
        _songs.IsEnabled=_search.IsEnabled=_filter.IsEnabled=_sort.IsEnabled=_source.IsEnabled=enabled;
        _paneSwitch.IsEnabled=_clearFilters.IsEnabled=_clearSearch.IsEnabled=_filterOptions.IsEnabled=_showDeleted.IsEnabled=enabled;
        foreach(var (_,button,_) in _quickFilters)button.IsEnabled=enabled;
        if(_cleanupDuplicates!=null)_cleanupDuplicates.IsEnabled=enabled&&_editor==null&&!_multiple;
        _locate.IsEnabled=enabled&&Owner.Track!=null;
        _timeline.IsEnabled=_wordInspector.IsEnabled=enabled;
        _emptyAction.IsEnabled=enabled;
        SyncReadWarning();
        foreach(var button in _actions.Children.OfType<Button>())button.IsEnabled=enabled;
        _wordInspectorToggle.IsEnabled=enabled&&_wordInspectorAvailable;
        if(_later!=null)_later.IsEnabled=enabled&&Owner.Track?.Key==_entry?.Key;
        if(_earlier!=null)_earlier.IsEnabled=enabled&&Owner.Track?.Key==_entry?.Key;
        if(_offsetButton!=null)_offsetButton.IsEnabled=enabled;
        foreach(var button in _batchBar.Children.OfType<Button>().Concat(
            _batchBar.Children.OfType<Panel>().SelectMany(panel=>panel.Children.OfType<Button>())))
            if(button!=_cancelBatch)button.IsEnabled=enabled;
    }

    private HashSet<string> SavedLyricOffsetKeys()=>Owner.Prefs.LyricsOffsets.Where(pair=>pair.Value!=0)
        .Select(pair=>pair.Key).ToHashSet(StringComparer.Ordinal);

    private async Task CleanStaleDuplicates()
    {
        if(OperationInProgress||_editor!=null||_multiple)
        {
            ShowFeedback("请先结束编辑或多选，再清理重复项。");
            return;
        }
        SetBusy(true);
        try
        {
            var protectedKeys=SavedLyricOffsetKeys();
            var active=Owner.Track?.Key;
            var snapshot=await Task.Run(()=>Service.StalePlaceholderSnapshot(protectedKeys,active));
            if(snapshot.Length==0)
            {
                ShowFeedback("没有可清理的无词重复项。");
                return;
            }
            var info=Ui.Text($"找到 {snapshot.Length} 条已确认的无词重复记录。清理后可在「已删除」中恢复。",13);
            if(await ShowDialog(Dialog("清理无词重复项？",info,"清理"))!=ContentDialogResult.Primary)return;
            protectedKeys=SavedLyricOffsetKeys();
            var result=await Task.Run(()=>Service.ClearStalePlaceholders(snapshot,protectedKeys,()=>Owner.Track?.Key));
            await RefreshEntries(force:true);
            var retained=result.Skipped+result.Failed;
            ShowFeedback(retained==0?$"已清理 {result.Removed} 项 · 可在「已删除」中恢复":
                $"已清理 {result.Removed} 项 · 保留 {retained} 项",retained==0?FeedbackKind.Notice:FeedbackKind.Warning);
        }
        finally{SetBusy(false);}
    }

    private void ExitMultiple()
    {
        if(!_multiple)return;
        _multiple=false;_checked.Clear();
        _ignoreSelection=true;
        try{_songs.SelectionMode=ListViewSelectionMode.Single;}
        finally{_ignoreSelection=false;}
        BuildBatchBar();
        ApplyFilter();
        RefreshDetail();
    }

    private void ResetFilters(int mode=0,bool apply=true)
    {
        var wasIgnoring=_ignoreSelection;
        _ignoreSelection=true;
        try{_filterMode=mode;_sortMode=0;_sourceFilter=null;_search.Text="";}
        finally{_ignoreSelection=wasIgnoring;}
        if(apply)ApplyFilter();
    }

    private void ApplyFilter()
    {
        bool Adjusted(LyricLibraryEntry item)=>item.IsAdjusted(TrackLyricTiming.Get(Owner.Prefs.LyricsOffsets,item.Key));
        _queryTimer?.Stop();
        if(!_hasLoaded)return;
        bool HasTimed(LyricLibraryEntry item)=>Info(item).Timed;
        if(!ReferenceEquals(_indexedSnapshot,_memory)||_indexedSort!=_sortMode)
        {
            _indexedSources=_memory.Where(item=>!item.Deleted&&item.Source!=null).Select(item=>Info(item).Source)
                .Distinct(StringComparer.Ordinal).Order().ToArray();
            _orderedSongs=(_sortMode switch
            {
                1=>_memory.OrderBy(item=>item.Title,StringComparer.CurrentCultureIgnoreCase),
                2=>_memory.OrderBy(item=>item.Artist,StringComparer.CurrentCultureIgnoreCase),
                3=>_memory.OrderBy(item=>item.Album,StringComparer.CurrentCultureIgnoreCase),
                _=>_memory.OrderByDescending(item=>item.Updated)
            }).ToArray();
            _indexedSnapshot=_memory;_indexedSort=_sortMode;
        }
        var query=_search.Text.Trim().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        var sources=_indexedSources;
        if(_sourceFilter!=null&&!sources.Contains(_sourceFilter))_sourceFilter=null;
        var counts=new int[Filters.Length];
        var visible=new List<LyricLibraryEntry>(_orderedSongs.Length);
        foreach(var item in _orderedSongs)
        {
            var info=Info(item);
            if(_sourceFilter!=null&&info.Source!=_sourceFilter)continue;
            var found=true;
            foreach(var word in query)
                if(!info.SearchText.Contains(word,StringComparison.CurrentCultureIgnoreCase)){found=false;break;}
            if(!found)continue;
            var mask=info.FilterMask;
            if(!item.Deleted&&Adjusted(item))mask|=1<<6;
            for(var i=0;i<counts.Length;i++)counts[i]+=(mask>>i)&1;
            if((mask&(1<<_filterMode))!=0)visible.Add(item);
        }
        _shown=visible.ToArray();
        var wasIgnoring=_ignoreSelection;
        _ignoreSelection=true;
        try
        {
            for(var i=0;i<Filters.Length;i++)
            {
                var label=$"{Filters[i]}  {counts[i]}";
                if(!Equals(_filter.Items[i],label))_filter.Items[i]=label;
            }
            _filter.SelectedIndex=_filterMode;
            _sort.SelectedIndex=_sortMode;
            if(!_sources.SequenceEqual(sources))
            {
                _sources=sources;
                _source.ItemsSource=new[]{"所有来源"}.Concat(sources).ToArray();
            }
            _source.SelectedIndex=Array.IndexOf(_sources,_sourceFilter)+1;
            foreach(var (mode,button,count) in _quickFilters)
            {
                count.Text=counts[mode].ToString(System.Globalization.CultureInfo.CurrentCulture);
                var selected=mode==_filterMode;
                if(!Equals(button.Tag,selected)){Ui.SelectionState(button,selected);button.Tag=selected;}
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,$"{Filters[mode]}，{counts[mode]} 首");
            }
            var hasAdvancedFilters=_sourceFilter!=null||_sortMode!=0||_quickFilters.All(item=>item.Mode!=_filterMode);
            Ui.SelectionState(_filterOptions,hasAdvancedFilters);
            var previousArtwork=_songRows.ToDictionary(row=>row.Key,StringComparer.Ordinal);
            var rows=_shown.Select(item=>
            {
                var info=Info(item);
                var adjusted=Adjusted(item);
                if(info.Row is {} cached&&info.Adjusted==adjusted)return cached;
                var source=item.Deleted?"已删除":item.Instrumental?"纯音乐":item.Source==null?
                    item.HasLyrics?"本地歌词":"缺词":ShortSource(item.Source);
                if(item is {Deleted:false,Instrumental:false,DisplayAsWordTimed:true})source+=" · 逐字";
                else if(item is {Deleted:false,Instrumental:false}&&HasTimed(item))source+=" · 逐行";
                var row=new SongRow(item.Key,item.Title,item.Artist,item.Album,RecordingDetails(item),source,
                    SongFlags(item,adjusted),info.Translated);
                info.Adjusted=adjusted;info.Row=row;
                if(previousArtwork.TryGetValue(item.Key,out var previous))
                {
                    row.SetArtwork(previous.Artwork,previous.SoftArtwork);
                    row.NativeArtwork=previous.NativeArtwork;
                }
                return row;
            }).ToArray();
            if(_songRows.Length!=rows.Length||_songRows.Where((old,index)=>!ReferenceEquals(old,rows[index])&&!old.SameDisplay(rows[index])).Any()||_songs.ItemsSource==null)
            {
                _songRows=rows;_songs.ItemsSource=rows;
                UpdateSongMarkers(Owner.Track,refresh:true);
            }
            var emptyLibrary=_memory.All(item=>item.Deleted)&&_filterMode!=9&&query.Length==0;
            _songsEmpty.Text=emptyLibrary?_memory.Length>0?
                "曲库里没有可用歌曲。可以恢复已删除的记录。":"播放一首歌后，可在这里整理歌词。":"没有符合筛选的歌曲";
            _showDeleted.Visibility=emptyLibrary&&_memory.Length>0?Visibility.Visible:Visibility.Collapsed;
            _songEmptyPanel.Visibility=_shown.Length==0&&(_readWarning.Visibility!=Visibility.Visible||_memory.Length>0)
                ?Visibility.Visible:Visibility.Collapsed;
            _clearFilters.Visibility=_filterMode!=0||_sourceFilter!=null||query.Length>0?Visibility.Visible:Visibility.Collapsed;
            if(_multiple)
            {
                if(_shown.Length>0&&_shown.All(item=>_checked.Contains(item.Key)))_songs.SelectAll();
                else
                {
                    var selected=_songs.SelectedItems.OfType<SongRow>().ToHashSet();
                    foreach(var row in selected)
                        if(!_checked.Contains(row.Key))_songs.SelectedItems.Remove(row);
                    foreach(var row in _songRows)
                        if(_checked.Contains(row.Key)&&!selected.Contains(row))_songs.SelectedItems.Add(row);
                }
            }
            else _songs.SelectedIndex=Array.FindIndex(_shown,item=>item.Key==_entry?.Key);
        }
        finally{_ignoreSelection=wasIgnoring;}
        UpdateBatchLabel();
    }

    private static string ShortSource(string? source)
    {
        if(string.IsNullOrWhiteSpace(source))return "未知来源";
        if(source.Contains("网易云",StringComparison.Ordinal))return "网易云";
        if(source.Contains("QQ",StringComparison.OrdinalIgnoreCase))return "QQ 音乐";
        if(source.Contains("酷狗",StringComparison.Ordinal))return "酷狗";
        if(source.Contains("酷我",StringComparison.Ordinal))return "酷我";
        if(source.Contains("LRCLIB",StringComparison.OrdinalIgnoreCase))return "LRCLIB";
        if(source.Contains("AMLL",StringComparison.OrdinalIgnoreCase))return "AMLL";
        if(source.Contains("本地",StringComparison.Ordinal)||source.Contains("文本歌词",StringComparison.Ordinal))return "本地歌词";
        if(source.Contains("手动",StringComparison.Ordinal))return "手动编辑";
        var shortName=source.Replace("逐字歌词","",StringComparison.Ordinal).Replace("同步歌词","",StringComparison.Ordinal).Trim(' ','·');
        return shortName.Length==0?"歌词来源":shortName;
    }

    private static string RecordingDetails(LyricLibraryEntry entry)
    {
        var player=MediaLabels.Player(entry.Player);
        var clock=Clock(entry.Duration);
        return double.IsFinite(entry.Duration)&&entry.Duration>0&&clock.Length>0?
            $"{clock[..clock.IndexOf('.')]} · {player}":player;
    }

    private static string SongFlags(LyricLibraryEntry item,bool adjusted)=>string.Join(" · ",new[]
    {
        item.Locked?"已锁定":null,
        !item.Instrumental&&item.HasTranslation?"译文":null,
        adjusted?"已调整":null
    }.OfType<string>());

    private sealed record SongRow(string Key,string Title,string Artist,string Album,string Recording,string Source,string Flags,
        bool HasTranslation)
        :System.ComponentModel.INotifyPropertyChanged
    {
        private bool _current,_playing;
        public string AccessibleName=>string.Join(" · ",new[]{Title,Artist,Album,Recording,Source,Flags,StateName}.Where(part=>part.Length>0));
        public Visibility TranslationBadgeVisibility=>HasTranslation?Visibility.Visible:Visibility.Collapsed;
        public Thickness TitleMargin=>new(0,0,HasTranslation?42:0,0);
        public Brush TranslationBadgeFill=>LyricBadgeFill("译文");
        public ImageSource? Artwork {get;private set;}
        public ImageSource? SoftArtwork {get;private set;}
        private WeakReference<byte[]>? _nativeArtwork;
        internal byte[]? NativeArtwork
        {
            get=>_nativeArtwork!=null&&_nativeArtwork.TryGetTarget(out var bytes)?bytes:null;
            set=>_nativeArtwork=value==null?null:new(value);
        }
        internal bool IsCurrent=>_current;
        public ImageSource? ArtworkSource=>_current?SoftArtwork??Artwork:Artwork;
        public Visibility PlaybackVisibility=>_current&&Artwork!=null?Visibility.Visible:Visibility.Collapsed;
        public Visibility GlyphVisibility=>Artwork==null?Visibility.Visible:Visibility.Collapsed;
        public string StateName=>_current?(_playing?"正在播放":"已暂停"):Source=="已删除"?"已删除":"";
        public string Glyph=>_current?(_playing?"\uE9E9":"\uE769"):Source switch
        {
            "已删除"=>"\uE74D","缺词"=>"\uE946","纯音乐"=>"\uE8D6",_=>"\uE8D6"
        };
        public Brush StateFill=>_current?Ui.AccentBrush(_playing?(byte)56:(byte)32):Ui.Brush(Colors.Transparent);
        public Brush BadgeFill=>LyricBadgeFill(Source);
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        internal void SetArtwork(ImageSource? image,ImageSource? softened=null)
        {
            if(ReferenceEquals(Artwork,image)&&ReferenceEquals(SoftArtwork,softened))return;
            Artwork=image;
            SoftArtwork=softened;
            PropertyChanged?.Invoke(this,new(nameof(Artwork)));
            PropertyChanged?.Invoke(this,new(nameof(ArtworkSource)));
            PropertyChanged?.Invoke(this,new(nameof(PlaybackVisibility)));
            PropertyChanged?.Invoke(this,new(nameof(GlyphVisibility)));
        }

        internal void SetPlaying(bool current,bool playing,bool recolor=false)
        {
            if(_current==current&&_playing==playing&&!recolor)return;
            _current=current;_playing=playing;
            if(!current)SoftArtwork=null;
            PropertyChanged?.Invoke(this,new(nameof(StateName)));
            PropertyChanged?.Invoke(this,new(nameof(Glyph)));
            PropertyChanged?.Invoke(this,new(nameof(StateFill)));
            PropertyChanged?.Invoke(this,new(nameof(BadgeFill)));
            PropertyChanged?.Invoke(this,new(nameof(AccessibleName)));
            PropertyChanged?.Invoke(this,new(nameof(ArtworkSource)));
            PropertyChanged?.Invoke(this,new(nameof(PlaybackVisibility)));
        }

        internal bool SameDisplay(SongRow row)=>Key==row.Key&&Title==row.Title&&Artist==row.Artist&&Album==row.Album&&
            Recording==row.Recording&&Source==row.Source&&Flags==row.Flags&&HasTranslation==row.HasTranslation;
    }

    private async Task LoadSongArtwork(SongRow row,bool refreshCurrent=false)
    {
        var native=Owner.Track is {Cover:{Length:>0} current} track&&track.Key==row.Key?current:null;
        if(_closed||row.Artwork!=null&&!refreshCurrent||_songArtworkRequests.Count>=4||_songArtworkRequests.ContainsKey(row.Key)||
            (native==null||ReferenceEquals(native,row.NativeArtwork))&&
                _songArtworkRetry.GetValueOrDefault(row.Key)>Environment.TickCount64)return;
        using var request=CancellationTokenSource.CreateLinkedTokenSource(_songArtworkLifetime.Token);
        _songArtworkRequests.Add(row.Key,request);
        try
        {
            if(_memory.FirstOrDefault(item=>item.Key==row.Key) is not {} entry)return;
            var token=request.Token;
            if(App.FrontendBackend&&Environment.GetCommandLineArgs().Contains("--inspect-lyric-library"))
                Service.Artwork.InspectTrace=text=>App.Trace("artwork-cache",text);
            var bytes=native??await Task.Run(()=>Service.Artwork.GetAsync(entry,_allowArtworkLookup&&!entry.Deleted,token),token);
            if(App.FrontendBackend&&Environment.GetCommandLineArgs().Contains("--inspect-lyric-library"))
                App.Trace("artwork-inspect",$"key={row.Key}; cache={LibraryArtworkCache.Key(entry)}; dir={Service.Artwork.DirectoryPath}; bytes={bytes?.Length??0}; canceled={token.IsCancellationRequested}");
            if(token.IsCancellationRequested)return;
            if(bytes==null){_songArtworkRetry[row.Key]=Environment.TickCount64+180000;return;}
            var image=await AlbumArtwork.Load(bytes,64);
            var soften=Owner.Track?.Key==row.Key;
            var softened=soften?await AlbumArtwork.LoadSoftened(bytes,64):null;
            if(_closed||token.IsCancellationRequested)return;
            if(image==null)
            {
                if(_songRows.FirstOrDefault(item=>item.Key==row.Key) is {} failedRow)failedRow.NativeArtwork=native;
                _songArtworkRetry[row.Key]=Environment.TickCount64+180000;return;
            }
            if(_songRows.FirstOrDefault(item=>item.Key==row.Key) is {} currentRow)
            {
                currentRow.SetArtwork(image,soften?softened??image:null);
                currentRow.NativeArtwork=native;
                if(_entry?.Key==row.Key&&_displayedCover==null&&_heroCoverImage!=null)_heroCoverImage.Source=image;
                _songArtworkRetry.Remove(row.Key);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception ex){_songArtworkRetry[row.Key]=Environment.TickCount64+60000;App.Log("lyric list artwork",ex);}
        finally
        {
            _songArtworkRequests.Remove(row.Key);
            if(!_closed)DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,LoadVisibleSongArtwork);
        }
    }

    private void LoadVisibleSongArtwork()
    {
        if(!IsOpen||_songArtworkRequests.Count>=4)return;
        foreach(var row in _songRows)
        {
            if(row.Artwork!=null||_songs.ContainerFromItem(row) is not ListViewItem {ActualHeight:>0} container)continue;
            var top=container.TransformToVisual(_songs).TransformPoint(new(0,0)).Y;
            if(top+container.ActualHeight<=0||top>=_songs.ActualHeight)continue;
            _=LoadSongArtwork(row);
            if(_songArtworkRequests.Count>=4)break;
        }
    }

    private void UpdateSongMarkers(Track? current,bool refresh=false)
    {
        var key=current?.Key;
        var playing=current?.Playing==true;
        if(!refresh&&_currentRowKey==key&&playing==_currentRowPlaying)return;
        _currentRowKey=key;_currentRowPlaying=playing;
        foreach(var row in _songRows)row.SetPlaying(row.Key==key,row.Key==key&&playing,refresh);
    }

    private async void SongSelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(_ignoreSelection||OperationInProgress||_selecting||_locating)return;
        if(_multiple)
        {
            foreach(var removed in e.RemovedItems.OfType<SongRow>())_checked.Remove(removed.Key);
            foreach(var added in e.AddedItems.OfType<SongRow>())_checked.Add(added.Key);
            UpdateBatchLabel();return;
        }
        if(_songs.SelectedItem is not SongRow row||row.Key==_entry?.Key)return;
        _selecting=true;
        SetInteractionEnabled();
        try
        {
            if(!await ConfirmDiscard())
            {
                _ignoreSelection=true;
                try{_songs.SelectedIndex=Array.FindIndex(_shown,item=>item.Key==_entry?.Key);}
                finally{_ignoreSelection=false;}
                return;
            }
            ClearFeedback();EndEditor();_entry=Service.Library.Find(row.Key);RenderDetail();ShowCompactPane(_entry!=null);
            if(_entry!=null)Ui.Enter(_detailHeading,Owner.Prefs.Animations&&Ui.SystemAnimationsEnabled,fromPreview:true);
        }
        catch(Exception ex){Fail("打开歌词记录失败",ex);}
        finally{_selecting=false;SetInteractionEnabled();FlushPendingRefresh();}
    }

    private async Task<bool> Locate(bool chooseSource=false)
    {
        if(_locating||_selecting||OperationInProgress)return false;
        if(Owner.Track is not {} track){ShowFeedback("暂无正在播放的歌曲。");return false;}
        if(_entry?.Key==track.Key&&_editor!=null&&!chooseSource)
        {
            ShowCompactPane(true);
            RestoreEditorFocus();
            return true;
        }
        _locating=true;SetInteractionEnabled();
        try
        {
            if(!await ConfirmDiscard())return false;
            if(Owner.Track is not {} latest||latest.Key!=track.Key||latest.BrowserSite!=track.BrowserSite||latest.Kind!=track.Kind)
            {ShowFeedback("播放来源已变化，请重新定位。",FeedbackKind.Warning);return false;}
            if(_entry?.Key!=track.Key)ClearFeedback();
            ExitMultiple();
            var existing=Service.Library.Find(track.Key);
            var blocked=MediaRules.BrowserLyricsBlocked(track.Source,track.Kind,Owner.Prefs.StrictBrowserLyrics,track.BrowserSite);
            var canObserve=MediaRules.CanObserveLyrics(track.Duration,track.Kind,blocked,track.TimelineVerified);
            if((track.Kind==PlaybackKind.Video||track.BrowserSite==BrowserMediaSite.Video)&&existing?.ExplicitlyManaged!=true)
            {ShowFeedback("当前播放的是视频，曲库只收录歌曲。");return false;}
            if(existing==null&&!canObserve&&!chooseSource)
            {
                ShowFeedback(track.Duration<=0||!track.TimelineVerified?"正在等待确认歌曲时长，可从音乐浮窗手动选词。":
                    "当前媒体未确认为歌曲，可从音乐浮窗手动选词。");
                return false;
            }
            if(!canObserve&&existing?.VisibleInLibrary!=true&&existing?.Deleted!=true&&!chooseSource)
            {ShowFeedback("当前媒体未确认为歌曲，可从音乐浮窗手动选词。");return false;}
            var wasEditing=_editor!=null;
            EndEditor();
            if(wasEditing)RenderDetail();
            if(existing?.Deleted==true)
            {
                ResetFilters(9,false);
                await RefreshEntries(track.Key,force:true);
                ShowCompactPane(true);
                ShowFeedback("这首歌的记录曾删除，可恢复并重新搜索。");
                if(chooseSource)await RestoreDeleted(existing,true);
                return true;
            }
            var temporary=existing?.VisibleInLibrary!=true&&!canObserve;
            if(temporary)
            {
                RenderDetail();
                var current=existing??new LyricLibraryEntry(track.Key,track.Title,track.Artist,track.Album,track.Source,
                    track.Duration,DateTimeOffset.UtcNow);
                await CandidateDialog(current,temporary:true);
                return true;
            }
            var record=existing??Service.Observe(track);
            ResetFilters(apply:false);
            await RefreshEntries(record.Key,force:true);
            if(_songs.SelectedItem is {} selected)_songs.ScrollIntoView(selected);
            if(_entry?.Key!=track.Key)return false;
            ShowCompactPane(true);
            if(chooseSource)await CandidateDialog(_entry);
            return true;
        }
        catch(LyricLibraryConflictException){RefreshAfterConflict("定位当前曲");return false;}
        catch(Exception ex){Fail("无法定位当前歌曲",ex);return false;}
        finally{_locating=false;SetInteractionEnabled();FlushPendingRefresh();}
    }

    private void RefreshDetail()
    {
        if(_entry?.Key!=_renderedKey||_entry==null||_multiple||_detailTitle==null||
            _renderedDeleted!=_entry.Deleted||_renderedInstrumental!=_entry.Instrumental)
        {
            RenderDetail();
            return;
        }
        UpdateDetailMetadata(_entry);
        if(!ReferenceEquals(_renderedLines,_entry.Lines))RefreshTimeline(_entry,preserveSelection:true);
        UpdatePlayback();
    }

    private void RenderDetail()
    {
        _detailHeading.Children.Clear();_actions.Children.Clear();_timeline.ItemsSource=null;_followed=-1;
        _chooseLyrics=_editLyrics=null;
        _offsetReadout=null;_earlier=_later=_offsetButton=null;_offsetResetIcon=null;_offsetHovered=false;_timingTools=null;
        _detailTitle=_detailMetadata=null;
        _detailTags=null;_tagLabels=[];
        _heroGlow=null;_lastHeroColor=null;_timeSlot.Content=null;
        _toolStrip.Visibility=Visibility.Collapsed;
        _readingCard.Margin=new Thickness(0);
        _artworkSlot=null;_displayedCover=null;_displayedCoverGlow=null;
        _timeline.ContextFlyout=null;
        _timeline.Visibility=Visibility.Collapsed;
        _timelineEmpty.Visibility=_emptyAction.Visibility=Visibility.Collapsed;
        _renderedKey=_entry?.Key;
        _showWordInspector=true;UpdateWordInspector();
        UpdatePaneVisibility();
        if(_multiple||_entry is not {} item)
        {
            ShowDetailMessage(_multiple?"勾选歌曲后，可在列表下方批量处理。":
                "选择一首歌曲查看歌词，也可以定位当前播放的歌曲。");
            return;
        }
        _renderedDeleted=item.Deleted;_renderedInstrumental=item.Instrumental;
        _detailTitle=Ui.Text("",24);_detailTitle.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        _detailTitle.MaxLines=2;_detailTitle.TextTrimming=TextTrimming.CharacterEllipsis;
        var identity=Ui.Stack(5);identity.VerticalAlignment=VerticalAlignment.Center;identity.Children.Add(_detailTitle);
        _detailMetadata=Ui.Text("",13,.83);
        _detailMetadata.MaxLines=2;_detailMetadata.TextTrimming=TextTrimming.CharacterEllipsis;identity.Children.Add(_detailMetadata);
        _detailTags=new LibraryActionsPanel();
        identity.Children.Add(_detailTags);
        var hero=new Grid{ColumnSpacing=12,Padding=new Thickness(12),CornerRadius=new CornerRadius(14)};
        hero.ColumnDefinitions.Add(new(){Width=new GridLength(64)});
        hero.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        _artworkSlot=new ContentControl{VerticalAlignment=VerticalAlignment.Top};
        hero.Children.Add(_artworkSlot);Grid.SetColumn(identity,1);hero.Children.Add(identity);
        var heroStage=new Grid{CornerRadius=new CornerRadius(14)};
        _heroGlow=new Border{IsHitTestVisible=false,CornerRadius=new CornerRadius(14)};
        heroStage.Children.Add(_heroGlow);
        heroStage.Children.Add(hero);
        var heroCard=Ui.DataCard(heroStage,0,15);
        heroCard.ContextFlyout=SongInfoMenu(()=>_entry?.Key,includeLibraryActions:false);
        _detailHeading.Children.Add(heroCard);
        _readingCard.Margin=new Thickness(0,10,0,0);
        UpdateDetailMetadata(item);

        if(item.Deleted)
        {
            ShowDetailMessage("这首歌此前已从曲库移除。恢复后可以再选歌词。","恢复并选词");
            UpdatePlayback();
            return;
        }

        _toolStrip.Visibility=Visibility.Visible;
        _follow.Visibility=Visibility.Visible;
        _timingTools=Ui.Row(5);
        _timeSlot.Content=_timingTools;
        var menuButton=new Button();
        ConfigureToolbarIcon(menuButton,"\uE712","更多歌词操作");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(menuButton,"更多歌词操作");
        menuButton.Flyout=TrackMenu();
        var choose=ButtonFor("切换歌词",()=>_entry is {} current?CandidateDialog(current):Task.CompletedTask,"搜索并预览其他歌词版本","\uE8A9",primary:true);
        _chooseLyrics=choose;
        choose.Padding=new Thickness(7,5,7,5);
        _actions.Children.Add(choose);
        _actions.Children.Add(_timeSlot);
        var edit=ButtonFor("编辑",()=>_entry is {} current?BeginEditor(current):Task.CompletedTask,"编辑歌词原文、译文或时间","\uE70F");
        _editLyrics=edit;
        edit.Padding=new Thickness(7,5,7,5);
        _actions.Children.Add(edit);
        _actions.Children.Add(menuButton);
        ArrangeFollowButton(_toolStrip.ActualWidth);
        RefreshTimeline(item,preserveSelection:false);
        UpdatePlayback();
    }

    private void UpdateDetailMetadata(LyricLibraryEntry item)
    {
        if(_detailTitle!=null){_detailTitle.Text=item.Title;ToolTipService.SetToolTip(_detailTitle,item.Title);}
        if(_detailMetadata!=null)
        {
            _detailMetadata.Text=string.Join(" · ",new[]{item.Artist,item.Album,MediaLabels.Player(item.Player)}.Where(part=>part.Length>0));
            ToolTipService.SetToolTip(_detailMetadata,_detailMetadata.Text);
        }
        if(_detailTags==null)return;
        var allProviders=item.Lines?.Select(line=>line.TranslationSource).Where(source=>!string.IsNullOrWhiteSpace(source))
            .Select(ShortSource).Distinct(StringComparer.Ordinal).ToArray()??[];
        var providers=allProviders.Take(2).ToArray();
        var translation=item.HasTranslation?"译文":null;
        var tags=new[]
        {
            item.Duration>0&&double.IsFinite(item.Duration)?Clock(item.Duration).Split('.')[0]:null,
            item.Deleted?"已删除":item.Instrumental?"纯音乐":item.Source==null?
                item.HasLyrics?"本地歌词":"缺词":ShortSource(item.Source),
            item.Locked?"已锁定":null,item.DisplayAsWordTimed&&!item.Instrumental?"逐字":
                !item.Instrumental&&HasTimedLines(item.Lines)?"逐行":null,
            !item.Instrumental?translation:null
        }.OfType<string>().ToArray();
        var signature=tags.Append(string.Join("、",allProviders)).Append(item.Adoption?.ToString()??"").ToArray();
        if(_tagLabels.SequenceEqual(signature))return;
        _tagLabels=signature;
        _detailTags.Children.Clear();
        foreach(var tag in tags)
        {
            var caption=tag=="译文"&&providers.Length>0?"译文 · "+string.Join("、",providers):tag;
            var content=Ui.Text(caption,11,.96);content.TextWrapping=TextWrapping.NoWrap;
            var chip=new Border{Padding=new Thickness(7,2,7,2),CornerRadius=new CornerRadius(9),
                Background=LyricBadgeFill(tag),Child=content};
            ToolTipService.SetToolTip(chip,caption);
            if(item.Adoption is {} saved&&item.Source!=null&&tag==ShortSource(item.Source))
                ToolTipService.SetToolTip(chip,$"{saved.Source} · 采用时的歌曲匹配度 {saved.Percent}/100 · {saved.At.ToLocalTime():yyyy-MM-dd}\n{saved.Reason}");
            if(tag=="译文")
            {
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip,"有译文");
                ToolTipService.SetToolTip(chip,allProviders.Length==0?"有译文":"译文 · "+string.Join("、",allProviders));
            }
            _detailTags.Children.Add(chip);
        }
    }

    private void ShowDetailMessage(string text,string? action=null)
    {
        _timelineEmpty.Text=text;_timelineEmpty.Visibility=Visibility.Visible;
        _emptyAction.Content=action;
        _emptyAction.Visibility=action==null?Visibility.Collapsed:Visibility.Visible;
        // The empty action occupies the same space as the timeline, including in compact mode.
        _emptyAction.IsEnabled=!OperationInProgress;
    }

    private void RefreshTimeline(LyricLibraryEntry item,bool preserveSelection)
    {
        var lines=item.Lines;
        var hasLines=!item.Instrumental&&lines is {Length:>0};
        var hasTime=hasLines&&lines!.Any(line=>double.IsFinite(line.Seconds));
        _renderedLines=lines;
        _followed=-1;
        _timeline.Visibility=hasLines?Visibility.Visible:Visibility.Collapsed;
        _timelineEmpty.Visibility=_emptyAction.Visibility=Visibility.Collapsed;
        _follow.Visibility=hasTime?Visibility.Visible:Visibility.Collapsed;
        if(hasLines)
        {
            var previous=_timeline.SelectedItem as LineRow;
            var index=_timeline.SelectedIndex;
            var wasExpanded=_showWordInspector;
            var rows=lines!.Select(line=>new LineRow(Clock(line.Seconds),line.Text,line.Translation,line.TranslationSource,line)).ToArray();
            _timeline.ItemsSource=rows;
            if(preserveSelection&&index>=0&&previous!=null)
            {
                var same=previous.LineId is {} id?Array.FindIndex(rows,row=>row.LineId==id):
                    Array.FindIndex(rows,row=>row.Timestamp==previous.Timestamp&&row.Text==previous.Text);
                _timeline.SelectedIndex=same>=0?same:previous.LineId!=null?-1:Math.Min(index,rows.Length-1);
                _showWordInspector=wasExpanded;
            }
        }
        else
        {
            _timeline.ItemsSource=null;
            ShowDetailMessage(item.Instrumental?"这首歌已标记为纯音乐。":"这里还没有歌词，可以搜索版本或导入文件。",
                item.Instrumental?"取消纯音乐":"导入歌词");
        }
        if(_timingTools!=null)
        {
            _timingTools.Visibility=hasTime?Visibility.Visible:Visibility.Collapsed;
            if(hasTime&&_timingTools.Children.Count==0)
            {
                _offsetReadout=Ui.Text("",12,.91);
                _offsetReadout.TextAlignment=TextAlignment.Center;
                _offsetReadout.VerticalAlignment=VerticalAlignment.Center;
                _offsetReadout.IsHitTestVisible=false;
                _offsetResetIcon=new Border
                {
                    Width=29,Height=24,CornerRadius=new CornerRadius(8),
                    HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
                    IsHitTestVisible=false,Visibility=Visibility.Collapsed,Background=Ui.AccentBrush(45),
                    Child=Ui.Icon("\uE7A7",14)
                };
                var value=new Grid();
                value.Children.Add(_offsetReadout);
                value.Children.Add(_offsetResetIcon);
                var offsetButton=new Button{Content=value,Width=66,Height=32,IsTabStop=false};
                ConfigureButton(offsetButton);
                offsetButton.MinHeight=32;
                offsetButton.Padding=new Thickness(0);
                offsetButton.Background=Ui.Brush(Colors.Transparent);
                offsetButton.BorderThickness=new Thickness(0);
                _offsetButton=offsetButton;
                offsetButton.PointerEntered+=(_,_)=>{_offsetHovered=true;UpdateOffsetResetVisual();};
                offsetButton.PointerExited+=(_,_)=>{_offsetHovered=false;UpdateOffsetResetVisual();};
                offsetButton.GotFocus+=(_,_)=>UpdateOffsetResetVisual();
                offsetButton.LostFocus+=(_,_)=>UpdateOffsetResetVisual();
                offsetButton.Click+=(_,_)=>
                {
                    if(!OperationInProgress&&!_locating&&!_selecting&&_entry?.Key==item.Key&&_offsetResetIcon?.Visibility==Visibility.Visible)
                        Owner.ResetSavedLyricsOffset(item.Key);
                };
                _later=TimingButton("−","歌词延后 0.2 秒",-.2,item.Key);
                _earlier=TimingButton("+","歌词提前 0.2 秒",.2,item.Key);
                var stepper=Ui.Row(0);
                stepper.Children.Add(_later);stepper.Children.Add(offsetButton);stepper.Children.Add(_earlier);
                var stepperFrame=(Border)Microsoft.UI.Xaml.Markup.XamlReader.Load("""
                    <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        CornerRadius="9" Background="{ThemeResource ButtonBackground}"
                        BorderBrush="{ThemeResource ButtonBorderBrush}" BorderThickness="1"/>
                    """);
                stepperFrame.Child=stepper;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(stepperFrame,"歌词时移");
                _timingTools.Children.Add(stepperFrame);
            }
        }
        UpdateWordInspector();
    }

    private MenuFlyout TrackMenu()
    {
        var menu=new MenuFlyout();
        menu.Opening+=(_,_)=>
        {
            menu.Items.Clear();
            if(_entry is not {Deleted:false} item||_multiple||OperationInProgress)return;
            void Add(string label,Func<LyricLibraryEntry,Task> action,bool destructive=false)
            {
                var command=destructive?DestructiveSongCommand(label):new MenuFlyoutItem{Text=label,FontFamily=Typography.Default};
                command.Click+=async(_,_)=>await RunAction(label,()=>
                    _entry is {Deleted:false} current&&!_multiple&&!OperationInProgress&&current.Key==item.Key?
                    action(current):Task.CompletedTask);
                menu.Items.Add(command);
            }
            Add("导入歌词文件…",current=>Import(current));
            if(item.HasLyrics)
            {
                Add("复制歌词",current=>current.HasLyrics?Copy(current):Task.CompletedTask);
                Add("导出歌词…",current=>current.HasLyrics?Export(current):Task.CompletedTask);
            }
            menu.Items.Add(new MenuFlyoutSeparator());
            Add(item.Locked?"取消锁定":"锁定歌词版本",current=>Change(current,current with{Locked=!current.Locked},
                current.Locked?"已取消锁定":"已锁定歌词版本"));
            if(item.ExcludedLyrics is {Length:>0})
                Add("撤销本曲全部标错",current=>Change(current,current with{CacheCutoff=current.LegacyCutoff,ExcludedLyrics=null,MatchEpoch=current.MatchEpoch+1},"已撤销本曲全部标错"));
            if(item.Instrumental||item.IsAdjusted(0))Add("恢复自动匹配…",RestoreAutomatic);
            Add(item.Instrumental?"取消纯音乐标记":"标记为纯音乐",current=>ToggleInstrumental(current));
            if(item.HasLyrics||item.Locked||item.Instrumental)Add("清空歌词并重搜…",ClearForRescan);
            Add("删除此曲信息",current=>Delete([current]),destructive:true);
        };
        return menu;
    }

    private void UpdateWordInspector()
    {
        var selected=_timeline.SelectedIndex;
        var lyrics=_editor==null&&_entry is {Instrumental:false,Deleted:false}?_entry.Lines:null;
        var words=lyrics!=null&&selected>=0&&selected<lyrics.Length?lyrics[selected].Words:null;
        var available=words?.Any(word=>double.IsFinite(word.Start)&&double.IsFinite(word.End))==true;
        _wordInspectorAvailable=available;
        _wordInspectorToggle.Visibility=available?Visibility.Visible:Visibility.Collapsed;
        _wordInspectorToggle.IsEnabled=available&&!OperationInProgress&&!_locating&&!_selecting;
        var toggleLabel=_showWordInspector?"收起逐字时间":"展开逐字时间";
        if(!Equals(_wordInspectorToggle.Tag,toggleLabel))
        {
            _wordInspectorToggle.Tag=toggleLabel;
            _wordInspectorToggle.Content=Ui.Icon(_showWordInspector?"\uE70E":"\uE70D",12);
            ToolTipService.SetToolTip(_wordInspectorToggle,toggleLabel);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_wordInspectorToggle,toggleLabel);
        }
        var visible=available&&_showWordInspector;
        var wasVisible=_wordPanel.Visibility==Visibility.Visible;
        _wordPanel.Visibility=available?Visibility.Visible:Visibility.Collapsed;
        _wordInspector.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        if(visible&&!wasVisible)
        {
            Ui.Enter(_wordPanel,Owner.Prefs.Animations&&Ui.SystemAnimationsEnabled,fromPreview:true);
            var selectedRow=_timeline.SelectedItem;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
            {
                if(selectedRow!=null&&ReferenceEquals(selectedRow,_timeline.SelectedItem)&&_wordInspector.Visibility==Visibility.Visible)
                    _timeline.ScrollIntoView(selectedRow);
            });
        }
        _wordInspector.ItemsSource=visible?words!.Where(word=>double.IsFinite(word.Start)&&double.IsFinite(word.End))
            .Select(word=>new WordTimeRow(word.Text,Clock(word.Start),word.Start)).ToArray():null;
    }

    private MenuFlyout LyricContextMenu(int index)
    {
        var menu=new MenuFlyout();
        if(_entry is not {Deleted:false,Lines:{ } lines} entry||index<0||index>=lines.Length)return menu;
        var line=lines[index];
        void Add(string text,string glyph,Func<Task> action,bool enabled=true)
        {
            var item=new MenuFlyoutItem{Text=text,Icon=new FontIcon{Glyph=glyph},FontFamily=Typography.Default,IsEnabled=enabled};
            item.Click+=async(_,_)=>await RunAction(text,()=>_entry?.Key==entry.Key&&!OperationInProgress?action():Task.CompletedTask);
            menu.Items.Add(item);
        }
        Add("编辑这句歌词","\uE70F",async()=>
        {
            await BeginEditor(entry);
            FocusEditorLine(index);
        });
        Add("跳到这句","\uE768",()=>JumpToLine(index),
            Owner.Track?.Key==entry.Key&&Owner.Track.Controls?.Seek==true&&double.IsFinite(line.Seconds));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("复制原文","\uE8C8",()=>CopyText(line.Text,"已复制原文"));
        if(!string.IsNullOrWhiteSpace(line.Translation))Add("复制译文","\uE8C8",()=>CopyText(line.Translation,"已复制译文"));
        return menu;

        Task CopyText(string text,string feedback)
        {
            var data=new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            ShowFeedback(feedback);
            return Task.CompletedTask;
        }
    }

    private async Task JumpToWord()
    {
        if(OperationInProgress)return;
        if(_wordInspector.SelectedItem is not WordTimeRow word||_entry==null||Owner.Track?.Key!=_entry.Key||Owner.Track.Controls?.Seek!=true)
        {ShowFeedback("播放这首歌并选中一个词后，可以跳转。");return;}
        await Owner.SeekPlayback(Math.Max(0,word.Seconds-Owner.CurrentLyricsOffset));
    }

    private Button ButtonFor(string label,Func<Task> action,string? description=null,string? glyph=null,bool primary=false)
    {
        var button=new Button{Content=glyph==null?label:ButtonLabel(label,glyph)};
        ConfigureButton(button,description);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,label);
        if(primary&&!AccessibilityMode.HighContrast)
        {
            button.Background=Ui.AccentBrush(56);
            button.Resources["ButtonBackgroundPointerOver"]=Ui.AccentBrush(77);
            button.Resources["ButtonBackgroundPressed"]=Ui.AccentBrush(90);
        }
        button.Click+=async(_,_)=>await RunAction(label,action);
        return button;
    }

    private static Border EmptyGlyph(string glyph)=>
        new()
        {
            Width=42,Height=42,CornerRadius=new CornerRadius(14),IsHitTestVisible=false,
            HorizontalAlignment=HorizontalAlignment.Center,Background=Ui.AccentBrush(19),
            Child=Ui.Icon(glyph,18)
        };

    private static StackPanel ButtonLabel(string caption,string glyph)
    {
        var label=Ui.Row(5);
        label.VerticalAlignment=VerticalAlignment.Center;
        label.Children.Add(Ui.Icon(glyph,12));
        label.Children.Add(Ui.Text(caption,12));
        return label;
    }

    private static void ConfigureToolbarIcon(Button button,string glyph,string description)
    {
        ConfigureButton(button,description);
        button.Content=Ui.Icon(glyph,14);
        button.Width=34;
        button.Padding=new Thickness(0);
    }

    private sealed class LibrarySearchBox : TextBox
    {
        internal LibrarySearchBox()
        {
            // Let the surrounding search row own the outline and fill in normal themes.
            var transparent=Ui.Brush(Colors.Transparent);
            foreach(var theme in new[]{"Light","Dark"})
            {
                var resources=new ResourceDictionary();
                foreach(var state in new[]{"","PointerOver","Focused","Disabled"})
                {
                    resources["TextControlBackground"+state]=transparent;
                    resources["TextControlBorderBrush"+state]=transparent;
                }
                Resources.ThemeDictionaries[theme]=resources;
            }
        }

        protected override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if(GetTemplateChild("PlaceholderTextContentPresenter") is FrameworkElement placeholder)
                placeholder.VerticalAlignment=VerticalAlignment.Center;
        }
    }

    private static void ConfigureButton(Button button,string? description=null)
    {
        button.Padding=new Thickness(9,5,9,5);
        button.MinHeight=34;
        button.CornerRadius=new CornerRadius(9);
        button.FontFamily=Typography.Default;
        if(!AccessibilityMode.HighContrast)Ui.SoftAccentHover(button);
        Ui.PressFeedback(button);
        if(description!=null)ToolTipService.SetToolTip(button,description);
    }

    private void ApplyLibraryFont(DependencyObject root)
    {
        // Native font inheritance covers templated controls and realized list entries.
        // The raw XML editor sets its own monospace font.
        if(root!=_editor&&root is Control control&&root is not FontIcon)control.FontFamily=Typography.Default;
        foreach(var child in root switch
        {
            Panel panel=>panel.Children.OfType<DependencyObject>(),
            ContentDialog dialog when dialog.Content is DependencyObject content=>[content],
            ContentControl host when host.Content is DependencyObject content=>[content],
            Border border when border.Child is DependencyObject content=>[content],
            _=>Enumerable.Empty<DependencyObject>()
        })ApplyLibraryFont(child);
        if(ReferenceEquals(root,_root))Typography.Refresh(_root);
    }

    private sealed class LibraryActionsPanel : Panel
    {
        internal double Gap{get;init;}=5;

        protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size available)
        {
            foreach(var child in Children)child.Measure(new Windows.Foundation.Size(available.Width,double.PositiveInfinity));
            return LayoutRows(available.Width,arrange:false);
        }

        protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size finalSize)
        {
            LayoutRows(finalSize.Width,arrange:true);
            return finalSize;
        }

        private Windows.Foundation.Size LayoutRows(double width,bool arrange)
        {
            double x=0,y=0,rowHeight=0,usedWidth=0;
            foreach(var child in Children)
            {
                if(child.Visibility==Visibility.Collapsed)continue;
                var desired=child.DesiredSize;
                if(x>0&&x+desired.Width>width)
                {
                    y+=rowHeight+Gap;
                    x=rowHeight=0;
                }
                if(arrange)child.Arrange(new Windows.Foundation.Rect(x,y,Math.Min(width,desired.Width),desired.Height));
                usedWidth=Math.Max(usedWidth,x+desired.Width);
                x+=desired.Width+Gap;
                rowHeight=Math.Max(rowHeight,desired.Height);
            }
            return new Windows.Foundation.Size(usedWidth,y+rowHeight);
        }
    }

    private async Task RunAction(string label,Func<Task> action)
    {
        try{await action();}
        catch(Exception ex){Fail(label+"失败",ex);}
    }

    private static string Clock(double seconds)
    {
        if(!double.IsFinite(seconds)||seconds<0||seconds>=TimeSpan.MaxValue.TotalSeconds)return "";
        var time=TimeSpan.FromSeconds(seconds);
        return FormattableString.Invariant($"{(long)time.TotalMinutes:00}:{time.Seconds:00}.{time.Milliseconds/10:00}");
    }

    internal void UpdateKaraokeFrame()
    {
        if(!Owner.Prefs.KaraokeHighlight||!_foreground||!_followEnabled||_editor!=null||Owner.Track is not {Playing:true} track||
            _entry?.Key!=track.Key||_followed<0||_followed>=_timeline.Items.Count||
            _timeline.Items[_followed] is not LineRow {KaraokeContent:not null} row)return;
        row.SetKaraoke(track.LivePosition+Owner.CurrentLyricsOffset,_karaokeInk);
    }

    internal void UpdatePlayback()
    {
        if(!IsOpen||IsMinimized)return;
        var playing=Owner.Track;
        UpdateSongMarkers(playing);
        if(playing!=null&&_songRows.FirstOrDefault(row=>row.Key==playing.Key) is {} currentRow&&
            (currentRow.Artwork!=null&&currentRow.SoftArtwork==null||
                playing.Cover is {Length:>0} bytes&&!ReferenceEquals(currentRow.NativeArtwork,bytes)))
            _=LoadSongArtwork(currentRow,refreshCurrent:true);
        UpdateArtwork(playing?.Key==_entry?.Key?playing:null);
        if(_offsetReadout!=null&&_entry is {} entry)
        {
            var offset=TrackLyricTiming.Get(Owner.Prefs.LyricsOffsets,entry.Key);
            var current=playing?.Key==entry.Key;
            var enabled=current&&!OperationInProgress&&!_locating&&!_selecting;
            var label=offset==0?"原始时间":$"{(offset>0?"+":"−")}{Math.Abs(offset):0.##} 秒";
            if(_offsetReadout.Text!=label)_offsetReadout.Text=label;
            if(_offsetButton is {} offsetButton)
            {
                var canReset=offset!=0&&!OperationInProgress;
                if(offsetButton.IsTabStop!=canReset)offsetButton.IsTabStop=canReset;
                offsetButton.IsHitTestVisible=canReset;
                var name=canReset?$"归零歌词时移，当前 {label}":label;
                if(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(offsetButton)!=name)
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(offsetButton,name);
                var help=current?"":canReset?"此曲未播放，仍可将已保存的时移归零。":"此曲未播放，播放后可调整歌词时间。";
                if(Microsoft.UI.Xaml.Automation.AutomationProperties.GetHelpText(offsetButton)!=help)
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(offsetButton,help);
                var tip=canReset?"将这首歌的歌词时移归零":current?"歌词使用原始时间":help;
                if(!Equals(ToolTipService.GetToolTip(offsetButton),tip))ToolTipService.SetToolTip(offsetButton,tip);
                UpdateOffsetResetVisual();
            }
            if(_later!=null)_later.IsEnabled=enabled&&offset>-60;
            if(_earlier!=null)_earlier.IsEnabled=enabled&&offset<60;

        }
        var animate=_foreground&&playing?.Playing==true&&Owner.Prefs.Spectrum&&Owner.Prefs.Animations;
        if(animate)
        {
            var bands=Owner.Spectrum.Levels();
            for(var i=0;i<_nowBars.Length;i++)
            {
                var band=2+i*5;var level=band<bands.Length&&float.IsFinite(bands[band])?bands[band]:0;
                _nowBars[i].Height=3+9*Math.Clamp(level,0,1);
            }
        }
        else if(_meterActive)foreach(var bar in _nowBars)bar.Height=3;
        _meterActive=animate;
        _meter.Visibility=playing?.Playing==true?Visibility.Visible:Visibility.Collapsed;
        _pausedIcon.Visibility=playing is {Playing:false}?Visibility.Visible:Visibility.Collapsed;
        UpdateNowPlayingLabel(playing);
        _locate.IsEnabled=!OperationInProgress&&!_locating&&!_selecting&&playing!=null;
        _follow.IsEnabled=!OperationInProgress&&_editor==null&&_timingTools?.Visibility==Visibility.Visible;
        var position=playing==null?double.NaN:playing.LivePosition+Owner.CurrentLyricsOffset;
        var line=double.IsFinite(position)&&_editor==null&&_entry is {Instrumental:false,Lines:{Length:>0} lines} selected&&
            selected.Key==playing?.Key?Lrc.Active(lines,position):-1;
        var lineChanged=line!=_followed;
        if(lineChanged)
        {
            if(_followed>=0&&_followed<_timeline.Items.Count&&_timeline.Items[_followed] is LineRow previous)
            {
                previous.SetKaraoke(null,_karaokeInk);
                previous.SetActive(null);
            }
            _followed=line;
        }
        if(line>=0&&line<_timeline.Items.Count&&_timeline.Items[line] is LineRow active)
        {
            if(lineChanged)active.SetActive(_activeLineBrush??=Ui.AccentBrush(18));
            active.SetKaraoke(_followEnabled&&Owner.Prefs.KaraokeHighlight?position:null,_karaokeInk);
        }
        if(lineChanged&&_followEnabled&&_foreground)RevealActiveLine();
    }

    private void RevealActiveLine()
    {
        if(_followed<0||_followed>=_timeline.Items.Count)return;
        var index=_followed;
        if(CenterRealizedLine(index))return;
        _timeline.ScrollIntoView(_timeline.Items[Math.Max(0,index-2)],ScrollIntoViewAlignment.Leading);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
        {
            if(index==_followed&&_followEnabled&&_foreground)CenterRealizedLine(index);
        });
    }

    private bool CenterRealizedLine(int index)
    {
        if(_timeline.ContainerFromIndex(index) is not FrameworkElement item||item.ActualHeight<=0||
            FindLibraryScroller(_timeline) is not {} viewer||viewer.ViewportHeight<=0)return false;
        var top=item.TransformToVisual(viewer).TransformPoint(new(0,0)).Y;
        var target=Math.Clamp(viewer.VerticalOffset+top-(viewer.ViewportHeight-item.ActualHeight)*.42,0,viewer.ScrollableHeight);
        if(Math.Abs(target-viewer.VerticalOffset)>1)
            viewer.ChangeView(null,target,null,!Ui.MotionEnabled);
        return true;
    }

    private void UpdateNowPlayingLabel(Track? playing)
    {
        var complete=playing==null?"暂无播放":$"{(playing.Playing?"正在播放":"已暂停")}  {playing.Title}";
        var label=_narrowTitle&&playing!=null?playing.Title:complete;
        if(_now.Text!=label)_now.Text=label;
        var tip=playing==null?"暂无播放":$"{complete} · 点击定位";
        if(!Equals(ToolTipService.GetToolTip(_locate),tip))ToolTipService.SetToolTip(_locate,tip);
    }

    private void UpdateArtwork(Track? current)
    {
        if(_artworkSlot==null||_heroGlow==null)return;
        var selectedKey=_entry?.Key;
        if(_displayedArtworkKey!=selectedKey){_displayedCoverGlow=null;_displayedArtworkKey=selectedKey;}
        var glow=Owner.Prefs.CoverGlow;
        var color=current?.Cover!=null&&glow?current.Accent:AccentTheme.Color(AccentTheme.Current.Middle);
        if(_displayedCoverGlow==glow&&ReferenceEquals(_displayedCover,current?.Cover)&&_lastHeroColor==color)return;
        if(_displayedCoverGlow==null||!ReferenceEquals(_displayedCover,current?.Cover)||
            (current?.Cover==null&&_lastHeroColor!=color))
        {
            var tile=TrackTile(out var image,color);
            _heroCoverImage=image;
            _artworkSlot.Content=tile;
            if(current?.Cover is {Length:>0} bytes)_=ReadArtwork(tile,image,bytes);
            else if(_songRows.FirstOrDefault(row=>row.Key==selectedKey)?.Artwork is {} cached)image.Source=cached;
            else if(_entry is {} entry)_=ReadSavedArtwork(tile,image,entry);
        }
        _displayedCover=current?.Cover;
        _displayedCoverGlow=glow;
        _lastHeroColor=color;
        var dark=_root.ActualTheme==ElementTheme.Dark;
        _heroGlow.Background=Glow(color,dark?(byte)34:(byte)22);
        ApplyGlass();
    }

    internal void PlaybackTimingChanged()
    {
        if(!IsOpen)return;
        if(BlocksRefresh){LibraryChanged();return;}
        if(_filterMode==6||_shown.Any(item=>item.Key==Owner.Track?.Key||item.Key==_entry?.Key))ApplyFilter();
        UpdatePlayback();
    }

    private int TimelineTarget(DependencyObject? source)
    {
        for(var node=source;node!=null&&node!=_timeline;node=VisualTreeHelper.GetParent(node))
            if(node is ListViewItem row)return _timeline.IndexFromContainer(row);
        return -1;
    }

    private async Task JumpToLine(int? target=null)
    {
        if(OperationInProgress)return;
        var index=target??_timeline.SelectedIndex;
        if(Owner.Track is not {Controls.Seek:true} track||_entry?.Key!=track.Key||_entry.Instrumental||
            _entry.Lines is not {} lines||index<0||index>=lines.Length||!double.IsFinite(lines[index].Seconds))
        {ShowFeedback("播放这首歌并选中一行同步歌词后，可以跳到该句。");return;}
        await Owner.SeekPlayback(Math.Max(0,lines[index].Seconds-Owner.CurrentLyricsOffset));
    }

    internal async Task<bool> CanClose()
    {
        if(OperationInProgress||IsDirty)ShowAndActivate();
        return await ConfirmDiscard();
    }
    internal void SettingsSaveChanged()
    {
        if(!IsOpen)return;
        if(Owner.SettingsUnsaved)ShowFeedback("设置尚未保存，可在设置窗口重试。",FeedbackKind.Warning);
        else if(_feedback.Text=="设置尚未保存，可在设置窗口重试。")ClearFeedback();
    }

    internal void NotifyUnsaved()
    {
        if(IsOpen&&!OperationInProgress&&_editor==null)
            ShowFeedback("当前播放的歌词尚未保存，请在音乐浮窗点「重试保存」。",FeedbackKind.Warning);
    }

    internal void LibraryChanged()
    {
        _pendingRefresh=true;
        FlushPendingRefresh();
    }
    private void Fail(string action,Exception error)
    {
        App.Log("lyric library",error);
        ShowFeedback(error is InvalidOperationException or InvalidDataException or System.Xml.XmlException?
            $"{action} · {error.Message}":$"{action}，请重试。",FeedbackKind.Error);
    }
}
