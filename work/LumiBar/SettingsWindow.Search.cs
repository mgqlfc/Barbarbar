using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace LumiBar;

internal sealed partial class SettingsWindow
{
    private static readonly object SettingsGroupMarker=new();
    private Panel? _highlightedSetting;
    private Brush? _settingBackground;
    private Control? _highlightedControl;
    private Brush? _controlBackground;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _settingHighlightTimer;

    protected override bool ShouldDismissOnEscape()=>
        Root.XamlRoot==null||FocusManager.GetFocusedElement(Root.XamlRoot) is not (TextBox or AutoSuggestBox);

    private sealed record SearchItem(string Page,string Name,string Aliases,int Tab=0)
    {
        internal string PageLabel=>Page switch{"天气"=>"天气胶囊","音乐与歌词"=>"音乐胶囊",_=>Page.StartsWith(PluginPagePrefix,StringComparison.Ordinal)?"插件":Page};
        internal string TabLabel=>Page switch
        {
            "外观"=>Tab switch{1=>"玻璃与光效",2=>"字体",_=>"主题与颜色"},
            "天气"=>Tab switch{1=>"城市",2=>"数据来源",_=>"显示"},
            "音乐与歌词"=>Tab==1?"歌词":"显示与频谱",
            _=>""
        };
        internal string Label=>$"{Name}\n{PageLabel}"+(TabLabel.Length==0?"":$" / {TabLabel}");
    }
    private AutoSuggestBox? _settingsSearch;
    private TextBlock? _settingsSearchStatus;
    private SearchItem[] _settingsSearchMatches=[];
    private static readonly string[] ThemeOptions=["跟随系统","浅色","深色"];
    private static readonly string[] TaskbarPositionOptions=["任务栏右侧","任务栏左侧"];
    private static readonly string[] TemperatureOptions=["摄氏度 °C","华氏度 °F"];
    private static readonly string[] WindOptions=["km/h","m/s","蒲氏风级"];
    private static readonly string[] WeatherSourceOptions=["和风天气","备用来源"];
    private static readonly string[] RefreshOptions=["10 分钟","20 分钟","30 分钟","60 分钟"];
    private static string Options(string[] options,string aliases)=>string.Join(" ",options)+" "+aliases;
    private static readonly SearchItem[] SearchItems=
    [
        new("关于",Brand.GitHubLabel,"开源 仓库 LumiBar "+Brand.Tagline),
        new("常规","登录后启动","自启动 开机 startup"),
        new("常规","关闭设置后留在托盘","后台 退出"),
        new("常规","导出诊断","日志 bug"),
        new("常规","打开数据目录","日志 文件夹 配置"),
        new("常规",Brand.QuitLabel,"关闭程序 LumiBar"),
        new("外观","主题",Options(ThemeOptions,"界面主题 暗色 亮色 dark light")),
        new("外观","强调色",Options(AccentPalettes.All.Select(palette=>palette.Name).ToArray(),"配色 糖果 accent")),
        new("外观","玻璃密度","透明度 亚克力",1),
        new("外观","封面着色","专辑 光晕",1),
        new("外观","界面动画","动态光效 动效 背景柔光 歌词换句 窗口开合",1),
        new("外观","着色浓度","透明 强度",1),
        new("外观","封面饱和度","颜色 饱和",1),
        new("外观","中文字体","OPPO Sans 苹方 思源 font",2),
        new("外观","西文字体","英文字体 Geist font",2),
        new("任务栏","任务栏位置",Options(TaskbarPositionOptions,"状态 位置 隐藏 消失 Lite 挤压 空间 左侧 右侧 居中 靠左 图标 开始菜单 小组件 widgets position dock left right")),
        new("任务栏","全屏时隐藏","Fullscreen"),
        new("任务栏","胶囊间距","间隔"),
        new("任务栏","Windows 任务栏设置","系统 托盘"),
        new("天气","显示天气胶囊","任务栏 显示 隐藏 weather Lite"),
        new("天气","温度单位",Options(TemperatureOptions,"℃ ℉")),
        new("天气","风速单位",Options(WindOptions,"公里 米每秒 风力等级")),
        new("天气","自动定位城市","跟随系统定位 GPS Wi-Fi 当前位置",1),
        new("天气","选择城市 / 自动定位","收藏 城市搜索 已保存城市 添加城市",1),
        new("天气","天气来源",Options(WeatherSourceOptions,"数据源 Open-Meteo MET Norway"),2),
        new("天气","天气服务地址","代理 URL 保存并连接 恢复默认",2),
        new("天气","更新间隔",Options(RefreshOptions,"刷新频率"),2),
        new("天气","立即更新天气","手动 刷新",2),
        new("音乐与歌词","显示音乐胶囊","任务栏 显示 隐藏 music Lite"),
        new("音乐与歌词","音乐胶囊宽度","尺寸 大小 width"),
        new("音乐与歌词","背景频谱","可视化 FFT 音效"),
        new("音乐与歌词","胶囊频谱响应","灵敏度"),
        new("音乐与歌词","展开页频谱响应","歌词 灵敏度"),
        new("音乐与歌词","歌词管理","TTML LRC 导入 导出 编辑 批量 匹配",1),
        new("音乐与歌词","自动查找歌词","LRCLIB 歌词来源",1),
        new("音乐与歌词","浏览器仅信网站地址","网页 视频 browser",1),
        new("音乐与歌词","网页进度辅助","播放进度 网页校时 browser",1),
        new("音乐与歌词","自动补逐字歌词","AMLL TTML",1),
        new("音乐与歌词","卡拉 OK 逐字高亮","卡拉OK karaoke 逐字 歌词",1),
        new("音乐与歌词","HDR 歌词高亮","高动态范围 高亮度",1),
        new("音乐与歌词","HDR 歌词亮度","低亮 高亮 1.3× 1.6× 1.3倍 1.6倍 HDR 强度",1),
        new("音乐与歌词","胶囊两行歌词","常驻 双行 卡拉 OK 译文 暂停",1),
        new("音乐与歌词","歌词字号","浮窗歌词字号 字大小 字体",1),
        new("音乐与歌词","打开音乐浮窗","详情 播放器",1),
        new("插件","恢复内置界面","Antigravity 前端"),
        new("插件","刷新列表","重新扫描 扩展 刷新插件"),
        new("插件","打开前端扩展目录","插件目录 打开文件夹"),
        new("插件","打开旧版插件目录","旧插件目录"),
        new("关于","制作人","作者 制作团队 Ma Guanqun Codex Antigravity"),
        new("关于","独立声明","USB-IF USB Implementers Forum 关联 授权 赞助"),
    ];

