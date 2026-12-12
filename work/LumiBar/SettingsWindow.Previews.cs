using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;

namespace LumiBar;

internal sealed partial class SettingsWindow
{
    private readonly SolidColorBrush _previewGlass=new();
    private readonly Dictionary<bool,IndependentCapsulePreview> _independentPreviews=[];
    private bool _previewLifecycleReady;

    internal void RefreshPreviewGlass()
    {
        var light=Root.ActualTheme!=ElementTheme.Dark;
        var wash=GlassDensity.WashOpacity(App.Instance.Prefs.GlassOpacity,light);
        var baseline=light?.49:.46;
        var alpha=(byte)Math.Round(255*(baseline+wash*(1-baseline)));
        _previewGlass.Color=light?ColorHelper.FromArgb(alpha,255,255,255):ColorHelper.FromArgb(alpha,30,43,68);
    }

    private FrameworkElement GetIndependentPreview(bool weather)
    {
        if(!_previewLifecycleReady)
        {
            _previewLifecycleReady=true;
            SurfaceVisibilityChanged+=_=>UpdateIndependentPreviewActivity();
            AppWindow.Changed+=(_,_)=>UpdateIndependentPreviewActivity();
        }
        if(!_independentPreviews.TryGetValue(weather,out var preview))
        {
            preview=new IndependentCapsulePreview(weather,_previewGlass);
            _independentPreviews.Add(weather,preview);
            preview.Root.Loaded+=(_,_)=>{RefreshIndependentPreview();UpdateIndependentPreviewActivity();};
            preview.Root.Unloaded+=(_,_)=>preview.SetActive(false);
        }
        RefreshPreviewGlass();
        preview.Refresh();
        if(preview.SourceActions!=null)_settingsTabLine.Children.Add(preview.SourceActions);
        return preview.Root;
    }
    private bool PreviewCanAnimate=>IsOpen&&AppWindow.Presenter is not OverlappedPresenter{State:OverlappedPresenterState.Minimized};
    internal bool NeedsPreviewFrames=>_selected=="音乐与歌词"&&PreviewCanAnimate&&
        _independentPreviews.TryGetValue(false,out var preview)&&preview.IsPlaying;
    private void UpdateIndependentPreviewActivity()
    {
        foreach(var preview in _independentPreviews.Values)preview.SetActive(PreviewCanAnimate&&preview.Root.IsLoaded);
    }
    private void RefreshIndependentPreview()
    {
        RefreshPreviewGlass();
        foreach(var preview in _independentPreviews.Values)if(preview.Root.IsLoaded)preview.Refresh();
        UpdateIndependentPreviewActivity();
    }
    private void UpdateIndependentPreview()
    {
        var active=PreviewCanAnimate;
        foreach(var preview in _independentPreviews.Values)
        {
            preview.SetActive(active&&preview.Root.IsLoaded);
            if(active&&preview.Root.IsLoaded)preview.Tick();
        }
    }

