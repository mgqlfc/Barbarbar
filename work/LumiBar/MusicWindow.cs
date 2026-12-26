using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
namespace LumiBar;
internal sealed class MusicWindow:SurfaceWindow
{
    private readonly Dictionary<int,KaraokeLyricLine> _timedRows=[];
    private int _focusedKaraoke=-1;
    private readonly List<(LyricCue Cue,LyricCountdownView View)> _countdowns=[];
    private readonly Button _retrySave=new(){Content=Ui.Text("重试保存",12),Visibility=Visibility.Collapsed,
        MinHeight=30,MinWidth=0,Padding=new Thickness(7,3,7,3),CornerRadius=new CornerRadius(8)};
    private const double TimingStep=.2;
    private MediaCommandTarget? _dragTarget;
    private string? _seekPendingKey;
    private int _seekRevision;
    private bool _keyboardSeek;
    private int _popupHolds;
    private bool _popupWasPinned;
    private CancellationTokenSource? _volumeRequest;
    private Action? _dismissVolume;
    private MediaCommandTarget? _keyboardSeekTarget;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _keyboardSeekTimer;
    private LyricCountdownView? _visibleCountdown;
    private bool _countdownLayoutPending;
    private int _karaokeRow=-1;
    private readonly LinearGradientBrush _progressColor=new(){StartPoint=new(0,0),EndPoint=new(1,0),GradientStops={new GradientStop{Offset=0},new GradientStop{Offset=1}}};
    private readonly MarqueeTitle _titleMarquee;
    private readonly SongTitleRow _titleRow;
    private readonly SolidColorBrush _titlePending=new(),_titleSung=new();
    private CapsuleLyricTimeline? _titleTimeline;
    internal bool TitleHdrVisible=>_titleMarquee.HdrVisible;
    private readonly Button _lyricsSlower,_lyricsFaster,_moreButton,_lyricSourceButton;
    private readonly TextBlock _mediaNotice=Ui.Text("",11,.86);
    private readonly FadingLyricsHost _lyricsHost;private readonly StackPanel _lyrics=Ui.Stack(32);private readonly ScrollViewer _scroll=new();private readonly TextBlock _status=Ui.Text("歌词",11,.7),_title=Ui.Text("",19),_artist=Ui.Text("",13,.8),_albumName=Ui.Text("",11,.65),_time=Ui.Text("",12,.8);private readonly Image _cover=new(){Width=58,Height=58,Stretch=Stretch.UniformToFill};private readonly Slider _seek=new(){Minimum=0,Maximum=222,MinHeight=24};private readonly Button _play,_previous,_next;private readonly AlbumAtmosphere _atmosphere=new();private readonly SpectrumBackdrop _spectrum=new(){Height=150,VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(24,0,24,100),Opacity=.22};private readonly List<FrameworkElement> _lineViews=[];private bool _updating,_dragging;private int _active=-2;private bool _needsCenter=true,_allLyrics,_lyricsDirty=true;
    internal MusicWindow():base($"{Brand.Name} · 音乐")
    {
        _keyboardSeekTimer=DispatcherQueue.CreateTimer();
        _keyboardSeekTimer.Interval=TimeSpan.FromMilliseconds(130);
        _keyboardSeekTimer.IsRepeating=false;
        _keyboardSeekTimer.Tick+=async(_,_)=>
        {
            if(_keyboardSeekTarget is not {} target)return;
            _keyboardSeekTarget=null;
            await CommitSeek(_seek.Value,target);
        };
        foreach(var key in new[]{"SliderTrackValueFill","SliderTrackValueFillPointerOver","SliderTrackValueFillPressed","SliderThumbBackground","SliderThumbBackgroundPointerOver","SliderThumbBackgroundPressed"})_seek.Resources[key]=_progressColor;
        Root.ActualThemeChanged+=(_,_)=>
        {
            UpdateProgressColor();
            if(IsOpen&&_active>=-1)
                ApplyLyricFocus(_active,App.Instance.Lines.Any(line=>double.IsFinite(line.Seconds)),
                    _visibleCountdown!=null,animate:false);
        };
        _lyricsHost=new(_scroll);_lyricsHost.SetFontSize(App.Instance.Prefs.LyricsFontSize);LightHost.Children.Add(_atmosphere);Body.Padding=new Thickness(22,14,22,16);Body.RowDefinitions.Add(new(){Height=GridLength.Auto});Body.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});Body.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var header=new Grid{ColumnSpacing=8};header.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});_status.TextWrapping=TextWrapping.NoWrap;_status.TextTrimming=TextTrimming.CharacterEllipsis;_status.Margin=new Thickness(0);_status.FontWeight=Microsoft.UI.Text.FontWeights.Medium;
        _lyricSourceButton=new Button{Content=_status,HorizontalAlignment=HorizontalAlignment.Stretch,
            HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(12,5,8,5),BorderThickness=new Thickness(0),
            Background=Ui.Brush(Colors.Transparent),CornerRadius=new CornerRadius(8),MinHeight=30};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_lyricSourceButton,"选择本曲歌词版本");
        _lyricSourceButton.Click+=(_,_)=>ChooseLyricSource();
        Ui.SoftAccentHover(_lyricSourceButton);Ui.PressFeedback(_lyricSourceButton);header.Children.Add(_lyricSourceButton);
        var timing=Ui.Row(2);
        _retrySave.Click+=async(_,_)=>{
            _retrySave.IsEnabled=false;
            try{
                if(App.Instance.SettingsUnsaved)App.Instance.PersistSettings();
                await App.Instance.RetryLyricSave();
            }
            finally{_retrySave.IsEnabled=true;}
        };
        ToolTipService.SetToolTip(_retrySave,"重试保存未写入的改动");
        Ui.SoftAccentHover(_retrySave);Ui.PressFeedback(_retrySave);timing.Children.Add(_retrySave);
        _lyricsSlower=TimingButton("歌词慢 0.2 秒",-TimingStep);_lyricsFaster=TimingButton("歌词快 0.2 秒",TimingStep);timing.Children.Add(_lyricsSlower);timing.Children.Add(_lyricsFaster);Grid.SetColumn(timing,1);header.Children.Add(timing);_moreButton=CreateMoreButton();Grid.SetColumn(_moreButton,2);header.Children.Add(_moreButton);Body.Children.Add(header);
        _lyrics.Padding=new Thickness(12,16,8,16);_scroll.Margin=new Thickness(0);_scroll.SizeChanged+=(_,_)=>{_active=-2;UpdatePosition();};_scroll.Content=_lyrics;_scroll.VerticalScrollBarVisibility=ScrollBarVisibility.Hidden;_scroll.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;_scroll.HorizontalScrollMode=ScrollMode.Disabled;_scroll.HorizontalContentAlignment=HorizontalAlignment.Stretch;Grid.SetRow(_lyricsHost,1);Body.Children.Add(_lyricsHost);
        _spectrum.Margin=new Thickness(2,0,2,84);Grid.SetRowSpan(_spectrum,3);Body.Children.Add(_spectrum);
        // Keep retry controls above the spectrum and out of the lyric fade mask.
        Grid.SetRow(_lyricsMessage,1);Canvas.SetZIndex(_lyricsMessage,2);Body.Children.Add(_lyricsMessage);
        var footer=Ui.Stack(6);
        _mediaNotice.Visibility=Visibility.Collapsed;
        _mediaNotice.MaxLines=2;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(_mediaNotice,Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        footer.Children.Add(_mediaNotice);
        var bottom=new Grid{ColumnSpacing=12};bottom.ColumnDefinitions.Add(new(){Width=new GridLength(58)});bottom.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});bottom.ColumnDefinitions.Add(new(){Width=GridLength.Auto});var art=new Border{Child=Ui.ArtworkHost(_cover),Width=58,Height=58,CornerRadius=new CornerRadius(11)};Ui.ClipRounded(art,11);bottom.Children.Add(art);
        _title.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;_title.TextWrapping=TextWrapping.NoWrap;_artist.TextTrimming=TextTrimming.CharacterEllipsis;_artist.TextWrapping=TextWrapping.NoWrap;var names=Ui.Stack(4);_titleMarquee=new(_title,new TextBlock{Foreground=_titleSung});_titleMarquee.SetActive(false);_titleRow=new(_title,_titleMarquee);names.Children.Add(_titleRow);_artist.Margin=_albumName.Margin=new Thickness(8,0,0,0);names.Children.Add(_artist);_albumName.TextWrapping=TextWrapping.NoWrap;_albumName.TextTrimming=TextTrimming.CharacterEllipsis;names.Children.Add(_albumName);Grid.SetColumn(names,1);bottom.Children.Add(names);
        var controls=Ui.Row(2);_previous=Ui.IconButton("\uE892","上一首",async(_,_)=>await App.Instance.PreviousTrack());_play=Ui.IconButton("\uE768","播放 / 暂停",async(_,_)=>await App.Instance.TogglePlayback());_next=Ui.IconButton("\uE893","下一首",async(_,_)=>await App.Instance.NextTrack());_play.Width=42;_play.Height=42;_play.CornerRadius=new CornerRadius(21);_play.Background=Ui.Brush(ColorHelper.FromArgb(42,192,195,220));controls.Children.Add(_previous);controls.Children.Add(_play);controls.Children.Add(_next);Grid.SetColumn(controls,2);bottom.Children.Add(controls);footer.Children.Add(bottom);
        var progress=new Grid{ColumnSpacing=12};progress.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});progress.ColumnDefinitions.Add(new(){Width=GridLength.Auto});progress.Children.Add(_seek);Grid.SetColumn(_time,1);progress.Children.Add(_time);footer.Children.Add(progress);Grid.SetRow(footer,2);Body.Children.Add(footer);
        // Paint the spectrum in front of the lyrics and behind the controls.
        Canvas.SetZIndex(_lyricsHost,0);Canvas.SetZIndex(_spectrum,1);Canvas.SetZIndex(header,2);Canvas.SetZIndex(footer,2);
        void FitLyrics()
        {
            if(Body.ActualHeight<=0)return;
            // Preserve the requested extended lyric stage on normal screens.
            // On a short window, keep it within the body rather than extending
            // beyond the transport and out of the visible glass.
            _lyricsHost.MaxHeight=Math.Max(64,Body.ActualHeight-Body.Padding.Top-Body.Padding.Bottom-header.ActualHeight-
                Math.Max(0,_lyricsHost.Margin.Top));
        }
        Body.SizeChanged+=(_,_)=>FitLyrics();header.SizeChanged+=(_,_)=>FitLyrics();
        _seek.AddHandler(UIElement.PointerPressedEvent,new Microsoft.UI.Xaml.Input.PointerEventHandler((_,_)=>BeginSeek()),true);
        _seek.AddHandler(UIElement.PointerReleasedEvent,new Microsoft.UI.Xaml.Input.PointerEventHandler(async(_,_)=>await FinishSeek()),true);
        _seek.PointerCanceled+=(_,_)=>CancelSeek();
        _seek.PointerCaptureLost+=(_,_)=>
        {
            var revision=_seekRevision;
            DispatcherQueue.TryEnqueue(()=>{if(_dragging&&revision==_seekRevision)CancelSeek();});
        };
        // Slider retains Pointer focus after a click, even when its next change
        // comes from an arrow key. Keep that key gesture distinct from scrubbing.
        _seek.PreviewKeyDown+=(_,e)=>_keyboardSeek=e.Key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right
            or Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down or Windows.System.VirtualKey.Home or Windows.System.VirtualKey.End
            or Windows.System.VirtualKey.PageUp or Windows.System.VirtualKey.PageDown;
        _seek.AddHandler(UIElement.KeyDownEvent,new Microsoft.UI.Xaml.Input.KeyEventHandler((_,_)=>_keyboardSeek=false),true);
        _seek.ValueChanged+=(_,_)=>
        {
            if(_updating||!IsOpen||App.Instance.Track is not {} track)return;
            if(_dragging){ShowTime(_seek.Value,track.Duration);return;}
            if(!CanSeek(track)||!(_keyboardSeek||_seek.FocusState==FocusState.Keyboard)||
                App.Instance.Media.SeekTarget(track.Key) is not {} target)return;
            _keyboardSeekTarget=target;
            ShowTime(_seek.Value,track.Duration);
            _keyboardSeekTimer.Stop();
            _keyboardSeekTimer.Start();
        };
        SurfaceVisibilityChanged+=open=>{_atmosphere.SetActive(open);_titleMarquee.SetActive(open);if(open){if(_lyricsDirty)RenderLyrics();FitLyrics();_active=-2;UpdatePosition();}else {_titleRow.Clear();_lyricsHost.ClearHdr();_dismissVolume?.Invoke();CancelSeek();}};
    }
    private void BeginSeek()
    {
        CancelSeek();
        var track=App.Instance.Track;
        _dragTarget=CanSeek(track)?App.Instance.Media.SeekTarget(track?.Key):null;
        _dragging=_dragTarget!=null;
    }
    private static bool CanSeek(Track? track)=>track?.Controls?.Seek==true&&double.IsFinite(track.Duration)&&track.Duration>0;
    private void ShowTime(double position,double duration)=>
        _time.Text=double.IsFinite(duration)&&duration>0?$"{Ui.Time(position)} / {Ui.Time(duration)}":"— / —";
    private void CancelSeek()
    {
        ++_seekRevision;
        _seekPendingKey=null;
        _dragTarget=_keyboardSeekTarget=null;
        _dragging=false;
        _keyboardSeekTimer.Stop();
        if(IsOpen)UpdatePosition();
    }
    private async Task FinishSeek()
    {
        if(!_dragging||_dragTarget is not {} target)return;
        var requested=_seek.Value;
        _dragTarget=null;_dragging=false;
        await CommitSeek(requested,target);
    }

    private async Task CommitSeek(double requested,MediaCommandTarget target)
    {
        if(App.Instance.Track is not {} track||track.Key!=target.TrackKey||!CanSeek(track)){UpdatePosition();return;}
        var revision=++_seekRevision;
        _seekPendingKey=target.TrackKey;
        try{await App.Instance.SeekPlayback(Math.Clamp(requested,0,track.Duration),target);}
        catch(Exception ex){App.Log("music window seek",ex);}
        finally
        {
            if(revision==_seekRevision){_seekPendingKey=null;UpdatePosition();}
        }
    }
    private Button CreateMoreButton()
    {
        var button=Ui.IconButton("\uE712","更多",(_,_)=>{});
        var menu=new MenuFlyout();
        button.Flyout=menu;
        void Item(string text,Action action,Func<Track?,bool>? enabled=null,MenuFlyoutSubItem? parent=null)
        {
            var command=new MenuFlyoutItem{Text=text,FontFamily=Typography.Default};
            if(enabled!=null)menu.Opening+=(_,_)=>command.IsEnabled=enabled(App.Instance.Track);
            command.Click+=(_,_)=>{if(enabled==null||enabled(App.Instance.Track))action();};
            if(parent==null)menu.Items.Add(command);else parent.Items.Add(command);
        }

        var focus=new ToggleMenuFlyoutItem{Text="显示全部歌词",FontFamily=Typography.Default};
        focus.Click+=(_,_)=>{_allLyrics=focus.IsChecked;_active=-2;UpdatePosition();};
        menu.Items.Add(focus);
        var sync=new MenuFlyoutSubItem{Text="歌词同步…",FontFamily=Typography.Default};
        menu.Items.Add(sync);
        string? timingKey=null;
        Item("提前 0.2 秒",()=>AdjustLyrics(App.Instance.CurrentLyricsOffset+TimingStep,timingKey),parent:sync);
        Item("延后 0.2 秒",()=>AdjustLyrics(App.Instance.CurrentLyricsOffset-TimingStep,timingKey),parent:sync);
        Item("输入偏移秒数…",()=>DispatcherQueue.TryEnqueue(()=>
        {
            if(timingKey==App.Instance.Track?.Key)ShowLyricTiming(button);
        }),parent:sync);
        sync.Items.Add(new MenuFlyoutSeparator());
        Item("恢复原始时间",()=>AdjustLyrics(0,timingKey),_=>App.Instance.CurrentLyricsOffset!=0,sync);
        menu.Opening+=(_,_)=>
        {
            focus.IsChecked=_allLyrics;
            timingKey=App.Instance.Track?.Key;
            sync.IsEnabled=timingKey!=null&&App.Instance.Lines.Any(line=>double.IsFinite(line.Seconds));
            var offset=App.Instance.CurrentLyricsOffset;
            sync.Text=offset==0?"歌词同步…":$"歌词同步 · {(offset>0?"提前":"延后")} {Math.Abs(offset):0.##} 秒…";
        };

        menu.Items.Add(new MenuFlyoutSeparator());
        Item("选择歌词来源…",ChooseLyricSource,track=>track!=null);
        Item("导入歌词…",()=>_=ImportLyrics(),track=>track!=null);
        Item("歌词管理…",()=>App.Instance.OpenLyricLibrary(true));

        menu.Items.Add(new MenuFlyoutSeparator());
        var playback=new MenuFlyoutSubItem{Text="播放选项…",FontFamily=Typography.Default};
        menu.Items.Add(playback);
        Item("从头播放",()=>_=App.Instance.SeekPlayback(0),CanSeek,playback);
        Item("系统音量…",()=>DispatcherQueue.TryEnqueue(()=>ShowSystemVolume(button)),parent:playback);
        Item("音乐设置…",()=>App.Instance.OpenSettings(true));
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("关闭音乐浮窗",HideSurface);
        return button;
    }

    private async void ShowSystemVolume(FrameworkElement anchor)
    {
        if(!IsOpen||_popupHolds>0||_volumeRequest!=null)return;
        var request=new CancellationTokenSource();
        _volumeRequest=request;
        var token=request.Token;
        Action? release=null;
        Flyout? popup=null;
        var cleaned=false;
        void Cleanup()
        {
            if(cleaned)return;cleaned=true;
            if(ReferenceEquals(_volumeRequest,request)){_volumeRequest=null;_dismissVolume=null;}
            request.Cancel();request.Dispose();release?.Invoke();
        }
        _dismissVolume=()=>
        {
            Cleanup();
            try{popup?.Hide();}catch(Exception ex){App.Log("system volume close",ex);}
        };
        var panel=Ui.Stack(8);panel.Width=220;
        var number=Ui.Text("系统音量",14);panel.Children.Add(number);
        var message=Ui.Text("",12,.8);
        try
        {
            if(App.FrontendBackend&&Environment.GetCommandLineArgs().Any(arg=>arg.StartsWith("--inspect-",StringComparison.Ordinal)))
                throw new InvalidOperationException("界面预览不连接真实音量。");
            var output=await SystemVolume.ReadAsync(token);
            if(token.IsCancellationRequested||!IsOpen||!anchor.IsLoaded){Cleanup();return;}
            var slider=new Slider{Minimum=0,Maximum=100,StepFrequency=1,Value=Math.Round(output.Level*100)};
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider,"系统音量百分比");
            var unmute=new CheckBox{Content="同时解除静音",Visibility=output.Muted?Visibility.Visible:Visibility.Collapsed};
            var apply=new Button{Content="应用音量",IsEnabled=false};
            Ui.CommandFeedback(apply);
            var applying=false;
            void Update()
            {
                number.Text=$"系统音量  {slider.Value:0}%";
                slider.IsEnabled=!applying;
                unmute.IsEnabled=!applying&&slider.Value>0;
                if(slider.Value<=0)unmute.IsChecked=false;
                apply.IsEnabled=!applying&&(Math.Abs(slider.Value-Math.Round(output.Level*100))>=1||
                    output.Muted&&slider.Value>0&&unmute.IsChecked==true);
            }
            unmute.Checked+=(_,_)=>Update();
            unmute.Unchecked+=(_,_)=>Update();
            if(output.Muted)message.Text="当前设备已静音";
            slider.ValueChanged+=(_,_)=>Update();
            apply.Click+=async(_,_)=>
            {
                if(applying||token.IsCancellationRequested)return;
                var selected=slider.Value/100;
                var shouldUnmute=unmute.IsChecked==true;
                applying=true;Update();
                var failed=false;
                try
                {
                    await SystemVolume.ApplyUserSelectionAsync(output,selected,shouldUnmute,token);
                    var current=await SystemVolume.ReadAsync(token);
                    if(token.IsCancellationRequested)return;
                    if(!StringComparer.Ordinal.Equals(output.DeviceId,current.DeviceId))
                        throw new InvalidOperationException("默认输出设备已更换，请重新打开音量。");
                    output=current;
                    slider.Value=Math.Round(output.Level*100);
                    unmute.IsChecked=false;
                    unmute.Visibility=output.Muted?Visibility.Visible:Visibility.Collapsed;
                    message.Text=output.Muted?"音量已应用 · 设备仍静音":"音量已应用";
                }
                catch(OperationCanceledException) when(token.IsCancellationRequested){}
                catch(Exception ex)
                {
                    failed=true;
                    if(!token.IsCancellationRequested)
                        message.Text=ex is InvalidOperationException or TimeoutException?ex.Message:"当前输出设备无法调整音量。";
                    App.Log("system volume",ex);
                }
                finally
                {
                    applying=false;
                    if(!token.IsCancellationRequested){Update();if(failed)apply.IsEnabled=false;}
                }
            };
            panel.Children.Add(slider);panel.Children.Add(unmute);panel.Children.Add(apply);Update();
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){Cleanup();return;}
        catch(Exception ex)
        {
            message.Text=ex is InvalidOperationException or TimeoutException?ex.Message:"当前输出设备不支持读取系统音量。";
            App.Log("system volume",ex);
        }
        if(token.IsCancellationRequested||!IsOpen||!anchor.IsLoaded){Cleanup();return;}
        panel.Children.Add(message);
        var flyout=popup=new Flyout{Content=panel};
        release=HoldPopup();
        flyout.Closed+=(_,_)=>Cleanup();
        try{flyout.ShowAt(anchor);}
        catch(Exception ex){Cleanup();App.Log("system volume flyout",ex);}
    }
    private Action HoldPopup()
    {
        if(_popupHolds++==0)_popupWasPinned=KeepOpen;
        KeepOpen=true;
        var released=false;
        return ()=>{if(released)return;released=true;if(--_popupHolds==0)KeepOpen=_popupWasPinned;};
    }
    private Button TimingButton(string label,double delta)
    {
        var button=new Button{Width=30,Height=30,Padding=new Thickness(5),MinHeight=0,MinWidth=0,CornerRadius=new CornerRadius(8),Background=Ui.Brush(Colors.Transparent),BorderThickness=new Thickness(0)};
        var geometry="M2,8 L14,8"+(delta>0?" M8,2 L8,14":"");
        var icon=(Microsoft.UI.Xaml.Shapes.Path)Microsoft.UI.Xaml.Markup.XamlReader.Load($"<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='{geometry}' StrokeThickness='1.5' StrokeStartLineCap='Round' StrokeEndLineCap='Round'/>");
        icon.Width=icon.Height=16;icon.SetBinding(Microsoft.UI.Xaml.Shapes.Shape.StrokeProperty,new Microsoft.UI.Xaml.Data.Binding{Source=button,Path=new PropertyPath("Foreground")});button.Content=icon;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,label);ToolTipService.SetToolTip(button,label+" · 仅保存到本曲");Ui.SoftAccentHover(button);Ui.CoverButtonHover(button);Ui.PressFeedback(button);
        button.Click+=(_,_)=>AdjustLyrics(App.Instance.CurrentLyricsOffset+delta,App.Instance.Track?.Key);return button;
    }
    private bool AdjustLyrics(double seconds,string? trackKey)
    {
        return App.Instance.SetLyricsOffset(seconds,trackKey);
    }
    private static void ChooseLyricSource()
    {
        var app=App.Instance;
        if(app.Track!=null)app.OpenLyricLibrary(locate:true,chooseSource:true);
    }

    internal void RefreshLyricsTiming(){_active=-2;_needsCenter=true;UpdatePlayback();UpdatePosition();}
    private async Task ImportLyrics()
    {
        var a=App.Instance;var track=a.Track;if(track==null||_popupHolds>0)return;var release=HoldPopup();
        try{
            var picker=new Windows.Storage.Pickers.FileOpenPicker();picker.FileTypeFilter.Add(".lrc");picker.FileTypeFilter.Add(".ttml");
            WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file=await picker.PickSingleFileAsync();if(file==null)return;
            if((await file.GetBasicPropertiesAsync()).Size>1024*1024)throw new InvalidOperationException("歌词文件超过 1 MB");
            await a.ImportLyricsDocument(track.Key,await Windows.Storage.FileIO.ReadTextAsync(file),file.FileType.Equals(".ttml",StringComparison.OrdinalIgnoreCase));
        }catch(Exception ex){a.MediaStatus=ex is InvalidOperationException?ex.Message:"歌词导入失败，请检查文件";App.Log("lyrics-import",ex);UpdatePlayback();}
        finally{release();}
    }
    private void ShowLyricTiming(FrameworkElement anchor)
    {
        if(!IsOpen||App.Instance.Exiting||!anchor.IsLoaded||_popupHolds>0)return;
        var trackKey=App.Instance.Track?.Key;if(trackKey==null)return;
        var panel=Ui.Stack(10);panel.Width=224;panel.Children.Add(Ui.Text("本曲歌词同步",18));
        var input=new NumberBox{Value=App.Instance.CurrentLyricsOffset,Minimum=-60,Maximum=60,SmallChange=TimingStep,LargeChange=5,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline};Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(input,"本曲歌词偏移秒数");panel.Children.Add(input);
        var status=Ui.Text("",12,.8);void RefreshStatus(){var n=App.Instance.CurrentLyricsOffset;status.Text=n==0?"原始时间":$"{(n>0?"提前":"延后")} {Math.Abs(n):0.##} 秒";}RefreshStatus();panel.Children.Add(status);panel.Children.Add(Ui.Text("正数提前，负数延后 · 仅保存到这首歌",11,.65));
        input.ValueChanged+=(_,e)=>
        {
            if(!double.IsFinite(e.NewValue))return;
            if(App.Instance.Track?.Key==trackKey&&Math.Abs(e.NewValue-App.Instance.CurrentLyricsOffset)<.001)return;
            if(AdjustLyrics(e.NewValue,trackKey))RefreshStatus();
            else{input.IsEnabled=false;status.Text="歌曲已切换，请重新打开";}
        };
        var reset=new Button{Content="归零",HorizontalAlignment=HorizontalAlignment.Left};reset.Click+=(_,_)=>{if(AdjustLyrics(0,trackKey)){input.Value=0;RefreshStatus();}else{input.IsEnabled=false;status.Text="歌曲已切换，请重新打开";}};Ui.CommandFeedback(reset);panel.Children.Add(reset);
        var flyout=new Flyout{Content=panel};var release=HoldPopup();flyout.Closed+=(_,_)=>release();
        try{flyout.ShowAt(anchor);}
        catch(Exception ex) when(ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {release();App.Log("music lyric timing flyout",ex);}
    }
    internal void RenderTrack(Track? t,bool keepTextPreview=false)
    {
        CancelSeek();
        _title.Text=t?.Title??"暂无音乐";_artist.Text=t?.Artist??"打开播放器，开始播放喜欢的歌";
        _albumName.Text=t==null?"":string.IsNullOrWhiteSpace(t.Album)?"未知专辑":t.Album;
        _albumName.Visibility=t==null?Visibility.Collapsed:Visibility.Visible;
        ToolTipService.SetToolTip(_title,t?.Title);ToolTipService.SetToolTip(_artist,t?.Artist);ToolTipService.SetToolTip(_albumName,t?.Album);
        RenderArtwork(t);UpdatePlayback();if(!keepTextPreview)RenderLyrics();
    }
    private readonly ScrollViewer _lyricsMessage=new()
    {
        Visibility=Visibility.Collapsed,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalContentAlignment=HorizontalAlignment.Stretch,
        VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(12)
    };

    private int _artworkRevision;
    private byte[]? _artworkBytes;
    internal async void RenderArtwork(Track? t)
    {
        ApplyGlow();
        if(ReferenceEquals(_artworkBytes,t?.Cover))return;
        _artworkBytes=t?.Cover;
        var revision=++_artworkRevision;_cover.Source=null;
        if(t?.Cover is not {} bytes)return;
        try
        {
            var bitmap=await AlbumArtwork.Load(bytes,124);
            if(revision==_artworkRevision)_cover.Source=bitmap;
        }
        catch(Exception ex){App.Log("music cover",ex);}
    }

    internal void ApplyGlow(){_atmosphere.Refresh();UpdateProgressColor();foreach(var row in _timedRows.Values)row.ApplyFonts();_titleMarquee.SetEnabled(true);foreach(var button in new[]{_previous,_play,_next,_lyricsSlower,_lyricsFaster,_moreButton,_lyricSourceButton})Ui.CoverButtonHover(button);_play.Background=Ui.CoverBrush(20,Root.ActualTheme);_spectrum.Visibility=App.Instance.Prefs.Spectrum?Visibility.Visible:Visibility.Collapsed;}
    private void UpdateProgressColor()
    {
        var track=App.Instance.Track;
        Windows.UI.Color Color(Windows.UI.Color sample)
        {
            var (r,g,b)=AlbumLightColor.Soften(sample.R,sample.G,sample.B,false,App.Instance.Prefs.CoverSaturation);
            var gain=Root.ActualTheme==ElementTheme.Light?.85:1.12;
            return Windows.UI.Color.FromArgb(255,(byte)Math.Min(255,r*gain),(byte)Math.Min(255,g*gain),(byte)Math.Min(255,b*gain));
        }
        _progressColor.GradientStops[0].Color=Color(track?.Accent??ColorHelper.FromArgb(255,137,153,217));
        _progressColor.GradientStops[1].Color=Color(track?.SecondaryAccent??ColorHelper.FromArgb(255,166,148,221));
    }
    internal void UpdatePlayback(){var a=App.Instance;_atmosphere.SetPlayback(a.Track?.Playing==true);var controls=a.Track?.Controls;_play.IsEnabled=controls?.Toggle==true;_previous.IsEnabled=controls?.Previous==true;_next.IsEnabled=controls?.Next==true;_seek.IsEnabled=CanSeek(a.Track);var lyricsProvider=OnlineLyricCatalog.SourceName(a.LyricsStatus);
        var unsaved=a.Lyrics.Pending(a.Track?.Key)!=null;
        _mediaNotice.Text=a.SettingsUnsaved?"设置暂未保存，重启后可能丢失。":unsaved&&string.IsNullOrWhiteSpace(a.MediaStatus)?
            "歌词尚未保存，退出前可重试。仅暂存最近 4 首。":a.MediaStatus;
        _mediaNotice.Visibility=string.IsNullOrWhiteSpace(_mediaNotice.Text)?Visibility.Collapsed:Visibility.Visible;
        var lyricLabel=a.LyricsStatus.StartsWith("文本预览",StringComparison.Ordinal)?"歌词预览":
            a.Lines.Count==0&&CanRetry(a.LyricsStatus)?"歌词加载失败":
            lyricsProvider!=null?lyricsProvider+" 歌词":MediaLabels.Lyrics(a.LyricsStatus,a.Lines.Count>0);
        _retrySave.Visibility=unsaved||a.SettingsUnsaved?Visibility.Visible:Visibility.Collapsed;
        _status.Text=$"{a.Media.PlayerName(a.Track?.Source)} · {lyricLabel}";_lyricSourceButton.IsEnabled=a.Track!=null;
        var translationSources=a.Lines.Select(line=>line.TranslationSource).Where(source=>!string.IsNullOrWhiteSpace(source))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var translationSource=string.Join("、",translationSources);
        ToolTipService.SetToolTip(_lyricSourceButton,string.Join("\n",new[]{_status.Text,
            translationSource.Length==0?null:$"译文来源 · {translationSource}",a.MediaStatus,
            lyricLabel=="歌词预览"?a.LyricsStatus:null,
            a.Track==null?null:"点击选择本曲歌词版本"}.Where(s=>!string.IsNullOrWhiteSpace(s))));var timed=a.Track!=null&&a.Lines.Any(line=>double.IsFinite(line.Seconds));_lyricsSlower.IsEnabled=timed&&a.CurrentLyricsOffset>-60;_lyricsFaster.IsEnabled=timed&&a.CurrentLyricsOffset<60;_status.MaxLines=1;_status.TextTrimming=TextTrimming.CharacterEllipsis;if(_play.Content is FontIcon icon)icon.Glyph=App.Instance.Track?.Playing==true?"\uE769":"\uE768";}
    private static bool CanRetry(string status)=>status is LyricsService.SourcesTemporarilyUnavailable or LyricsService.LoadFailure;

    private FrameworkElement LyricsMessage(App app)
    {
        if(app.Track is not {} track)return Ui.StateMessage("\uE8D6","暂无正在播放的音乐","打开播放器，选择一首歌");
        var status=app.LyricsStatus;
        if(track.Kind==PlaybackKind.Video||track.BrowserSite==BrowserMediaSite.Video)
            return Ui.StateMessage("\uE714","视频播放中");
        if(status.StartsWith("纯音乐",StringComparison.Ordinal))return Ui.StateMessage("\uE8D6","纯音乐");
        if(status==LyricsService.AwaitingDuration)
            return Ui.StateMessage("\uE823","正在确认歌曲时长","获取时长后会自动匹配歌词");
        if(status.StartsWith("暂时无法确认音乐网站",StringComparison.Ordinal))
            return Ui.StateMessage("\uE774","暂时无法确认音乐网站","切回播放音乐的标签页后会重试");
        if(status.StartsWith("正在",StringComparison.Ordinal)||app.LyricsMatching)
        {
            var stack=Ui.Stack(20);
            stack.Tag="lyrics-loading";stack.VerticalAlignment=VerticalAlignment.Center;
            stack.HorizontalAlignment=HorizontalAlignment.Center;
            var label=Ui.StatusText(status.StartsWith("正在确认发声",StringComparison.Ordinal)?"正在确认音乐网站…":
                status.Contains("重试")?"歌词来源暂未响应，正在重试…":status.StartsWith("正在",StringComparison.Ordinal)?status:"正在匹配歌词…");
            label.TextAlignment=TextAlignment.Center;
            stack.Children.Add(label);
            if(!AccessibilityMode.HighContrast)
            {
                var preview=Ui.PlaceholderLines(162,224,188);
                preview.HorizontalAlignment=HorizontalAlignment.Center;
                foreach(FrameworkElement bar in preview.Children)bar.HorizontalAlignment=HorizontalAlignment.Center;
                Ui.PulsePreview(preview);
                stack.Children.Add(preview);
            }
            return stack;
        }
        var retry=CanRetry(status);
        var title=status switch
        {
            LyricsService.SourcesTemporarilyUnavailable=>"歌词来源暂未响应",
            LyricsService.LoadFailure=>status,
            _ when status.StartsWith("自动匹配已关闭",StringComparison.Ordinal)=>"自动匹配已关闭",
            _ when status.StartsWith("歌词版本不匹配",StringComparison.Ordinal)=>"歌词版本不匹配",
            _ when status.StartsWith("已锁定",StringComparison.Ordinal)=>"已锁定歌词",
            _ when status.StartsWith("歌词已清空",StringComparison.Ordinal)=>"歌词已清空",
            _=>"没有找到匹配的歌词"
        };
        var panel=Ui.StateMessage(retry?"\uE7BA":"\uE721",title,
            retry?"可以重试，或从其他来源选择歌词":"可以手动选词，也可以导入 LRC 或 TTML 文件");
        var actions=Ui.Row(8);
        actions.Margin=new Thickness(0,8,0,0);actions.HorizontalAlignment=HorizontalAlignment.Center;
        if(retry)
        {
            var again=new Button{Content="重试",MinWidth=70};
            Ui.CommandFeedback(again);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(again,"重新加载歌词");
            again.Click+=async(_,_)=>
            {
                if(!again.IsLoaded||app.Exiting||app.Track?.Key!=track.Key||app.WaitingForLyrics||!CanRetry(app.LyricsStatus))return;
                again.IsEnabled=false;
                await app.LoadLyrics();
            };
            actions.Children.Add(again);
        }
        var choose=new Button{Content="选择或导入歌词"};
        Ui.CommandFeedback(choose);
        choose.Click+=(_,_)=>{if(choose.IsLoaded&&app.Track?.Key==track.Key)app.OpenLyricLibrary(true,true);};
        actions.Children.Add(choose);panel.Children.Add(actions);
        return panel;
    }

    internal void InvalidateLyrics()
    {
        if(IsOpen)RenderLyrics();
        else _lyricsDirty=true;
    }
    internal void RenderLyrics()
    {
        var app=App.Instance;
        UpdatePlayback();if(!IsOpen){_lyricsDirty=true;return;}_lyricsDirty=false;_active=-2;_needsCenter=true;
        _lyricsHost.SetFontSize(app.Prefs.LyricsFontSize);
        _lyrics.Spacing=Math.Clamp(app.Prefs.LyricsFontSize*.5,9,18);
        _lyricsHost.ClearHdr();
        _titleRow.Clear();
        _titleTimeline=app.Track is {} song&&app.Lines.Count!=0?new(app.Lines,song.Title,song.Artist,song.Album):null;
        _lyricsHost.ResetScroll();_lyrics.Children.Clear();_lineViews.Clear();_timedRows.Clear();_countdowns.Clear();
        _visibleCountdown=null;_karaokeRow=-1;_focusedKaraoke=-1;
        var empty=app.Track==null||app.Lines.Count==0;
        var hadMessage=_lyricsMessage.Visibility==Visibility.Visible;
        _lyricsMessage.Visibility=empty?Visibility.Visible:Visibility.Collapsed;
        _lyricsHost.Visibility=empty?Visibility.Collapsed:Visibility.Visible;
        _lyricsMessage.Content=empty?LyricsMessage(app):null;
        if(empty)
        {
            _lyricsMessage.ChangeView(null,0,null,true);
            Ui.RevealContent(_lyricsMessage,hadMessage&&!app.LyricsMatching);
            return;
        }
        var cues=TimedLyrics.Cues(app.Lines).ToDictionary(c=>c.NextIndex);
        for(var i=0;i<app.Lines.Count;i++)
        {
            var line=app.Lines[i];
            if(cues.TryGetValue(i,out var cue))
            {
                var countdown=new LyricCountdownView(cue.VocalEnd==null){Visibility=Visibility.Collapsed};
                _countdowns.Add((cue,countdown));_lyrics.Children.Add(countdown);
            }
            FrameworkElement visual;
            if(app.Prefs.KaraokeHighlight&&line.Words is {} words&&LyricMatchScore.HasWordTiming(line))
            {
                var karaoke=new KaraokeLyricLine(words,app.Prefs.LyricsFontSize);
                _timedRows.Add(i,karaoke);
                visual=karaoke;
            }
            else
            {
                var text=Ui.Text(line.Text,app.Prefs.LyricsFontSize);
                text.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
                visual=text;
            }
            if(!string.IsNullOrWhiteSpace(line.Translation))
            {
                var withTranslation=Ui.Stack(4);
                withTranslation.Children.Add(visual);
                var translated=Ui.Text(line.Translation,Math.Max(13,app.Prefs.LyricsFontSize*.60),.92);
                if(visual is KaraokeLyricLine)translated.Opacity=1;
                translated.FontWeight=Microsoft.UI.Text.FontWeights.Medium;
                withTranslation.Children.Add(translated);
                visual=withTranslation;
            }
            _lyrics.Children.Add(visual);_lineViews.Add(visual);
        }
        _countdowns.Sort((left,right)=>left.Cue.NextStart.CompareTo(right.Cue.NextStart));
        DispatcherQueue.TryEnqueue(UpdatePosition);
    }

    private LyricCountdownView? UpdateCountdown(double position,double offset,double duration)
    {
        var low=0;var high=_countdowns.Count;
        while(low<high)
        {
            var middle=(low+high)/2;
            if(_countdowns[middle].Cue.NextStart<=position+offset)low=middle+1;
            else high=middle;
        }
        LyricCountdownView? next=null;
        if(low<_countdowns.Count&&_countdowns[low].Cue.Progress(position,offset,duration) is {} progress)
        {
            next=_countdowns[low].View;next.SetProgress(progress);
        }
        if(!ReferenceEquals(next,_visibleCountdown))
        {
            if(_visibleCountdown!=null){_visibleCountdown.ClearHdr();_visibleCountdown.Opacity=0;_visibleCountdown.Visibility=Visibility.Collapsed;}
            if(next!=null)next.Visibility=Visibility.Visible;
            _visibleCountdown=next;_needsCenter=true;
            if(!_countdownLayoutPending)_countdownLayoutPending=DispatcherQueue.TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
                {
                    _countdownLayoutPending=false;
                    UpdatePosition();
                });
        }
        return next;
    }

    private void UpdateKaraoke(int index,double seconds)
    {
        if(!IsOpen)return;
        if(index!=_karaokeRow)
        {
            if(_timedRows.TryGetValue(_karaokeRow,out var previous))previous.SetPosition(null);
            _karaokeRow=index;
        }
        if(_timedRows.TryGetValue(index,out var active))
        {
            active.SetNeighborOpacity(NeighborOpacity);
            active.SetPosition(seconds);
        }
    }

    internal void UpdatePosition()
    {
        var a=App.Instance;var t=a.Track;if(t==null){_titleRow.Clear();_lyricsHost.ClearHdr();_updating=true;_seek.IsEnabled=false;_seek.Value=0;_updating=false;ShowTime(0,0);return;}
        var position=t.LivePosition;
        var overridePosition=_dragging||_seekPendingKey==t.Key||_keyboardSeekTarget?.TrackKey==t.Key;
        var duration=double.IsFinite(t.Duration)?Math.Max(0,t.Duration):0;
        _updating=true;if(!overridePosition){_seek.Maximum=Math.Max(1,duration);_seek.Value=Math.Clamp(position,0,duration);}
        ShowTime(overridePosition?_seek.Value:position,duration);_updating=false;
        var timed=a.Lines.Any(line=>double.IsFinite(line.Seconds));
        var viewport=_scroll.ViewportHeight;
        var contentWidth=_scroll.ViewportWidth;
        if(contentWidth>0&&(!double.IsFinite(_lyrics.Width)||Math.Abs(_lyrics.Width-contentWidth)>.5)){_lyrics.Width=contentWidth;_needsCenter=true;}
        var anchor=LyricLayout.ForFont(a.Prefs.LyricsFontSize).FocusTop;
        var top=timed?anchor:Math.Max(24,viewport*.24+8);
        var bottom=timed?Math.Max(16,viewport-anchor):Math.Max(24,viewport*.24+8);
        if(Math.Abs(_lyrics.Padding.Top-top)>.5||Math.Abs(_lyrics.Padding.Bottom-bottom)>.5)
        {_lyrics.Padding=new Thickness(12,top,8,bottom);_needsCenter=true;}
        var offset=a.CurrentLyricsOffset;
        var index=Lrc.Active(a.Lines,position+offset);
        if(IsOpen&&t.Playing&&a.Prefs.KaraokeHighlight)
        {
            var progress=a.Lines.Count==0?SongTitleRow.WithoutLyrics(t,a.WaitingForLyrics)
                :_titleTimeline?.IntroProgress(position,offset,duration);
            if(progress.HasValue)
            {
                var dark=Root.ActualTheme==ElementTheme.Dark;
                var titleInk=dark?Colors.White:Colors.Black;
                if(!_titleSung.Color.Equals(titleInk))
                {
                    _titleSung.Color=titleInk;
                    _titlePending.Color=ColorHelper.FromArgb(158,titleInk.R,titleInk.G,titleInk.B);
                }
            }
            _titleRow.Update(progress,_titlePending,this);
        }
        else _titleRow.Clear();
        var priorCue=_visibleCountdown;
        var cue=UpdateCountdown(position,offset,t.Duration);
        UpdateKaraoke(cue==null?index:-1,position+offset);
        var smoothFollow=_active>=0&&index==_active+1;
        if(index!=_active||!ReferenceEquals(cue,priorCue))
        {
            var hadFocus=_active!=-2;
            _active=index;_needsCenter=true;
            ApplyLyricFocus(index,timed,cue!=null,hadFocus&&Ui.MotionEnabled);
        }
        FrameworkElement? focus=cue;
        if(focus==null&&index>=0&&index<_lineViews.Count)focus=_lineViews[index];
        if(timed&&_needsCenter&&IsOpen&&!_countdownLayoutPending&&focus is {ActualHeight:>0}&&viewport>0)
        {
            var point=focus.TransformToVisual(_lyrics).TransformPoint(new());
            var target=Math.Clamp(point.Y-anchor,0,_scroll.ScrollableHeight);
            _lyricsHost.SetFocusSpan(point.Y-target,focus.ActualHeight);
            if(_lyricsHost.ScrollTo(target,a.Prefs.Animations&&smoothFollow)||Math.Abs(_scroll.VerticalOffset-target)<1)_needsCenter=false;
        }
        var white=IsOpen&&timed&&focus!=null?LyricDisplay.White(this):0;
        FrameworkElement? ink=null;
        if(cue!=null)
        {
            if(white>0)ink=cue.FilledDots();
            else cue.ClearHdr();
        }
        else if(white>0)
        {
            var original=focus is StackPanel pair?pair.Children[0]:focus;
            ink=original is KaraokeLyricLine words?words.SungMask():original as TextBlock;
        }
        else if(_timedRows.TryGetValue(index,out var inactive))inactive.ClearMask();
        _lyricsHost.Highlight(ink,white);
    }
    private double NeighborOpacity=>_allLyrics?.78:Root.ActualTheme==ElementTheme.Light?.54:.61;

    private void ApplyLyricFocus(int index,bool timed,bool countdown,bool animate)
    {
        var neighbor=NeighborOpacity;
        var nextKaraoke=timed&&!countdown&&_timedRows.ContainsKey(index)?index:-1;
        if(nextKaraoke>=0)_timedRows[nextKaraoke].SetNeighborOpacity(neighbor);
        for(var i=0;i<_lineViews.Count;i++)
        {
            var row=_lineViews[i];
            double opacity;
            if(!timed)opacity=.82;
            else if(i==index&&!countdown)opacity=1;
            else if(_allLyrics)opacity=.78;
            else
            {
                var distance=Math.Clamp(Math.Abs(i-Math.Max(0,index)),1,4);
                opacity=neighbor-(distance-1)*.065;
            }
            // Pending ink already carries the neighbor alpha. Handoff in one frame
            // to avoid multiplying that alpha by a second row fade on each new line.
            if(row is StackPanel pair&&pair.Children.Count==2&&pair.Children[0] is KaraokeLyricLine lyric)
            {
                Ui.Fade(pair.Children[1],.92*opacity,animate,.28);
                Ui.Fade(lyric,opacity,animate&&i!=nextKaraoke&&i!=_focusedKaraoke,.52);
            }
            else Ui.Fade(row,opacity,animate&&i!=nextKaraoke&&i!=_focusedKaraoke,.52);
            row.Visibility=Visibility.Visible;
        }
        _focusedKaraoke=nextKaraoke;
    }

    private (Windows.UI.Color Sample,bool Dark,double Saturation)? _spectrumPalette;
    private Windows.UI.Color _spectrumInk;
    internal void UpdateSpectrum(float[]? levels=null)
    {
        if(!IsOpen||!App.Instance.Prefs.Spectrum)return;
        var dark=Root.ActualTheme==ElementTheme.Dark;
        var sample=App.Instance.Track?.Accent??Ui.Teal;
        var opacity=dark?.60:.70;
        if(Math.Abs(_spectrum.Opacity-opacity)>.00001)_spectrum.Opacity=opacity;
        var palette=(sample,dark,(double)App.Instance.Prefs.CoverSaturation);
        if(_spectrumPalette!=palette)
        {
            _spectrumPalette=palette;
            _spectrumInk=SpectrumInk(sample,dark,App.Instance.Prefs.CoverSaturation);
        }
        var playing=App.Instance.Track?.Playing==true;
        _spectrum.Update(levels??(playing?App.Instance.Spectrum.DisplayLevels():[]),playing,App.Instance.Prefs.ExpandedResponse,_spectrumInk);
    }
    private static Windows.UI.Color SpectrumInk(Windows.UI.Color sample,bool dark,double saturation)
    {
        var (r,g,b)=AlbumLightColor.Soften(sample.R,sample.G,sample.B,!dark,saturation);
        if(dark)
        {
            // Keep short bars visible over mid-gray acrylic without changing their album hue.
            static byte Glow(byte channel)=>(byte)Math.Round(channel+(255-channel)*.14);
            (r,g,b)=(Glow(r),Glow(g),Glow(b));
        }
        else
        {
            // Pastel album colors need a little more ink against light glass.
            static byte Ink(byte channel)=>(byte)Math.Round(channel*.84);
            (r,g,b)=(Ink(r),Ink(g),Ink(b));
        }
        return ColorHelper.FromArgb(255,r,g,b);
    }
}
