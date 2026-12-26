using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
namespace LumiBar;
internal sealed class HoverPreviewWindow:SurfaceWindow
{
    internal const int WeatherWidth=264;
    internal const int WeatherHeight=160;
    private readonly bool _layoutInspection=Environment.GetCommandLineArgs().Contains("--inspect-hover-layout");
    private readonly bool _music;private readonly AlbumAtmosphere? _album;private readonly WeatherAtmosphere? _weather;private readonly Grid _weatherHost=new(){Width=240,Height=180,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(-50,-30,0,0)};private int _request,_renderRevision;
    internal HoverPreviewWindow(bool music):base(music?$"{Brand.Name} · 音乐速览":$"{Brand.Name} · 天气速览")
    {
        _music=music;KeepOpen=true;
        Body.Padding=music?new Thickness(16):new Thickness(14,16,14,16);
        Body.IsHitTestVisible=true;
        Root.PointerEntered+=(_,_)=>{++_request;if(RecoverableFade&&_owner is {} owner&&(!_music||App.Instance.Track!=null))ShowAt(owner);};
        Root.PointerExited+=(_,_)=>LeaveOwner();
        Root.ActualThemeChanged+=(_,_)=>{if(IsOpen)Render();};
        SurfaceVisibilityChanged+=open=>{if(!open){++_request;++_renderRevision;}};
        var h=WinRT.Interop.WindowNative.GetWindowHandle(this);Native.SetWindowLong(h,-20,(nint)((long)Native.GetWindowLong(h,-20)|0x08000000L));
        if(music)
        {
            Body.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
            Body.RowDefinitions.Add(new(){Height=GridLength.Auto});Body.RowSpacing=8;
            _controls.HorizontalAlignment=HorizontalAlignment.Center;
            _controls.Visibility=Visibility.Collapsed;Grid.SetRow(_controls,1);Body.Children.Add(_controls);
            var previous=Ui.IconButton("\uE892","上一首",async(_,_)=>await App.Instance.PreviousTrack());
            _play=Ui.IconButton("\uE768","播放",async(_,_)=>await App.Instance.TogglePlayback());
            var next=Ui.IconButton("\uE893","下一首",async(_,_)=>await App.Instance.NextTrack());
            foreach(var button in new[]{previous,_play,next}){button.Width=36;button.Height=36;button.CornerRadius=new CornerRadius(18);ToolTipService.SetToolTip(button,null);_controls.Children.Add(button);}
            _play.Background=Ui.Brush(ColorHelper.FromArgb(35,175,169,205));
        }
        if(music){_album=new AlbumAtmosphere(true);LightHost.Children.Add(_album);SurfaceVisibilityChanged+=open=>_album.SetActive(open);}else{LightHost.Children.Add(_weatherHost);_weather=new WeatherAtmosphere(_weatherHost);SurfaceVisibilityChanged+=open=>_weather.SetActive(open);}
    }
    private CapsuleWindow? _owner;
    private bool _musicControls; private long _recoverUntil,_outsideSince,_lastPointerCheck; private bool RecoverableFade=>Environment.TickCount64<_recoverUntil;
    private Grid? _musicInfo;
    private readonly StackPanel _controls=Ui.Row(12);
    private Button? _play;
    protected override int ExitDurationMs=>120;
    private const int LeaveDelayMs=350;
    internal async void Request(CapsuleWindow owner)
    {
        if(App.Instance.Exiting)return;
        try
        {
            var request=++_request;
            if(RecoverableFade&&_owner==owner){ShowAt(owner);return;}
            if(IsOpen&&_owner==owner){if(_musicControls!=(_music&&owner.IsLite))ShowAt(owner);return;}
            await Task.Delay(320);
            if(!App.Instance.Exiting&&request==_request&&owner.WantsHover&&Native.PointerWithin(owner))ShowAt(owner);
        }
        catch(Exception ex){App.Log("hover-request",ex);}
    }
    internal async void LeaveOwner()
    {
        if(_layoutInspection||App.Instance.Exiting)return;
        try
        {
            var request=++_request;
            if(!IsOpen)return;
            await Task.Delay(LeaveDelayMs);
            if(!App.Instance.Exiting&&request==_request&&!PointerWithinPreviewOrOwner())BeginLeave();
        }
        catch(Exception ex){App.Log("hover-leave",ex);}
    }
    private bool PointerWithinPreviewOrOwner()=>Native.PointerWithin(this)||_owner is {IsOpen:true} owner&&Native.PointerWithin(owner);
    private void BeginLeave(){_outsideSince=0;_recoverUntil=Ui.MotionEnabled?Environment.TickCount64+140:0;HideSurface();}
    internal void CheckPointer()
    {
        if(_layoutInspection)return;
        if(!IsOpen){_outsideSince=0;return;}
        var now=Environment.TickCount64;if(now-_lastPointerCheck<50)return;_lastPointerCheck=now;
        // Crossing native windows can omit PointerExited. Use physical bounds
        // only while a preview is open, with the same grace as normal events.
        if(PointerWithinPreviewOrOwner()){_outsideSince=0;return;}
        if(_outsideSince==0)_outsideSince=now;
        else if(now-_outsideSince>=LeaveDelayMs)BeginLeave();
    }
    internal void OwnerModeChanged(CapsuleWindow owner){if(_music&&!owner.IsLite){Cancel();return;}if(IsOpen&&_owner==owner)ShowAt(owner);}
    private void ShowAt(CapsuleWindow owner)
    {
        if(App.Instance.Exiting)return;
        try{ShowAtCore(owner);}
        catch(Exception ex){App.Log("hover-show",ex);Cancel();}
    }
    private void ShowAtCore(CapsuleWindow owner)
    {
        if((_music&&!owner.IsLite)||(_music?App.Instance.MusicWindow.IsOpen:App.Instance.WeatherWindow.IsOpen)){Cancel();return;}
        var handle=WinRT.Interop.WindowNative.GetWindowHandle(owner);
        if(!Native.GetWindowRect(handle,out var rect))return;
        var display=Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(owner.AppWindow.Id,Microsoft.UI.Windowing.DisplayAreaFallback.Primary);
        var work=display.WorkArea;
        var scale=Native.GetDpiForWindow(handle)/96d;if(scale<=0)scale=1;
        var width=_music?300:WeatherWidth;var height=_music?(owner.IsLite?164:124):WeatherHeight;
        width+=PopupShadow.Gutter*2;height+=PopupShadow.Gutter*2;
        var gutter=(int)Math.Round(CapsuleGeometry.Gutter*scale);
        var slot=HoverPlacement.Place(new(work.X,work.Y,work.X+work.Width,work.Y+work.Height),
            new(rect.Left+gutter,rect.Top+gutter,rect.Right-gutter,rect.Bottom-gutter),
            (int)(width*scale),(int)(height*scale),(int)Math.Round((8-PopupShadow.Gutter)*scale));
        _recoverUntil=0;_outsideSince=0;_owner=owner;_musicControls=_music&&owner.IsLite;
        Root.RequestedTheme=owner.Root.RequestedTheme;(SystemBackdrop as GlassBackdrop)?.Refresh();
        var hwnd=WinRT.Interop.WindowNative.GetWindowHandle(this);
        Native.SetWindowPos(hwnd,(nint)(-1),slot.Left,slot.Top,slot.Right-slot.Left,slot.Bottom-slot.Top,0x10);
        if(!Render())return;
        var other=_music?App.Instance.WeatherHover:App.Instance.MusicHover;
        other?.Cancel(immediate:true);
        if(!IsOpen)ShowSurface(false);
    }
    internal void Cancel(bool immediate=false)
    {
        ++_request;++_renderRevision;_recoverUntil=0;_outsideSince=0;
        if(immediate)HideImmediately();
        else HideSurface();
    }
    internal bool Render()
    {
        if(App.Instance.Exiting)return false;
        if(_music&&App.Instance.Track==null){Cancel();return false;}
        var revision=++_renderRevision;
        if(!_music)Body.Children.Clear();var a=App.Instance;
        if(_music){var t=a.Track!;foreach(var button in _controls.Children.OfType<Button>())Ui.CoverButtonHover(button);_play!.Background=Ui.CoverBrush(20,Root.ActualTheme);_controls.Visibility=_musicControls?Visibility.Visible:Visibility.Collapsed;_controls.Children.OfType<Button>().ElementAt(0).IsEnabled=t.Controls?.Previous==true;_controls.Children.OfType<Button>().ElementAt(2).IsEnabled=t.Controls?.Next==true;_play!.IsEnabled=t.Controls?.Toggle==true;if(_play.Content is FontIcon playIcon)playIcon.Glyph=t.Playing?"\uE769":"\uE768";Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_play,t.Playing?"暂停":"播放");if(_musicInfo!=null)Body.Children.Remove(_musicInfo);_album!.Refresh();var row=new Grid{ColumnSpacing=13};row.ColumnDefinitions.Add(new(){Width=new GridLength(62)});row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});var image=new Image{Stretch=Stretch.UniformToFill,Width=62,Height=62};var art=new Border{Child=Ui.ArtworkHost(image),CornerRadius=new CornerRadius(12),Width=62,Height=62};Ui.ClipRounded(art,12);row.Children.Add(art);var names=Ui.Stack(5);names.VerticalAlignment=VerticalAlignment.Center;var title=Ui.Text(t.Title,16);title.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;title.MaxLines=1;title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;names.Children.Add(title);var artist=Ui.Text(t.Artist,12,.8);artist.TextTrimming=TextTrimming.CharacterEllipsis;artist.MaxLines=1;artist.TextWrapping=TextWrapping.NoWrap;names.Children.Add(artist);var album=Ui.Text(string.IsNullOrWhiteSpace(t.Album)?"未知专辑":t.Album,11,.7);album.TextTrimming=TextTrimming.CharacterEllipsis;album.MaxLines=1;album.TextWrapping=TextWrapping.NoWrap;names.Children.Add(album);Grid.SetColumn(names,1);row.Children.Add(names);ToolTipService.SetToolTip(row,string.Join(" · ",new[]{t.Title,t.Artist,t.Album}.Where(value=>!string.IsNullOrWhiteSpace(value))));_musicInfo=row;Body.Children.Add(row);if(t.Cover is {Length:>0} bytes)_=DecodeCover(bytes,image,t.Key,revision);}
        else
        {
            var f=a.Forecast;
            if(f==null)
            {
                var loading=Ui.Stack(6);
                loading.VerticalAlignment=VerticalAlignment.Center;
                var title=Ui.Text(a.Prefs.City?.Name??"选择城市",15);
                title.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
                title.TextAlignment=TextAlignment.Center;
                var status=Ui.Text(a.WeatherStatus,12,.75);
                status.TextAlignment=TextAlignment.Center;
                loading.Children.Add(title);
                loading.Children.Add(status);
                Body.Children.Add(loading);
                return true;
            }

            _weather!.Update(f.Code,f.IsDay,a.Prefs.Animations);
            var content=Ui.Stack(11);
            content.VerticalAlignment=VerticalAlignment.Center;
            var top=new Grid{ColumnSpacing=7,HorizontalAlignment=HorizontalAlignment.Center,Height=38};
            top.ColumnDefinitions.Add(new(){Width=new GridLength(30)});
            for(var i=0;i<3;i++)top.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            top.Children.Add(new WeatherGlyph(f.Code,f.IsDay,30){VerticalAlignment=VerticalAlignment.Center});
            var city=Ui.Text(a.Prefs.City?.Name??"天气",15);
            city.TextTrimming=TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(city,a.Prefs.City?.DisplayName??city.Text);
            city.TextWrapping=TextWrapping.NoWrap;
            city.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
            city.VerticalAlignment=VerticalAlignment.Center;
            Grid.SetColumn(city,1);
            top.Children.Add(city);
            var condition=Ui.Text(f.ConditionText??WeatherNames.Describe(f.Code),11,.75);
            condition.MaxWidth=54;
            condition.TextTrimming=TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(condition,condition.Text);
            condition.TextWrapping=TextWrapping.NoWrap;
            condition.VerticalAlignment=VerticalAlignment.Center;
            Grid.SetColumn(condition,2);
            top.Children.Add(condition);
            var temp=Ui.Tabular(Ui.Text(a.Temperature(f.Temperature)+(a.Prefs.Fahrenheit?"F":"C"),24));
            temp.TextWrapping=TextWrapping.NoWrap;
            temp.FontWeight=Microsoft.UI.Text.FontWeights.Medium;
            temp.VerticalAlignment=VerticalAlignment.Center;
            var unconstrained=new Windows.Foundation.Size(double.PositiveInfinity,38);
            temp.Measure(unconstrained);
            condition.Measure(unconstrained);
            city.MaxWidth=Math.Max(24,WeatherWidth-28-30-21-temp.DesiredSize.Width-condition.DesiredSize.Width);
            Grid.SetColumn(temp,3);
            top.Children.Add(temp);
            content.Children.Add(top);

            FrameworkElement Symbol(string geometry)
            {
                var path=Ui.SymbolPath(geometry);
                path.StrokeThickness=1.6;
                path.StrokeLineJoin=PenLineJoin.Round;
                path.StrokeStartLineCap=path.StrokeEndLineCap=PenLineCap.Round;
                path.Stroke=AccentTheme.ReadableInk(Root.ActualTheme==ElementTheme.Dark);
                return new Viewbox{Child=path,Width=13,Height=13,VerticalAlignment=VerticalAlignment.Center};
            }

            Grid Metric(string title,string value,string note,FrameworkElement icon,uint? dotColor=null)
            {
                var cell=new Grid{RowSpacing=3};
                cell.RowDefinitions.Add(new(){Height=new GridLength(18)});
                cell.RowDefinitions.Add(new(){Height=new GridLength(31)});
                cell.RowDefinitions.Add(new(){Height=new GridLength(17)});
                var head=Ui.Row(4);
                head.HorizontalAlignment=HorizontalAlignment.Center;
                head.Children.Add(icon);
                head.Children.Add(Ui.Text(title,11,.8));
                cell.Children.Add(head);
                var number=Ui.Tabular(Ui.Text(value,22));
                number.TextWrapping=TextWrapping.NoWrap;
                number.LineHeight=29;
                number.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
                number.FontWeight=Microsoft.UI.Text.FontWeights.Medium;
                number.HorizontalAlignment=HorizontalAlignment.Center;
                Grid.SetRow(number,1);
                cell.Children.Add(number);
                var caption=Ui.Row(4);
                caption.HorizontalAlignment=HorizontalAlignment.Center;
                if(dotColor is {} rgb)
                    caption.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse{Width=5,Height=5,VerticalAlignment=VerticalAlignment.Center,Fill=Ui.Brush(AccentTheme.Color(rgb))});
                var label=Ui.Text(note,10,.75);
                label.TextTrimming=TextTrimming.CharacterEllipsis;
                label.TextWrapping=TextWrapping.NoWrap;
                label.MaxWidth=68;
                ToolTipService.SetToolTip(cell,$"{title} · {value} · {note}");
                caption.Children.Add(label);
                Grid.SetRow(caption,2);
                cell.Children.Add(caption);
                return cell;
            }

            var metrics=new Grid{ColumnSpacing=6};
            for(var i=0;i<3;i++)metrics.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            var feels=Metric("体感",a.Temperature(f.FeelsLike),"当前",Symbol("M9,3 C9,0 15,0 15,3 L15,14 A5,5 0 1 1 9,14 Z M12,7 L12,17"));
            var rain=Metric("降水",f.Rain is {} rainPercent?$"{rainPercent:0}%":"—","未来 1 小时",Symbol(Ui.WaterDropGeometry));
            var aqiDot=f.Aqi switch{null=>(uint?)null,<=50=>0x25875Bu,
                <=100=>Root.ActualTheme==ElementTheme.Dark?0xFBBF24u:0xD7B943u,
                <=150=>0xE78638u,<=200=>0xDD575Cu,<=300=>0x9C60AEu,_=>0x962F60u};
            var air=Metric("空气",f.Aqi?.ToString("0")??"—",WeatherAir.Caption(f),Symbol("M3,15 C2,7 8,3 20,2 C20,13 15,20 7,18 M4,20 L16,7"),aqiDot);
            metrics.Children.Add(feels);
            Grid.SetColumn(rain,1);metrics.Children.Add(rain);
            Grid.SetColumn(air,2);metrics.Children.Add(air);
            content.Children.Add(metrics);
            Body.Children.Add(content);
        }
        return true;
    }
    private async Task DecodeCover(byte[] bytes,Image target,string key,int revision)
    {
        var bitmap=await AlbumArtwork.Load(bytes,124);
        if(revision==_renderRevision&&App.Instance.Track?.Key==key)target.Source=bitmap;
    }
}