    // A same-window preview never creates a taskbar HWND, toggles a real flyout
    // or changes playback. Each host owns its content, clipping and light tree.
    private sealed class IndependentCapsulePreview
    {
        internal Grid Root {get;}=new(){Height=62,ColumnSpacing=7,Padding=new Thickness(6,0,6,0),
            CornerRadius=new CornerRadius(11),UseLayoutRounding=false};
        private readonly Grid _capsule=new(){Height=CapsuleGeometry.OuterHeight,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,UseLayoutRounding=false};
        private readonly Border _surface=new(){Height=CapsuleGeometry.Height,Margin=new Thickness(CapsuleGeometry.Gutter,0,CapsuleGeometry.Gutter,0),VerticalAlignment=VerticalAlignment.Center,CornerRadius=new CornerRadius(CapsuleGeometry.Radius),IsHitTestVisible=false,UseLayoutRounding=false};
        private readonly Grid _body=new(){Height=CapsuleGeometry.Height,Margin=new Thickness(CapsuleGeometry.Gutter,0,CapsuleGeometry.Gutter,0),VerticalAlignment=VerticalAlignment.Center,UseLayoutRounding=false};
        private readonly Grid _light=new(){Height=CapsuleGeometry.Height,Margin=new Thickness(CapsuleGeometry.Gutter,0,CapsuleGeometry.Gutter,0),VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false,UseLayoutRounding=false};
        private readonly MusicCapsuleContent? _music;
        private readonly WeatherCapsuleVisual? _weather;
        private readonly WeatherAtmosphere? _weatherLight;
        private readonly CapsulePreviewData? _data;
        internal bool IsPlaying=>_data?.Track?.Playing==true;
        internal StackPanel? SourceActions {get;}
        private readonly Button? _followCurrent;
        private readonly Button _fullButton,_liteButton;
        private readonly bool _isWeather;
        private bool _lite,_active=true;
        private readonly TextBlock _sampleLabel=Ui.Text("预览",12,.78);
        private byte[]? _lastArtwork;
        private (Forecast? Forecast,bool Fahrenheit,double Glow,bool Animations) _weatherStamp;
        private (string? Key,bool? Playing,string? Title,string? Artist,Windows.UI.Color? Accent,Windows.UI.Color? Secondary,
            int Width,bool Spectrum,bool CoverGlow,double Glow,double Saturation,bool Lyrics,bool Animations) _mediaStamp;
        private static readonly Forecast SampleWeather=new(12,11,2,66,12,90,35,[],[],DateTime.UnixEpoch,42,10,20,null,Source:"预览样例",IsDay:true);
        internal IndependentCapsulePreview(bool weather,SolidColorBrush glass)
        {
            _isWeather=weather;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root,weather?"天气胶囊独立预览":"音乐胶囊独立预览");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_capsule,weather?"天气预览胶囊":"音乐预览胶囊");
            Root.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            Root.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            Root.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            _sampleLabel.VerticalAlignment=VerticalAlignment.Center;
            _sampleLabel.Margin=new Thickness(8,0,0,0);
            if(weather)Root.Children.Add(_sampleLabel);
            // Match the taskbar's exact 34 DIP body, 10 DIP gutter, 17 DIP clip,
            // original noise and pixel edge renderer. No Viewbox or crop.
            var material=new Border{Background=glass,Height=CapsuleGeometry.Height,Margin=new Thickness(CapsuleGeometry.Gutter,0,CapsuleGeometry.Gutter,0),VerticalAlignment=VerticalAlignment.Center,CornerRadius=new CornerRadius(CapsuleGeometry.Radius),IsHitTestVisible=false,UseLayoutRounding=false};
            var noise=new GlassDither{Height=CapsuleGeometry.Height,Margin=new Thickness(CapsuleGeometry.Gutter,0,CapsuleGeometry.Gutter,0),VerticalAlignment=VerticalAlignment.Center,UseLayoutRounding=false,Opacity=.18};
            Ui.ClipRounded(noise,17);Ui.ClipRounded(_body,17);Ui.ClipRounded(_light,17);
            _capsule.Children.Add(material);_capsule.Children.Add(_surface);_capsule.Children.Add(_light);_capsule.Children.Add(noise);_capsule.Children.Add(_body);_capsule.Children.Add(new CapsuleEdge());
            Grid.SetColumn(_capsule,1);
            Root.Children.Add(_capsule);
            if(weather)
            {
                _weather=new();_weatherLight=new(_light,true);_body.Children.Add(_weather.View);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_weather.View,"天气预览，不打开详情");
            }
            else
            {
                _data=new();_data.Sync();_music=new(large:false,preview:_data);_body.Children.Add(_music);
                _data.Changed+=Refresh;
                // Keep the source and return action alongside the tabs. Even at 340 DIP
                // the full capsule and both mode buttons retain their taskbar scale.
                SourceActions=Ui.Row(8);
                SourceActions.VerticalAlignment=VerticalAlignment.Center;
                Grid.SetColumn(SourceActions,1);
                SourceActions.Children.Add(_sampleLabel);
                _followCurrent=SettingsButton("回到当前歌曲");
                _followCurrent.Padding=new Thickness(8,3,8,3);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_followCurrent,"回到当前歌曲");
                _followCurrent.Click+=(_,_)=>_data.FollowCurrent();
                SourceActions.Children.Add(_followCurrent);
            }
            var modes=Ui.Row(2);modes.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(modes,2);
            _fullButton=ModeButton("完整",false);_liteButton=ModeButton("精简",true);
            modes.Children.Add(_fullButton);modes.Children.Add(_liteButton);Root.Children.Add(modes);
            Root.ActualThemeChanged+=(_,_)=>Refresh();
            Refresh();SetActive(false);
        }
        private Button ModeButton(string text,bool lite)
        {
            var button=new Button{Content=text,Padding=new Thickness(7,4,7,4),MinWidth=0,MinHeight=28,FontSize=12,BorderThickness=new Thickness(0)};
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,(_isWeather?"天气":"音乐")+text+"预览");
            ToolTipService.SetToolTip(button,"仅切换预览，不改变任务栏");
            Ui.PressFeedback(button);
            button.Click+=(_,_)=>{_lite=lite;Refresh();};
            return button;
        }
        internal void SetActive(bool active)
        {
            if(_active==active)return;
            _active=active;_music?.SetActive(active);_weatherLight?.SetActive(active);
            if(active&&_weatherLight!=null)
            {
                var forecast=App.Instance.Forecast??SampleWeather;
                _weatherLight.Update(forecast.Code,forecast.IsDay,App.Instance.Prefs.Animations);
            }
        }
        internal void Refresh()
        {
            var light=Root.ActualTheme!=ElementTheme.Dark;
            Root.Background=Ui.Brush(light?ColorHelper.FromArgb(20,112,118,154):ColorHelper.FromArgb(30,15,20,41));
            _surface.Background=Ui.Brush(light?ColorHelper.FromArgb(55,240,246,255):ColorHelper.FromArgb(30,188,199,224));
            Ui.SelectionState(_fullButton,!_lite);Ui.SelectionState(_liteButton,_lite);
            if(_isWeather)
            {
                _sampleLabel.Text=App.Instance.Forecast==null?"样例":"预览";
                var forecast=App.Instance.Forecast??SampleWeather;
                _weather!.Refresh(forecast);_weather.SetLite(_lite);
                _weatherLight!.Update(forecast.Code,forecast.IsDay,App.Instance.Prefs.Animations&&_active);
                _capsule.Width=_weather.PreferredWidth(_lite)+CapsuleGeometry.Gutter*2;
                ToolTipService.SetToolTip(_capsule,App.Instance.Forecast==null?"天气样例 · 仅供预览":"当前天气 · 仅供预览");
            }
            else
            {
                _data!.Sync();
                _sampleLabel.Text=_data.IsSample?"样例":"当前歌曲预览";
                _followCurrent!.Visibility=_data.IsSample&&App.Instance.Track!=null?Visibility.Visible:Visibility.Collapsed;
                _music!.SetLite(_lite);_music.Refresh();
                _capsule.Width=(_lite?48:App.Instance.Prefs.MusicWidth)+CapsuleGeometry.Gutter*2;
                ToolTipService.SetToolTip(_capsule,_data.IsSample?"音乐样例 · 控件仅操作预览":"当前音乐 · 控件仅操作预览");
            }
        }
        internal void Tick()
        {
            if(_isWeather)
            {
                var a=App.Instance;var f=a.Forecast;
                var stamp=(f,a.Prefs.Fahrenheit,a.Prefs.Glow,a.Prefs.Animations);
                if(!_weatherStamp.Equals(stamp)){_weatherStamp=stamp;Refresh();}
            }
            else
            {
                var a=App.Instance;_data!.Sync();var t=_data.Track;
                var stamp=(t?.Key,t?.Playing,t?.Title,t?.Artist,t?.Accent,t?.SecondaryAccent,a.Prefs.MusicWidth,
                    a.Prefs.Spectrum,a.Prefs.CoverGlow,a.Prefs.Glow,a.Prefs.CoverSaturation,a.Prefs.CompactLyrics,a.Prefs.Animations);
                if(!_mediaStamp.Equals(stamp)||!ReferenceEquals(t?.Cover,_lastArtwork)){_mediaStamp=stamp;_lastArtwork=t?.Cover;Refresh();}
                _music!.UpdateSpectrum();_music.UpdateLyrics();
            }
        }
    }
}