    private void AddSettingsSearch(Grid host)
    {
        var box=_settingsSearch=new AutoSuggestBox{PlaceholderText="搜索设置",QueryIcon=new SymbolIcon(Symbol.Find),
            MinWidth=0,CornerRadius=new CornerRadius(8),HorizontalAlignment=HorizontalAlignment.Stretch,
            VerticalAlignment=VerticalAlignment.Top,UpdateTextOnSelect=false};
        box.ItemTemplate=(DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <TextBlock Text="{Binding}" FontSize="12" TextWrapping="Wrap" MaxWidth="136"
                         TextTrimming="None" Margin="0,5,0,5" />
            </DataTemplate>
            """);
        box.Resources.ThemeDictionaries["Light"]=new ResourceDictionary
        {
            ["TextControlBackground"]=Ui.Brush(Windows.UI.Color.FromArgb(255,235,234,240))
        };
        box.Resources.ThemeDictionaries["Dark"]=new ResourceDictionary
        {
            ["TextControlBackground"]=Ui.Brush(Windows.UI.Color.FromArgb(255,55,56,66))
        };
        AutomationProperties.SetName(box,"搜索设置");
        var status=_settingsSearchStatus=Ui.Text("",10,.85);
        status.TextWrapping=TextWrapping.Wrap;
        status.MinHeight=14;
        status.Margin=new Thickness(0,3,0,0);
        status.Visibility=Visibility.Collapsed;
        status.HorizontalAlignment=HorizontalAlignment.Stretch;
        AutomationProperties.SetLiveSetting(status,Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var search=new Grid{HorizontalAlignment=HorizontalAlignment.Stretch};
        search.RowDefinitions.Add(new(){Height=GridLength.Auto});
        search.RowDefinitions.Add(new(){Height=GridLength.Auto});
        search.Children.Add(box);Grid.SetRow(status,1);search.Children.Add(status);
        box.TextChanged+=(_,args)=>
        {
            if(args.Reason==AutoSuggestionBoxTextChangeReason.UserInput)UpdateSettingsSuggestions(box.Text);
        };
        box.QuerySubmitted+=(_,args)=>
        {
            var chose=args.ChosenSuggestion as string;
            var match=chose==null?_settingsSearchMatches.FirstOrDefault():_settingsSearchMatches.FirstOrDefault(item=>item.Label==chose);
            if(match!=null)NavigateToSettingsSearchItem(match);
        };
        var key=new KeyboardAccelerator{Key=VirtualKey.F,Modifiers=VirtualKeyModifiers.Control};
        key.Invoked+=(_,args)=>{box.Focus(FocusState.Programmatic);if(_settingsSearchMatches.Length>0)box.IsSuggestionListOpen=true;args.Handled=true;};
        Root.KeyboardAcceleratorPlacementMode=KeyboardAcceleratorPlacementMode.Hidden;
        Root.KeyboardAccelerators.Add(key);
        box.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler((_,_)=>
        {
            if(_settingsSearchMatches.Length>0&&!box.IsSuggestionListOpen)box.IsSuggestionListOpen=true;
        }),true);
        AttachSettingsEscape(box,()=>
        {
            box.Text="";UpdateSettingsSuggestions("");
        });
        host.Children.Add(search);
    }

    private void UpdateSettingsSuggestions(string query)
    {
        if(_settingsSearch is not {} box)return;
        var terms=query.Trim().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        var pluginItems=App.Instance.PluginMenus.Views(Environment.TickCount64)
            .Where(menu=>PluginMenuRegistry.ForLocation(menu.Items,"settings").Length>0)
            .Select(menu=>new SearchItem(PluginPagePrefix+menu.RegistrationId,menu.NavigationTitle,$"插件 {menu.DisplayName} {menu.NavigationDescription}"));
        _settingsSearchMatches=terms.Length==0?[]:SearchItems.Concat(pluginItems)
            .Where(item=>item.Name switch
            {
                "HDR 歌词高亮"=>App.Instance.Prefs.KaraokeHighlight,
                "HDR 歌词亮度"=>App.Instance.Prefs.KaraokeHighlight&&App.Instance.Prefs.HdrLyricHighlights,
                _=>true
            })
            .Where(item=>terms.All(term=>
            $"{item.Name} {item.Page} {item.PageLabel} {item.TabLabel} {item.Aliases}".Contains(term,StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(item=>item.Name.Equals(query.Trim(),StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(item=>item.Name.StartsWith(query.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
        box.ItemsSource=_settingsSearchMatches.Select(item=>item.Label).ToArray();
        box.IsSuggestionListOpen=_settingsSearchMatches.Length>0;
        var missing=terms.Length>0&&_settingsSearchMatches.Length==0;
        ShowSettingsSearchFeedback(missing);
    }

    private void ShowSettingsSearchFeedback(bool missing)
    {
        var message=missing?"没有找到设置项":"";
        if(_settingsSearchStatus is {} status)
        {
            status.Text=message;
            status.Visibility=missing?Visibility.Visible:Visibility.Collapsed;
        }
        if(_settingsSearch is {} box)AutomationProperties.SetHelpText(box,message);
    }

    private void NavigateToSettingsSearchItem(SearchItem match)
    {
        if(_settingsSearch is {} box){box.Text="";box.IsSuggestionListOpen=false;}
        _settingsSearchMatches=[];
        ShowSettingsSearchFeedback(false);
        Render(match.Page,match.Tab);
        var revision=_pageRevision;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
        {
            if(revision==_pageRevision&&IsOpen)BringSettingIntoView(match);
        });
    }
    private bool FocusInside(Control scope)
    {
        if(Root.XamlRoot is not {} root)return false;
        for(var focused=FocusManager.GetFocusedElement(root) as DependencyObject;focused!=null;focused=VisualTreeHelper.GetParent(focused))
            if(ReferenceEquals(focused,scope))return true;
        return false;
    }

    private void AttachSettingsEscape(Control scope,Action? beforeLeave=null)
    {
        bool composing=false,compositionEnded=false;
        TextBox? observedInput=null;
        static TextBox? FindTextBox(DependencyObject node)
        {
            for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            {
                var child=VisualTreeHelper.GetChild(node,i);
                if(child is TextBox input)return input;
                if(FindTextBox(child) is {} nested)return nested;
            }
            return null;
        }
        scope.Loaded+=(_,_)=>
        {
            var input=scope as TextBox??FindTextBox(scope);
            if(input==null||ReferenceEquals(input,observedInput))return;
            observedInput=input;
            input.TextCompositionStarted+=(_,_)=>{composing=true;compositionEnded=false;};
            input.TextCompositionEnded+=(_,_)=>
            {
                composing=false;compositionEnded=true;
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>compositionEnded=false);
            };
        };
        scope.AddHandler(UIElement.KeyDownEvent,new KeyEventHandler((_,args)=>
        {
            if(args.Key!=VirtualKey.Escape||args.Handled||composing||compositionEnded)return;
            if(scope is AutoSuggestBox {IsSuggestionListOpen:true} suggest)suggest.IsSuggestionListOpen=false;
            else{beforeLeave?.Invoke();FocusSelectedNavigation();}
            args.Handled=true;
        }),true);
    }

    private void BringSettingIntoView(SearchItem match)
    {
        static IEnumerable<FrameworkElement> LogicalChildren(FrameworkElement element) => element switch
        {
            Panel panel=>panel.Children.OfType<FrameworkElement>(),
            Border {Child:FrameworkElement child}=>[child],
            ContentControl {Content:FrameworkElement child}=>[child],
            _=>[]
        };
        static IEnumerable<FrameworkElement> VisibleElements(FrameworkElement element)
        {
            if(element.Visibility!=Visibility.Visible)yield break;
            yield return element;
            foreach(var child in LogicalChildren(element))
                foreach(var descendant in VisibleElements(child))yield return descendant;
        }
        if(_selected!=match.Page||_activeSettingsTab!=match.Tab)return;
        if(match.Page.StartsWith(PluginPagePrefix,StringComparison.Ordinal)){_pageScroll.ChangeView(null,0,null,true);return;}
        var rows=_page.Children.OfType<FrameworkElement>().SelectMany(element=>
            element is Border {Child:StackPanel group}&&ReferenceEquals(element.Tag,SettingsGroupMarker)
                ?group.Children.OfType<FrameworkElement>():[element]);
        var matches=rows.SelectMany(row=>VisibleElements(row).Select(element=>(Row:row,Element:element)))
            .Where(pair=>AutomationProperties.GetName(pair.Element)==match.Name||
                pair.Element is TextBlock label&&label.Text==match.Name||
                pair.Element is ContentControl {Content:string caption}&&caption==match.Name)
            .ToArray();
        var named=matches.FirstOrDefault(pair=>pair.Element is Control);
        var target=named.Row??matches.FirstOrDefault(pair=>pair.Row is Panel or Control).Row??matches.FirstOrDefault().Row;
        if(target==null)return;
        static Control? FindFocusable(DependencyObject element)
        {
            if(element is FrameworkElement {Visibility:Visibility.Collapsed})return null;
            if(element is Control {IsEnabled:false})return null;
            if(element is Control {IsTabStop:true} control&&element is not AutoSuggestBox)return control;
            for(var i=0;i<VisualTreeHelper.GetChildrenCount(element);i++)
                if(FindFocusable(VisualTreeHelper.GetChild(element,i)) is {} child)return child;
            return null;
        }
        FindFocusable(named.Element??target)?.Focus(FocusState.Programmatic);
        _pageScroll.UpdateLayout();
        var group=target;
        while(VisualTreeHelper.GetParent(group) is FrameworkElement parent&&parent!=_page)group=parent;
        var anchor=group.ActualHeight<=_pageScroll.ViewportHeight?group:target;
        var top=anchor.TransformToVisual(_page).TransformPoint(new Windows.Foundation.Point()).Y;
        var offset=Math.Clamp(top-6,0,Math.Max(0,_pageScroll.ScrollableHeight));
        _pageScroll.ChangeView(null,offset,null,true);
        _settingHighlightTimer?.Stop();
        RestoreSettingHighlight();
        if(target is Panel panel)
        {
            _highlightedSetting=panel;_settingBackground=panel.Background;
            panel.Background=Ui.AccentBrush(31);
        }
        else if(target is Control control){_highlightedControl=control;_controlBackground=control.Background;control.Background=Ui.AccentBrush(31);}
        if(_settingHighlightTimer==null)
        {
            _settingHighlightTimer=DispatcherQueue.CreateTimer();
            _settingHighlightTimer.IsRepeating=false;
            _settingHighlightTimer.Interval=TimeSpan.FromMilliseconds(1500);
            _settingHighlightTimer.Tick+=(_,_)=>RestoreSettingHighlight();
        }
        _settingHighlightTimer.Start();
    }
    private void RestoreSettingHighlight()
    {
        if(_highlightedSetting!=null)_highlightedSetting.Background=_settingBackground;
        if(_highlightedControl!=null)_highlightedControl.Background=_controlBackground;
        _highlightedSetting=null;_settingBackground=null;
        _highlightedControl=null;_controlBackground=null;
    }
}
