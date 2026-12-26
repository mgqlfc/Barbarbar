using LumiBar.Extensibility;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;
namespace LumiBar;
internal sealed partial class SettingsWindow:SurfaceWindow
{
    private readonly List<AutoSuggestBox> _fontPickers=[];
    private readonly List<(FrameworkElement Root,Func<bool> Enabled)> _dependencies=[];
    private ScrollViewer _pageScroll=null!;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _rangeSaveTimer;
    private bool _rangeSavePending;
    private int _rangeSaveRetries;
    private int _pageRevision,_pageSyncDepth;
    private Preferences? _renderedPreferences;
    private bool _diagnosticBusy,_startupChangeFailed,_weatherHealthInterrupted;
    private TextBlock? _diagnosticStatus;
    private Button? _diagnosticButton;
    private string? _diagnosticMessage,_weatherProxyDraft;
    private Action? _syncLocationSetting;
    private Button? _updateWeather;
    private TextBlock? _weatherReport;
    private CancellationTokenSource? _weatherHealthRequest;
    private readonly StackPanel _page=Ui.Stack(16),_nav=Ui.Stack(4);
    private readonly List<Button> _navButtons=[];
    private string _selected="外观";

    internal SettingsWindow():base(Brand.SettingsTitle)
    {
        var dragRegion=BuildSettingsShell();
        InitializeDesktopChrome(dragRegion);
        Root.AddHandler(UIElement.PointerPressedEvent,new Microsoft.UI.Xaml.Input.PointerEventHandler(ClearFontFocus),true);
        Render("外观");
        SurfaceVisibilityChanged+=open=>
        {
            if(open){FocusSelectedNavigation();return;}
            if(_weatherHealthRequest!=null){_weatherHealthInterrupted=true;_weatherHealthRequest.Cancel();}
            FlushPendingSettings();
        };
        Activated+=(_,e)=>{if(e.WindowActivationState==WindowActivationState.Deactivated)FlushPendingSettings();};
        Root.ActualThemeChanged+=(_,_)=>RefreshPreviewGlass();
        AppWindow.Closing+=(_,_)=>FlushPendingSettings();
    }
    internal void ShowQuickMenu(){switch(Native.TrayMenu(this)){case 1:App.Instance.OpenWeather();break;case 2:App.Instance.OpenMusic();break;case 3:App.Instance.OpenSettings();break;case 4:App.Instance.Quit();break;}}
    private Button NavigationButton(string label,string icon,string page)
    {
        var row=Ui.Row(10);
        row.Children.Add(Ui.Icon(icon,18));
        var title=Ui.Text(label,14);
        title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;title.MaxWidth=104;
        row.Children.Add(title);
        var button=new Button{Content=row,Tag=page,HorizontalAlignment=HorizontalAlignment.Stretch,
            HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(9,0,6,0),
            Height=36,CornerRadius=new CornerRadius(9),BorderThickness=new Thickness(0),UseSystemFocusVisuals=true};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,label);
        ToolTipService.SetToolTip(button,label);
        button.Click+=(_,_)=>{if(_selected!=page)Render(page);};
        Ui.PressFeedback(button);
        if(!AccessibilityMode.HighContrast)Ui.SoftAccentHover(button);
        return button;
    }
    private void Section(string title)
    {
        var text=Ui.Text(title,15);
        text.Margin=new Thickness(0,5,0,-7);
        text.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        _page.Children.Add(text);
    }
    private void Separator()=>_page.Children.Add(new Border{Height=1,Background=Ui.Brush(ColorHelper.FromArgb(25,128,128,128))});
    private bool CanCommitControl(FrameworkElement control,int revision)=>revision==_pageRevision&&_pageSyncDepth==0&&IsOpen&&control.IsLoaded&&(control is not Control widget||widget.IsEnabled);
    internal void SelectMusicPage()
    {
        if(_selected!="音乐与歌词"||!IsOpen)Render("音乐与歌词");
        else FocusSelectedNavigation();
    }
    internal void PrepareToShow()
    {
        if(IsOpen)return;
        if(_selected is not ("常规" or "任务栏" or "插件" or "关于")&&
            !(_selected=="天气"&&_weatherHealthInterrupted)&&
            _renderedPreferences!=null&&!PreferenceChanges.Between(_renderedPreferences,App.Instance.Prefs).Any)return;
        var scroll=_pageScroll.VerticalOffset;
        Render(_selected);
        var page=_pageRevision;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
        {
            if(IsOpen&&page==_pageRevision)_pageScroll.ChangeView(null,Math.Min(scroll,_pageScroll.ScrollableHeight),null,true);
        });
    }
    private void Toggle(string title,string detail,bool value,Action<bool> action,Func<bool>? enabled=null)
    {
        var revision=_pageRevision;
        var toggle=AddToggle(title,detail,value);
        if(enabled!=null)_dependencies.Add(((FrameworkElement)toggle.Parent,enabled));
        toggle.Toggled+=(_,_)=>{if(!CanCommitControl(toggle,revision))return;action(toggle.IsOn);RefreshDependencies();App.Instance.Save();};
    }
    private ToggleSwitch AddToggle(string title,string detail,bool value)
    {
        var words=Ui.Stack(4);
        var label=Ui.Text(title,14);
        label.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        words.Children.Add(label);
        words.Children.Add(Ui.Text(detail,12,.78));
        var toggle=new ToggleSwitch{IsOn=value,OnContent="",OffContent="",MinWidth=0,VerticalAlignment=VerticalAlignment.Center};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle,title);
        _page.Children.Add(SettingsTwoColumnRow(words,toggle));
        return toggle;
    }
    private void Range(string title,double value,double min,double max,double step,Action<double> action,bool percent=false,System.Action? preview=null,Func<bool>? enabled=null,string unit="")
    {
        string Format(double v)=>percent?$"{v*100:0}%":unit=="×"?$"{v:0.0}×":$"{v:0.#}{unit}";
        var revision=_pageRevision;
        var label=Ui.Text(title,14);
        label.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        label.VerticalAlignment=VerticalAlignment.Center;
        var row=new Grid{ColumnSpacing=10};
        row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var number=Ui.Text(Format(value),12);
        number.MinWidth=38;
        number.TextWrapping=TextWrapping.NoWrap;
        number.TextAlignment=TextAlignment.Right;
        number.VerticalAlignment=VerticalAlignment.Center;
        Grid.SetColumn(number,1);
        row.Children.Add(number);
        var slider=new Slider{Minimum=min,Maximum=max,StepFrequency=step,Value=value};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider,title);
        if(unit.Length>0)Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(slider,
            unit=="×"?"视觉响应倍数，不改变音量":"单位为逻辑像素，随屏幕缩放");
        slider.ValueChanged+=(_,e)=>
        {
            if(!CanCommitControl(slider,revision)||Math.Abs(e.NewValue-e.OldValue)<1e-8)return;
            var snapped=SnapRangeValue(e.NewValue,min,max,step);
            GlassDiagnostics.Slider(title,e.OldValue,snapped);
            number.Text=Format(snapped);
            action(snapped);QueueRangeSave();
            if(preview!=null)preview();else App.Instance.PreviewSettings();
        };
        slider.LostFocus+=(_,_)=>FlushPendingSettings();
        slider.AddHandler(UIElement.PointerReleasedEvent,new Microsoft.UI.Xaml.Input.PointerEventHandler((_,_)=>FlushPendingSettings()),true);
        row.Children.Add(slider);
        var group=SettingsTwoColumnRow(label,row);
        if(enabled!=null)_dependencies.Add((group,enabled));
        group.SizeChanged+=(_,args)=>row.Width=Math.Min(225,Math.Max(120,args.NewSize.Width*.46));
        _page.Children.Add(group);
    }
    private static double SnapRangeValue(double value,double min,double max,double step)
    {
        var stepCount=Math.Round((value-min)/step,MidpointRounding.AwayFromZero);
        return Math.Clamp(Math.Round(min+stepCount*step,8),min,max);
    }
    private void QueueRangeSave()
    {
        _rangeSavePending=true;_rangeSaveRetries=0;
        if(_rangeSaveTimer==null){_rangeSaveTimer=DispatcherQueue.CreateTimer();_rangeSaveTimer.Interval=TimeSpan.FromMilliseconds(250);_rangeSaveTimer.IsRepeating=false;_rangeSaveTimer.Tick+=(_,_)=>FlushPendingSettings();}
        _rangeSaveTimer.Stop();_rangeSaveTimer.Start();
    }
    internal void FlushPendingSettings()
    {
        _rangeSaveTimer?.Stop();if(!_rangeSavePending)return;
        _rangeSavePending=!App.Instance.PersistSettings();
        if(_rangeSavePending&&_rangeSaveRetries++<3&&!App.Instance.Exiting)_rangeSaveTimer?.Start();
    }
    internal void UpdateSaveStatus()
    {
        var unsaved=App.Instance.SettingsUnsaved;
        _saveWarning.Visibility=unsaved?Visibility.Visible:Visibility.Collapsed;
        if(!unsaved)
        {
            ((TextBlock)_saveWarning.Children[0]).Text="本次已生效，尚未保存";
            // Any successful write includes the most recent slider values.
            _rangeSaveTimer?.Stop();
            _rangeSavePending=false;
            _rangeSaveRetries=0;
        }
    }
    private void RetrySave()
    {
        if(!App.Instance.PersistSettings())
            ((TextBlock)_saveWarning.Children[0]).Text="仍未保存，请检查文件占用和写入权限";
    }
    private void Choice(string title,string[] labels,int selected,Action<int> action)
    {
        var row=new Grid{Padding=new Thickness(3),CornerRadius=new CornerRadius(17),Background=Ui.Brush(ColorHelper.FromArgb(24,145,154,180))};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row,title);
        var buttons=new List<Button>();
        for(int i=0;i<labels.Length;i++)
        {
            int index=i;
            row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            var button=new Button{Content=Ui.Text(labels[i],13),FontSize=13,Padding=new Thickness(6,4,6,4),
                MinHeight=28,HorizontalAlignment=HorizontalAlignment.Stretch,BorderThickness=new Thickness(0),CornerRadius=new CornerRadius(14)};
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,$"{title} · {labels[i]}");
            Ui.SelectionState(button,i==selected);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(button,i==selected?"已选中":"");
            Ui.PressFeedback(button);
            button.Click+=(_,_)=>
            {
                foreach(var b in buttons)
                {
                    Ui.SelectionState(b,b==button);
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(b,b==button?"已选中":"");
                }
                action(index);RefreshDependencies();App.Instance.Save();
            };
            buttons.Add(button);Grid.SetColumn(button,i);row.Children.Add(button);
        }
        _page.Children.Add(row);
    }
    private void Action(string title,System.Action action,Func<bool>? enabled=null){var button=SettingsButton(title);if(enabled!=null)_dependencies.Add((button,enabled));button.Click+=(_,_)=>{action();RefreshDependencies();};_page.Children.Add(button);}
    private void RefreshDependencies()
    {
        foreach(var (root,enabled) in _dependencies)
        {
            var active=enabled();
            void Apply(DependencyObject node)
            {
                if(node is Control control)control.IsEnabled=active;
                // WinUI dims its controls. Also dim the adjacent description
                // and value without overriding each text run's own opacity.
                if(root is Grid&&node is FrameworkElement label&&
                    (label is TextBlock||label is StackPanel)&&label.Parent==root)
                    label.Opacity=active||AccessibilityMode.HighContrast?1:.62;
                if(root is Grid&&node is TextBlock value&&value.Parent is Grid parent&&parent.Parent==root)
                    value.Opacity=active||AccessibilityMode.HighContrast?1:.62;
                if(node is Panel panel)foreach(var child in panel.Children)Apply(child);
                else if(node is Border {Child:{} child})Apply(child);
                else if(node is ContentControl {Content:DependencyObject content})Apply(content);
            }
            Apply(root);
        }
    }
    private static Button SettingsButton(string label)
    {
        var button=new Button{Content=Ui.Text(label),HorizontalAlignment=HorizontalAlignment.Left};
        if(!AccessibilityMode.HighContrast)Ui.SoftAccentHover(button);
        Ui.PressFeedback(button);
        return button;
    }
    private static void NavigationState(Button button,bool selected)
    {
        Ui.SelectionState(button,selected);
    }
    private void Render(string page,int? tab=null)
    {
        FlushPendingSettings();
        _weatherHealthInterrupted=false;
        var previousRequest=_weatherHealthRequest;
        _weatherHealthRequest=null;
        previousRequest?.Cancel();
        ++_pageRevision;
        ++_pageSyncDepth;
        _syncLocationSetting=null;
        _dependencies.Clear();
        _diagnosticStatus=null;
        _taskbarReadout=null;
        _diagnosticButton=null;
        _weatherReport=null;_updateWeather=null;
        _pluginRows.Clear();
        _pluginOwner=null;
        var navigationChanged=_selected!=page;
        var previousTab=_activeSettingsTab;
        var headerChanged=_headerPage!=page;
        try
        {
        _accentOptions.Clear();
        _accentName=null;
        _selected=page;
        _fontPickers.Clear();
        _pageScroll.ChangeView(null,0,null,true);
        _page.Children.Clear();
        UpdateSettingsHeader(page,tab);
        if(headerChanged)
            foreach(var b in _navButtons)NavigationState(b,Equals(b.Tag,page));
        var a=App.Instance;
        var p=a.Prefs;
        switch(page)
        {
        case "外观":
            switch(_activeSettingsTab)
            {
                case 0:
                    SettingsGroup(null,()=>Choice("主题",ThemeOptions,
                        Array.IndexOf(new[]{"System","Light","Dark"},p.Theme),i=>p.Theme=new[]{"System","Light","Dark"}[i]));
                    SettingsGroup(null,AddAccentPicker);
                    break;
                case 1:
                    SettingsGroup(null,()=>
                    {
                        Range("玻璃密度",p.GlassOpacity,.35,.95,.01,v=>p.GlassOpacity=v,true,a.PreviewGlass);
                        Toggle("封面着色","用当前专辑的颜色点亮玻璃",p.CoverGlow,v=>p.CoverGlow=v);
                        Toggle("界面动画","控制背景柔光、歌词换句和窗口开合动画",p.Animations,v=>p.Animations=v);
                        Range("着色浓度",p.Glow,.08,.55,.01,v=>p.Glow=v,true,enabled:()=>p.CoverGlow);
                        Range("封面饱和度",p.CoverSaturation,0,1,.01,v=>p.CoverSaturation=v,true,enabled:()=>p.CoverGlow);
                    });
                    break;
                default:
                    SettingsGroup(null,()=>
                    {
                        AddFontPicker("中文字体",p.ChineseFontFamily,v=>p.ChineseFontFamily=v);
                        AddFontPicker("西文字体",p.WesternFontFamily,v=>p.WesternFontFamily=v);
                    });
                    break;
            }
            break;
        case "常规":
            if(_startupChangeFailed)_page.Children.Add(Ui.Text("无法修改 Windows 启动项，请稍后重试。",12));
            try{p.AutoStart=StartupRegistration.IsEnabled();}
            catch(Exception ex){App.Log("startup read",ex);}
            Toggle("登录后启动","使用当前用户的 Windows 启动项",p.AutoStart,v=>
            {
                try
                {
                    StartupRegistration.Apply(v);p.AutoStart=v;
                    if(_startupChangeFailed)
                    {
                        _startupChangeFailed=false;
                        DispatcherQueue.TryEnqueue(()=>{if(IsOpen&&_selected=="常规")Render("常规");});
                    }
                }
                catch(Exception ex)
                {
                    _startupChangeFailed=true;
                    App.Log("startup change",ex);
                    DispatcherQueue.TryEnqueue(()=>{if(IsOpen&&_selected=="常规")Render("常规");});
                }
            });
            Toggle("关闭设置后留在托盘",$"用关闭按钮或 Alt+F4 关闭设置时，{Brand.Name} 继续在托盘运行",p.CloseToTray,v=>p.CloseToTray=v);
            Action("打开数据目录",()=>{Directory.CreateDirectory(Preferences.DataPath);_=Windows.System.Launcher.LaunchFolderPathAsync(Preferences.DataPath);});
            AddDiagnosticExport();
            Action(Brand.QuitLabel,a.Quit);break;
        case "任务栏":
            SettingsGroup("显示位置",()=>
            {
                Choice("任务栏位置",TaskbarPositionOptions,p.TaskbarPosition=="Left"?1:0,i=>p.TaskbarPosition=i==1?"Left":"Right");
                AddTaskbarReadout();
            });
            SettingsGroup(null,()=>
            {
                Toggle("全屏时隐藏","退出全屏后恢复胶囊",p.HideInFullscreen,v=>p.HideInFullscreen=v);
                Range("胶囊间距",p.Gap,4,24,1,v=>p.Gap=(int)Math.Round(v),enabled:()=>p.ShowMusic&&p.ShowWeather);
            });
            Action("Windows 任务栏设置",()=>_=Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:taskbar")));
            break;
        case "天气":
            switch(_activeSettingsTab)
            {
                case 0:
                    SettingsGroup("任务栏显示",()=>Toggle("显示天气胶囊","显示温度和未来一小时降水概率",p.ShowWeather,v=>p.ShowWeather=v));
                    SettingsGroup("单位",()=>
                    {
                        Dropdown("温度单位",TemperatureOptions,p.Fahrenheit?1:0,i=>{p.Fahrenheit=i==1;a.WeatherWindow.Render();});
                        Dropdown("风速单位",WindOptions,p.WindBeaufort?2:p.WindMetersPerSecond?1:0,
                            i=>{p.WindMetersPerSecond=i==1;p.WindBeaufort=i==2;a.WeatherWindow.Render();});
                    });
                    break;
                case 1:
                    SettingsGroup("当前位置",AddAutoLocationSetting);
                    Section("已保存城市");
                    Action("选择城市 / 自动定位",a.OpenWeather);
                    if(p.Favorites.Count==0)_page.Children.Add(Ui.Text("还没有收藏的城市",13,.76));
                    else SettingsGroup(null,()=>
                    {
                        foreach(var city in p.Favorites.ToArray())AddSavedCityRow(city);
                    });
                    break;
                default:
                    SettingsGroup(null,()=>
                    {
                        Dropdown("天气来源",WeatherSourceOptions,p.WeatherProvider=="Public"?1:0,
                            i=>{p.WeatherProvider=i==1?"Public":"Auto";a.ReloadWeatherProvider();});
                        AddWeatherProxySettings();
                    });
                    SettingsGroup("更新",()=>
                    {
                        Dropdown("更新间隔",RefreshOptions,Math.Max(0,Array.IndexOf(new[]{10,20,30,60},p.WeatherRefreshMinutes)),
                            i=>p.WeatherRefreshMinutes=new[]{10,20,30,60}[i]);
                        _updateWeather=SettingsButton("立即更新天气");
                        _weatherReport=Ui.StatusText("",12);
                        _updateWeather.Click+=async(_,_)=>await a.RefreshWeather();
                        _page.Children.Add(SettingsTwoColumnRow(_weatherReport,_updateWeather));
                        UpdateWeatherStatus();
                    });
                    break;
            }
            break;
        case "音乐与歌词":
            if(_activeSettingsTab==0)
            {
                SettingsGroup("任务栏显示",()=>
                {
                    Toggle("显示音乐胶囊","暂停时继续显示歌曲信息",p.ShowMusic,v=>p.ShowMusic=v);
                    Range("音乐胶囊宽度",p.MusicWidth,180,340,2,v=>p.MusicWidth=(int)Math.Round(v),enabled:()=>p.ShowMusic,unit:" 逻辑像素");
                });
                SettingsGroup("频谱",()=>
                {
                    Toggle("背景频谱","跟随系统声音。响应倍数只影响画面，不改变音量",p.Spectrum,v=>p.Spectrum=v);
                    Range("胶囊频谱响应",p.Sensitivity,.5,2.5,.1,v=>{p.ExpandedSensitivity??=p.Sensitivity;p.Sensitivity=v;},enabled:()=>p.Spectrum,unit:"×");
                    Range("展开页频谱响应",p.ExpandedResponse,.5,2.5,.1,v=>p.ExpandedSensitivity=v,enabled:()=>p.Spectrum,unit:"×");
                });
            }
            else
            {
                SettingsGroup("胶囊与浮窗",()=>
                {
                    Toggle("胶囊两行歌词","播放时显示原文和译文或下一句",p.CompactLyrics,v=>p.CompactLyrics=v);
                    FrameworkElement? hdrRow=null,brightnessRow=null;
                    void ShowHdrOptions(bool animate)
                    {
                        void Show(FrameworkElement? row,bool enabled)
                        {
                            if(row==null)return;
                            var wasHidden=row.Visibility==Visibility.Collapsed;
                            row.Visibility=enabled?Visibility.Visible:Visibility.Collapsed;
                            if(enabled&&wasHidden&&animate)Ui.RevealContent(row,true);
                        }
                        Show(hdrRow,p.KaraokeHighlight);
                        Show(brightnessRow,p.KaraokeHighlight&&p.HdrLyricHighlights);
                    }
                    Toggle("卡拉 OK 逐字高亮","胶囊和展开页跟着歌声逐字点亮，没有逐字时间时整句点亮。",p.KaraokeHighlight,v=>
                    {
                        p.KaraokeHighlight=v;
                        ShowHdrOptions(true);
                        a.MusicWindow.InvalidateLyrics();
                    });
                    Toggle("HDR 歌词高亮","开启 Windows HDR 后，在深色模式下生效。\n亮度以 SDR 白色为准，最高不超过屏幕峰值。",
                        p.HdrLyricHighlights,v=>{p.HdrLyricHighlights=v;ShowHdrOptions(true);},()=>p.KaraokeHighlight);
                    hdrRow=(FrameworkElement)_page.Children[^1];
                    hdrRow.Tag=CollapsibleSetting;
                    hdrRow.Margin=new Thickness(18,0,0,0);
                    Choice("HDR 歌词亮度",["低亮 1.3×","高亮 1.6×"],p.HdrLyricBrightness==LyricHdrPolicy.Low?0:1,
                        i=>p.HdrLyricBrightness=i==0?LyricHdrPolicy.Low:LyricHdrPolicy.High);
                    brightnessRow=(FrameworkElement)_page.Children[^1];
                    brightnessRow.Tag=CollapsibleSetting;
                    brightnessRow.Margin=new Thickness(18,0,0,0);
                    _dependencies.Add((brightnessRow,()=>p.KaraokeHighlight&&p.HdrLyricHighlights));
                    ShowHdrOptions(false);
                    Range("歌词字号",p.LyricsFontSize,18,36,1,v=>{p.LyricsFontSize=(int)Math.Round(v);a.MusicWindow.InvalidateLyrics();});
                });
                Action("歌词管理",()=>a.OpenLyricLibrary(false));
                SettingsGroup("歌词匹配",()=>
                {
                    Toggle("自动查找歌词","用歌名、歌手和时长匹配在线歌词",p.AutoLyrics,v=>{p.AutoLyrics=v;_=a.LoadLyrics();});
                    Toggle("自动补逐字歌词","核对当前歌曲的逐字时间",p.AutoWordLyrics,v=>{p.AutoWordLyrics=v;_=a.LoadLyrics();},()=>p.AutoLyrics);
                    Toggle("浏览器仅信网站地址","开启后仅匹配可识别的音乐网站",p.StrictBrowserLyrics,v=>{p.StrictBrowserLyrics=v;_=a.LoadLyrics();},()=>p.AutoLyrics);
                    Toggle("网页进度辅助","系统未提供有效进度时，读取当前可信音乐网页的播放滑块",p.BrowserPlaybackFallback,v=>p.BrowserPlaybackFallback=v);
                });
                Action("打开音乐浮窗",a.OpenMusic);
            }
            break;
        case "插件":
            SettingsGroup(null,()=>
            {
                _pluginOwner=Ui.StatusText("",14);
                _pluginOwner.Opacity=1;
                _pluginOwner.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
                _pluginOwner.VerticalAlignment=VerticalAlignment.Center;
                var restore=SettingsButton("恢复内置界面");
                _dependencies.Add((restore,()=>a.RendererLeases.Current!=null));
                restore.Click+=(_,_)=>{a.RestoreBuiltinRenderer();UpdatePluginStatus();};
                _page.Children.Add(SettingsTwoColumnRow(_pluginOwner,restore));
            });
            SettingsGroup("已安装的插件",AddPluginList);
            SettingsGroup("插件目录",()=>
            {
                AddPluginFolder("前端扩展",Path.Combine(Preferences.DataPath,"frontends"));
                AddPluginFolder("旧版插件",PluginCatalog.DirectoryPath);
            });
            break;
        case "关于":
            AddSettingsAbout(a);
            break;
        default:if(page.StartsWith(PluginPagePrefix,StringComparison.Ordinal))RenderPluginMenuPage(page);break;
        }
        RefreshDependencies();
        _renderedPreferences=JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(p));
        if(IsOpen&&navigationChanged)FocusSelectedNavigation();
        var tabChanged=previousTab!=_activeSettingsTab;
        Ui.RevealContent(_page,IsOpen&&(navigationChanged||tabChanged),navigationChanged?0:_activeSettingsTab-previousTab);
        if(headerChanged)Ui.RevealContent(_settingsHeader,IsOpen&&_settingsHeader.Visibility==Visibility.Visible);
        }finally{
            // WinUI can dispatch initialization ValueChanged/Toggled callbacks
            // after construction. Drain normal work before accepting edits.
            if(!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>{if(_pageSyncDepth>0)--_pageSyncDepth;}))--_pageSyncDepth;
        }
    }
    private TextBlock? _pluginOwner;
    private readonly List<(string Id,Button Launch,TextBlock Status)> _pluginRows=[];
    private string? _startingPlugin,_lastPlugin,_pluginNotice;
    private int _startingPid;
    private long _registrationDeadline;
    private (string? LeaseId,bool Active,string? Starting,int Pid,string? Notice) _pluginStamp;
    internal void UpdatePluginStatus()=>RefreshPluginStatus(force:false);
    private void RefreshPluginStatus(bool force)
    {
        var leases=App.Instance.RendererLeases;
        var lease=leases.Current;
        if(lease!=null)
        {
            _lastPlugin=lease.RendererId;
            _startingPlugin=null;
            _pluginNotice=null;
        }
        else if(_pluginStamp.LeaseId!=null)
        {
            _pluginNotice=leases.LastReleaseReason switch
            {
                "heartbeat_timeout"=>"连接超时，已恢复内置界面。",
                "process_or_window_lost"=>"插件已退出，已恢复内置界面。",
                "reservation_lost"=>"任务栏空间不足，已恢复内置界面。",
                _=>"已恢复内置界面。"
            };
        }
        else if(_startingPlugin!=null&&_startingPid!=0)
        {
            if(RendererWindows.Started(_startingPid)==0)_pluginNotice="插件已退出，请重新打开。";
            else if(Environment.TickCount64>=_registrationDeadline)_pluginNotice="连接超时，请检查插件后重试。";
            if(_pluginNotice!=null)_startingPlugin=null;
        }
        var stamp=(lease?.Id,lease?.Active==true,_startingPlugin,_startingPid,_pluginNotice);
        if(!force&&stamp==_pluginStamp)return;
        _pluginStamp=stamp;
        if(_pluginOwner==null)return;
        _pluginOwner.Text=lease switch
        {
            {Active:true}=>$"当前界面 · {lease.RendererId}",
            {}=>$"当前界面 · {Brand.Name} 内置，正切换至 {lease.RendererId}",
            _=>$"当前界面 · {Brand.Name} 内置"
        };
        RefreshDependencies();
        foreach(var (id,launch,status) in _pluginRows)
        {
            launch.IsEnabled=lease==null&&_startingPlugin==null;
            status.Text=lease?.RendererId==id?(lease.Active?"正在使用":"已连接，等待任务栏就绪…"):
                _startingPlugin==id?(_startingPid==0?"正在打开界面…":"已启动，正在连接界面…"):
                _lastPlugin==id?_pluginNotice??"":"";
            status.Visibility=status.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        }
    }
    private async Task LaunchPlugin(string id)
    {
        if(_startingPlugin!=null||App.Instance.RendererLeases.Current!=null)return;
        _startingPlugin=_lastPlugin=id;
        _startingPid=0;
        _pluginNotice=null;
        UpdatePluginStatus();
        try
        {
            int pid=0;
            await Task.Run(()=>ExternalFrontendCatalog.Launch(id,Path.Combine(Preferences.DataPath,"frontend-endpoint.json"),onStarted:value=>pid=value));
            if(_startingPlugin!=id)return;
            _startingPid=pid;
            _registrationDeadline=Environment.TickCount64+15000;
        }
        catch(Exception ex)
        {
            App.Log("plugin-launch",ex);
            if(_startingPlugin!=id)return;
            _startingPlugin=null;
            _pluginNotice="暂时无法打开界面，请检查插件安装。";
        }
        if(!App.Instance.Exiting)UpdatePluginStatus();
    }
    internal void UpdateWeatherStatus()
    {
        if(_weatherReport==null||_updateWeather==null)return;
        var app=App.Instance;
        _updateWeather.IsEnabled=app.Prefs.City!=null&&!app.WeatherUpdating;
        var message=app.Prefs.City is {} city?$"{city.Name} · {WeatherHeaderText.Status(app.WeatherStatus)}":"请先在「城市」中选择城市";
        if(_weatherReport.Text!=message)_weatherReport.Text=message;
    }

    private void AddPluginList()
    {
        var button=SettingsButton("刷新列表");
        var status=Ui.StatusText("",13);
        status.VerticalAlignment=VerticalAlignment.Center;
        var host=Ui.Stack(10);
        host.Tag=CollapsibleSetting;
        var revision=_pageRevision;
        _page.Children.Add(SettingsTwoColumnRow(status,button));
        _page.Children.Add(host);
        RefreshPluginStatus(force:true);
        async Task Refresh(bool initial)
        {
            if(!button.IsEnabled||_pageRevision!=revision)return;
            var restoreFocus=Ui.SuspendButtons(button);
            status.Text=initial?"正在读取插件…":"正在刷新插件…";
            if(initial&&!AccessibilityMode.HighContrast)host.Children.Add(Ui.PlaceholderLines(160,104));
            try
            {
                var updated=await ReadPlugins(host,revision);
                if(_pageRevision!=revision||App.Instance.Exiting)return;
                if(!updated&&initial)host.Children.Clear();
                var count=host.Children.Count;
                host.Visibility=count>0?Visibility.Visible:Visibility.Collapsed;
                var summary=count==0?"尚未添加其他插件":$"共 {count} 个插件";
                status.Text=updated?(initial?summary:"列表已更新 · "+summary):
                    count==0?"暂时无法读取插件，请刷新列表重试":"刷新失败，保留上次的列表。请稍后重试。";
                if(updated&&!initial&&count>0)Ui.RevealContent(host,true);
            }
            finally
            {
                if(revision==_pageRevision&&!App.Instance.Exiting)
                {
                    button.IsEnabled=true;
                    if(IsOpen)restoreFocus();
                }
            }
        }
        button.Click+=async(_,_)=>await Refresh(false);
        _=Refresh(true);
    }

    private async Task<bool> ReadPlugins(StackPanel host,int revision)
    {
        bool Current()=>revision==_pageRevision&&!App.Instance.Exiting;
        try
        {
            var (frontends,plugins)=await Task.Run(()=>(ExternalFrontendCatalog.Scan(ExternalFrontendCatalog.Roots,requireComplete:true),PluginCatalog.Scan()));
            if(!Current())return false;
            var rows=new List<UIElement>();
            var actions=new List<(string,Button,TextBlock)>();
            foreach(var frontend in frontends)
            {
                var details=Ui.Stack(4);details.VerticalAlignment=VerticalAlignment.Center;
                var title=Ui.Text(string.IsNullOrWhiteSpace(frontend.Version)?frontend.Name:$"{frontend.Name} · {frontend.Version}",14);
                title.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
                details.Children.Add(title);
                if(frontend.Error!=null){details.Children.Add(Ui.StatusText(frontend.Error,12));rows.Add(details);continue;}
                var action=SettingsButton("打开界面");
                var status=Ui.StatusText("",12);
                details.Children.Add(status);
                actions.Add((frontend.Id,action,status));
                action.Click+=async(_,_)=>{if(Current()&&IsOpen)await LaunchPlugin(frontend.Id);};
                rows.Add(SettingsTwoColumnRow(details,action));
            }
            foreach(var (manifest,_,error) in plugins)rows.Add(Ui.Text(error??$"{manifest!.Name} · {manifest.Version}",14));
            _pluginRows.Clear();_pluginRows.AddRange(actions);
            host.Children.Clear();
            foreach(var item in rows)host.Children.Add(item);
            RefreshPluginStatus(force:true);
            return true;
        }
        catch(Exception ex)
        {
            App.Log("plugin-list",ex);
            return false;
        }
    }
    private void AddPluginFolder(string label,string target)
    {
        var details=Ui.Stack(4);details.VerticalAlignment=VerticalAlignment.Center;
        var name=Ui.Text(label,14);
        name.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        var status=Ui.StatusText("",12);status.Visibility=Visibility.Collapsed;
        details.Children.Add(name);details.Children.Add(status);
        var open=SettingsButton("打开目录");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open,$"打开{label}目录");
        open.Click+=async(_,_)=>
        {
            if(!open.IsEnabled)return;
            var restore=Ui.SuspendButtons(open);
            try{await OpenPluginFolder(target,label,status);}
            finally{open.IsEnabled=true;if(IsOpen)restore();}
        };
        _page.Children.Add(SettingsTwoColumnRow(details,open));
    }
    private static async Task OpenPluginFolder(string target,string label,TextBlock status)
    {
        status.Visibility=Visibility.Collapsed;
        try
        {
            await Task.Run(()=>Directory.CreateDirectory(target));
            if(await Windows.System.Launcher.LaunchFolderPathAsync(target))return;
        }
        catch(Exception ex){App.Log("plugin-folder",ex);}
        if(!status.IsLoaded)return;
        status.Text=$"暂时无法打开{label}目录，请检查权限后重试。";
        status.Visibility=Visibility.Visible;
    }
    private void AboutItem(string title,string value){var group=Ui.Stack(6);var label=Ui.Text(title,12,.7);group.Children.Add(label);var text=Ui.Text(value,14);group.Children.Add(text);_page.Children.Add(group);}
    private void AddAutoLocationSetting()
    {
        var app=App.Instance;
        var page=_pageRevision;
        var toggle=AddToggle("自动定位城市","使用 Windows 定位，手动切换城市后暂停自动定位",app.Prefs.AutoLocateCity);
        var status=Ui.Text("",12,.8);
        _page.Children.Add(status);
        void Sync()
        {
            if(page!=_pageRevision)return;
            ++_pageSyncDepth;
            try
            {
                toggle.IsOn=app.Prefs.AutoLocateCity;
                toggle.IsEnabled=!app.LocationBusy;
                status.Text=app.LocationStatus;
                status.Visibility=status.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            }
            finally{--_pageSyncDepth;}
        }
        toggle.Toggled+=async(_,_)=>
        {
            if(!CanCommitControl(toggle,page))return;
            if(toggle.IsOn)
            {
                var locate=app.UseSystemLocation();
                Sync();
                await locate;
            }
            else app.DisableAutoLocation();
            Sync();
        };
        _syncLocationSetting=Sync;
        Sync();
    }
    private void AddDiagnosticExport()
    {
        var group=Ui.Stack(7);var button=_diagnosticButton=SettingsButton("导出诊断");button.IsEnabled=!_diagnosticBusy;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,"导出诊断");
        _diagnosticStatus=Ui.Text(_diagnosticMessage??"将运行状态和最近日志保存到你选择的位置。",12,.75);
        group.Children.Add(button);group.Children.Add(_diagnosticStatus);_page.Children.Add(group);
        void Report(string message){_diagnosticMessage=message;if(_diagnosticStatus!=null)_diagnosticStatus.Text=message;}
        button.Click+=async(_,_)=>{
            if(_diagnosticBusy)return;_diagnosticBusy=true;button.IsEnabled=false;
            var previousKeepOpen=KeepOpen;KeepOpen=true;
            try{
                FlushPendingSettings();var picker=new Windows.Storage.Pickers.FileSavePicker{SuggestedFileName=$"{Brand.Name}-诊断-{DateTime.Now:yyyyMMdd-HHmmss}",SuggestedStartLocation=Windows.Storage.Pickers.PickerLocationId.Desktop};
                picker.FileTypeChoices.Add("诊断压缩包",new List<string>{".zip"});WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
                var file=await picker.PickSaveFileAsync();if(file==null){Report("已取消导出。");return;}
                Report("正在整理诊断…");var snapshot=Diagnostics.Capture(App.Instance);await Diagnostics.Export(file.Path,snapshot,App.Instance.ShutdownCancellation);
                Report($"已保存：{file.Path}");
            }catch(OperationCanceledException) when(App.Instance.Exiting){Report("导出已取消。");
            }catch(Exception ex){App.Log("diagnostic-export",ex);Report("导出失败，请检查保存位置后重试。");}
            finally{KeepOpen=previousKeepOpen;_diagnosticBusy=false;if(_diagnosticButton!=null)_diagnosticButton.IsEnabled=true;}
        };
    }
    private void AddWeatherProxySettings()
    {
        var app=App.Instance;var group=Ui.Stack(7);group.Children.Add(Ui.Text("天气服务地址",14));
        var input=new TextBox{Text=_weatherProxyDraft??app.Prefs.WeatherProxyUrl,PlaceholderText="https://服务器/lumibar-weather/"};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(input,"天气服务地址");group.Children.Add(input);
        AttachSettingsEscape(input);
        string ProxyHint()=>_weatherProxyDraft!=null?"未保存 · 连接成功后将替换当前地址。":"连接成功后保存服务地址。";
        var status=Ui.StatusText(ProxyHint(),12);
        var page=_pageRevision;
        input.TextChanged+=(_,_)=>
        {
            if(page!=_pageRevision||_weatherHealthRequest!=null)return;
            var draft=input.Text==app.Prefs.WeatherProxyUrl?null:input.Text;
            if(_weatherProxyDraft==draft)return;
            _weatherProxyDraft=draft;status.Text=ProxyHint();
        };
        var apply=SettingsButton("保存并连接");var reset=SettingsButton("恢复默认");
        async Task Connect(string? url)
        {
            if(page!=_pageRevision||!IsOpen||_weatherHealthRequest!=null)return;
            if(url==null){status.Text="请检查服务地址。";return;}
            using var request=new CancellationTokenSource(TimeSpan.FromSeconds(8));
            _weatherHealthRequest=request;
            var visibility=VisibilityRevision;
            var previous=app.Prefs.WeatherProxyUrl;
            bool Current()=>ReferenceEquals(_weatherHealthRequest,request)&&page==_pageRevision&&visibility==VisibilityRevision&&IsOpen&&!app.Exiting;
            var restoreFocus=Ui.SuspendButtons(apply,reset);
            try
            {
                input.IsEnabled=false;
                status.Text="正在检查服务…";
                using var response=await WeatherService.Http.GetAsync(url+"healthz",System.Net.Http.HttpCompletionOption.ResponseHeadersRead,request.Token);
                var ready=await WeatherProxyHealth.IsConfigured(response,request.Token);
                if(!Current())return;
                request.Token.ThrowIfCancellationRequested();
                if(!ready){status.Text="服务暂未配置天气，仍使用原地址。";return;}
                if(app.Prefs.WeatherProxyUrl!=previous){status.Text="服务地址已改变，请重新连接。";return;}
                app.Prefs.WeatherProxyUrl=url;
                if(!app.PersistSettings(rollbackOnFailure:true))
                {
                    app.Prefs.WeatherProxyUrl=previous;
                    status.Text="地址保存失败，仍使用原地址。";
                    return;
                }
                input.Text=url;_weatherProxyDraft=null;
                if(previous!=url)app.ReloadWeatherProvider();
                status.Text="连接成功 · 和风天气";
            }
            catch(Exception ex)
            {
                if(Current()){status.Text="暂时无法连接，仍使用原地址。";App.Log("weather-health",ex);}
            }
            finally
            {
                if(page==_pageRevision)
                {
                    if(!Current())
                    {
                        _weatherHealthInterrupted=true;
                        status.Text=_weatherProxyDraft!=null?"未保存 · 请重新连接以保存地址。":"连接已中断 · 仍使用原地址。";
                    }
                    input.IsEnabled=apply.IsEnabled=reset.IsEnabled=true;
                    if(Current())restoreFocus();
                }
                if(ReferenceEquals(_weatherHealthRequest,request))_weatherHealthRequest=null;
                RefreshDependencies();
            }
        }
        apply.Click+=async(_,_)=>await Connect(WeatherProxyAddress.Normalize(input.Text));
        reset.Click+=async(_,_)=>await Connect(WeatherProxyAddress.Default);
        var actions=Ui.Row(8);actions.Children.Add(apply);actions.Children.Add(reset);group.Children.Add(actions);group.Children.Add(status);_dependencies.Add((group,()=>app.Prefs.WeatherProvider!="Public"&&_weatherHealthRequest==null));_page.Children.Add(group);
    }

    internal void ApplyPreview()
    {
        RefreshDependencies();
        _syncLocationSetting?.Invoke();
        UpdateWeatherStatus();
        UpdateTaskbarLayoutStatus();
        RefreshIndependentPreview();
    }
    internal void UpdatePreview()
    {
        if(!IsOpen)return;
        if(_taskbarReadout!=null&&Environment.TickCount64>=_nextAlignmentRead)UpdateTaskbarLayoutStatus();
        UpdateIndependentPreview();
    }
    private void AddFontPicker(string title,string? selected,Action<string?> update)
    {
        var page=_pageRevision;
        var attempt=0;
        var defaultName=title=="中文字体"?FontDefaults.Chinese:FontDefaults.Western;
        var group=Ui.Stack(8);group.Children.Add(Ui.Text(title,16));
        var input=new AutoSuggestBox{PlaceholderText=$"默认：{defaultName}（内置），也可搜索电脑字体",Text=selected??"",
            DisplayMemberPath=nameof(InstalledFont.DisplayName),TextMemberPath=nameof(InstalledFont.DisplayName)};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(input,title);InstalledFont[] fonts=[];
        var status=Ui.Text("",12,.78);status.Visibility=Visibility.Collapsed;
        var suggestionsRequested=false;
        var currentValue=selected;
        string Display(string family)=>fonts.FirstOrDefault(f=>f.Family.Equals(family,StringComparison.OrdinalIgnoreCase))?.DisplayName??family;
        void Suggest(bool allowEmpty)
        {
            var query=input.Text.Trim();
            var matches=fonts.Where(f=>f.Matches(query)).Take(80).ToArray();
            input.ItemsSource=matches;
            input.IsSuggestionListOpen=matches.Length>0&&(allowEmpty||query.Length>0);
        }
        void Feedback(string message)
        {
            status.Text=message;
            status.Visibility=message.Length==0?Visibility.Collapsed:Visibility.Visible;
        }
        input.Loaded+=async(_,_)=>
        {
            try
            {
                var choices=await App.Instance.Fonts.Get();
                if(page!=_pageRevision||!input.IsLoaded)return;
                fonts=choices;
                // Keep the committed family name stable while the installed-font list arrives.
                if(suggestionsRequested&&IsOpen&&FocusInside(input))Suggest(true);
            }
            catch(Exception ex){App.Log("settings-fonts",ex);}
        };
        _fontPickers.Add(input);
        input.TextChanged+=(_,e)=>
        {
            if(e.Reason!=AutoSuggestionBoxTextChangeReason.UserInput)return;
            ++attempt;Feedback("");
            if(input.Text.Length==0&&CanCommitControl(input,page))
            {
                suggestionsRequested=false;input.IsSuggestionListOpen=false;
                if(currentValue!=null){currentValue=null;update(null);App.Instance.Save();}
                return;
            }
            suggestionsRequested=true;Suggest(true);
        };
        input.AddHandler(UIElement.PointerPressedEvent,new Microsoft.UI.Xaml.Input.PointerEventHandler((_,_)=>
        {
            suggestionsRequested=true;
            if(!input.IsSuggestionListOpen)Suggest(true);
        }),true);
        input.AddHandler(UIElement.KeyDownEvent,new Microsoft.UI.Xaml.Input.KeyEventHandler((_,e)=>
        {
            if(e.Key!=Windows.System.VirtualKey.Down||input.IsSuggestionListOpen)return;
            suggestionsRequested=true;Suggest(true);
            if(input.IsSuggestionListOpen)e.Handled=true;
        }),true);
        AttachSettingsEscape(input,()=>suggestionsRequested=false);
        void Apply(string family){if(!CanCommitControl(input,page))return;var changed=!string.Equals(currentValue,family,StringComparison.OrdinalIgnoreCase);currentValue=family;input.Text=Display(family);input.IsSuggestionListOpen=false;Feedback("");if(!changed)return;update(family);App.Instance.Save();}
        input.SuggestionChosen+=(_,e)=>{if(e.SelectedItem is InstalledFont font){++attempt;Apply(font.Family);}};
        input.QuerySubmitted+=async(_,e)=>
        {
            if(!CanCommitControl(input,page))return;
            if(e.ChosenSuggestion is InstalledFont)return;
            var requested=e.QueryText.Trim();
            if(requested.Length==0){++attempt;currentValue=null;update(null);input.Text="";input.IsSuggestionListOpen=false;Feedback("");App.Instance.Save();return;}
            var query=++attempt;
            var visibility=VisibilityRevision;
            try
            {
                var family=await App.Instance.Fonts.Resolve(requested);
                if(query!=attempt||visibility!=VisibilityRevision||!CanCommitControl(input,page))return;
                if(family!=null)Apply(family);
                else Feedback("电脑上找不到这个字体，请从列表里选择。");
            }
            catch(Exception ex){App.Log("settings-fonts",ex);if(query==attempt&&CanCommitControl(input,page))Feedback("暂时无法读取字体，请稍后重试。");}
        };
        group.Children.Add(input);group.Children.Add(status);
        var reset=SettingsButton($"恢复默认：{defaultName}");
        reset.Click+=(_,_)=>{++attempt;currentValue=null;update(null);input.Text="";input.IsSuggestionListOpen=false;Feedback("");App.Instance.Save();};
        group.Children.Add(reset);_page.Children.Add(group);
    }
    private void ClearFontFocus(object sender,Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        for(var node=e.OriginalSource as DependencyObject;node!=null&&node!=Root;node=VisualTreeHelper.GetParent(node))
            if(node is AutoSuggestBox or TextBox or Microsoft.UI.Xaml.Controls.Primitives.ButtonBase or Slider or ToggleSwitch or ComboBox or Microsoft.UI.Xaml.Controls.Primitives.ScrollBar)return;
        foreach(var picker in _fontPickers)picker.IsSuggestionListOpen=false;
        // Clear text-entry focus without moving the keyboard's next Tab target into the sidebar.
        _pageScroll.Focus(FocusState.Programmatic);
    }
    private void FocusSelectedNavigation()
    {
        foreach(var picker in _fontPickers)picker.IsSuggestionListOpen=false;
        var selected=_navButtons.FirstOrDefault(b=>(string)b.Tag==_selected);
        if(selected?.Focus(FocusState.Programmatic)==true)return;
        // The first presentation may reach here before its visual tree loads.
        var revision=VisibilityRevision;var page=_selected;
        DispatcherQueue.TryEnqueue(()=>{if(IsOpen&&VisibilityRevision==revision&&_selected==page)selected?.Focus(FocusState.Programmatic);});
    }
}
