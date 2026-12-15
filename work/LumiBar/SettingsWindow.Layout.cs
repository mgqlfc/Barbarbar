using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace LumiBar;

internal sealed partial class SettingsWindow
{
    private readonly StackPanel _settingsTabs=Ui.Row(17);
    private readonly Grid _settingsTabLine=new();
    private readonly Grid _settingsPreviewHost=new(){Visibility=Visibility.Collapsed};
    private readonly StackPanel _settingsHeader=Ui.Stack(10);
    private Grid _saveWarning=null!;
    private Button _retrySave=null!;
    private readonly Dictionary<string,int> _lastSettingsTabs=new(StringComparer.Ordinal);
    private string? _headerPage;
    private int _activeSettingsTab;
    private static string[] SettingsTabs(string page)=>page switch
    {
        "外观"=>["主题与颜色","玻璃与光效","字体"],
        "天气"=>["显示","城市","数据来源"],
        "音乐与歌词"=>["显示与频谱","歌词"],
        _=>[]
    };

    private Grid BuildSettingsShell()
    {
        Body.RowDefinitions.Add(new(){Height=GridLength.Auto});
        Body.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        var drag=new Grid{Height=44,Background=Ui.Brush(Colors.Transparent)};
        var brand=Ui.Row(9);
        brand.Margin=new Thickness(20,0,0,0);
        brand.VerticalAlignment=VerticalAlignment.Center;
        brand.Children.Add(SettingsMark(20));
        var name=Ui.Text(Brand.SettingsTitle,16);
        name.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        brand.Children.Add(name);
        drag.Children.Add(brand);
        Body.Children.Add(drag);
        var layout=new Grid{Margin=new Thickness(18,4,18,18),ColumnSpacing=16};
        layout.ColumnDefinitions.Add(new(){Width=new GridLength(190)});
        layout.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        Grid.SetRow(layout,1);
        Body.Children.Add(layout);

        var searchHost=new Grid();
        AddSettingsSearch(searchHost);
        _nav.Children.Add(searchHost);
        void Group(string title,params (string Label,string Glyph,string Key)[] links)
        {
            var heading=Ui.Text(title,11,.78);
            heading.Margin=new Thickness(9,_nav.Children.Count==1?6:12,0,2);
            _nav.Children.Add(heading);
            foreach(var (label,icon,page) in links)
            {
                var button=NavigationButton(label,icon,page);
                _navButtons.Add(button);
                _nav.Children.Add(button);
            }
        }
        Group("应用",("常规","\uE713","常规"),("外观","\uE790","外观"),("任务栏","\uE737","任务栏"));
        Group("胶囊",("天气胶囊","\uE706","天气"),("音乐胶囊","\uE8D6","音乐与歌词"));
        Group("扩展与支持",("插件","\uEA86","插件"),("关于","\uE946","关于"));
        _nav.Children.Add(_pluginNavigation);
        var navScroll=new ScrollViewer{Content=_nav,HorizontalScrollMode=ScrollMode.Disabled,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Hidden};
        layout.Children.Add(Ui.DataCard(navScroll,10,14));

        var content=new Grid();
        content.RowDefinitions.Add(new(){Height=GridLength.Auto});
        content.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        content.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var header=_settingsHeader;
        header.Margin=new Thickness(16,8,16,0);
        _settingsTabLine.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        _settingsTabLine.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        _settingsTabLine.Children.Add(_settingsTabs);
        header.Children.Add(_settingsTabLine);
        header.Children.Add(_settingsPreviewHost);
        content.Children.Add(header);
        _pageScroll=new ScrollViewer{Content=_page,Padding=new Thickness(16,16,16,16),
            HorizontalScrollMode=ScrollMode.Disabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Grid.SetRow(_pageScroll,1);
        content.Children.Add(_pageScroll);
        var message=Ui.Text("本次已生效，尚未保存",13);
        message.VerticalAlignment=VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(message,Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        _retrySave=SettingsButton("重试");
        AutomationProperties.SetName(_retrySave,"重试保存设置");
        _retrySave.Click+=(_,_)=>RetrySave();
        _saveWarning=SettingsTwoColumnRow(message,_retrySave);
        _saveWarning.Margin=new Thickness(16,4,16,12);
        Grid.SetRow(_saveWarning,2);
        content.Children.Add(_saveWarning);
        UpdateSaveStatus();
        var right=Ui.DataCard(content,0,14);
        Grid.SetColumn(right,1);
        layout.Children.Add(right);
        layout.SizeChanged+=(_,args)=>
        {
            // Displays smaller than the preferred window minimum still need usable controls.
            var compact=args.NewSize.Width<700;
            layout.ColumnDefinitions[0].Width=new GridLength(compact?152:190);
        };
        Root.KeyboardAcceleratorPlacementMode=KeyboardAcceleratorPlacementMode.Hidden;
        return drag;
    }

    private void UpdateSettingsHeader(string page,int? requestedTab)
    {
        var tabs=SettingsTabs(page);
        _activeSettingsTab=Math.Clamp(requestedTab??_lastSettingsTabs.GetValueOrDefault(page),0,Math.Max(0,tabs.Length-1));
        _lastSettingsTabs[page]=_activeSettingsTab;
        if(_headerPage!=page)
        {
            _headerPage=page;
            _settingsTabs.Children.Clear();
            if(_settingsTabLine.Children.Count>1)_settingsTabLine.Children.RemoveAt(1);
            _settingsHeader.Visibility=tabs.Length>0?Visibility.Visible:Visibility.Collapsed;
            _settingsTabs.Visibility=tabs.Length>0?Visibility.Visible:Visibility.Collapsed;
            _settingsPreviewHost.Children.Clear();
            _settingsPreviewHost.Visibility=Visibility.Collapsed;
            for(var i=0;i<tabs.Length;i++)
            {
                var index=i;
                var label=Ui.Text(tabs[i],14);
                var underline=new Border{Height=2,CornerRadius=new CornerRadius(1),Background=Ui.AccentBrush()};
                var face=Ui.Stack(3);
                face.Children.Add(label);
                face.Children.Add(underline);
                var tab=new Button{Content=face,Tag=index,MinHeight=34,Padding=new Thickness(7,4,7,2),
                    CornerRadius=new CornerRadius(7),BorderThickness=new Thickness(0),Background=Ui.Brush(Colors.Transparent)};
                AutomationProperties.SetName(tab,tabs[i]);
                Ui.PressFeedback(tab);
                if(!AccessibilityMode.HighContrast)Ui.SoftAccentHover(tab);
                tab.Click+=(_,_)=>{if(index!=_activeSettingsTab)Render(page,index);};
                _settingsTabs.Children.Add(tab);
            }
            if(page is "天气" or "音乐与歌词")
            {
                _settingsPreviewHost.Children.Add(GetIndependentPreview(page=="天气"));
                _settingsPreviewHost.Visibility=Visibility.Visible;
            }
        }
        foreach(var button in _settingsTabs.Children.OfType<Button>())
        {
            var selected=Equals(button.Tag,_activeSettingsTab);
            AutomationProperties.SetItemStatus(button,selected?"已选中":"");
            var face=(StackPanel)button.Content;
            ((TextBlock)face.Children[0]).FontWeight=selected?Microsoft.UI.Text.FontWeights.SemiBold:Microsoft.UI.Text.FontWeights.Normal;
            face.Children[1].Opacity=selected?1:0;
        }
    }

    private static Image SettingsMark(double size)=>new()
    {
        Source=new BitmapImage(new Uri("ms-appx:///Assets/LumiBar.png")),
        Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center
    };

    private static Grid SettingsTwoColumnRow(FrameworkElement left,FrameworkElement right)
    {
        var row=new Grid{ColumnSpacing=14,MinHeight=32};
        row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        row.Children.Add(left);
        Grid.SetColumn(right,1);
        row.Children.Add(right);
        return row;
    }

    private void Dropdown(string title,string[] items,int selected,Action<int> apply)
    {
        var revision=_pageRevision;
        var label=Ui.Text(title,14);
        label.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        label.VerticalAlignment=VerticalAlignment.Center;
        var choice=new ComboBox{ItemsSource=items,SelectedIndex=selected,Width=132,VerticalAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(choice,title);
        choice.SelectionChanged+=(_,_)=>
        {
            if(choice.SelectedIndex<0||!CanCommitControl(choice,revision))return;
            apply(choice.SelectedIndex);
            RefreshDependencies();
            App.Instance.Save();
        };
        _page.Children.Add(SettingsTwoColumnRow(label,choice));
    }

    private void AddSavedCityRow(City city)
    {
        var name=Ui.Text(city.Name,14);
        name.VerticalAlignment=VerticalAlignment.Center;
        var button=new Button{Content=Ui.Icon("\uE712",14),Width=32,MinHeight=32,Padding=new Thickness(0)};
        AutomationProperties.SetName(button,$"{city.Name}的选项");
        ToolTipService.SetToolTip(button,$"{city.Name}的选项");
        var menu=new MenuFlyout();
        var select=new MenuFlyoutItem{Text="查看此城市"};
        select.Click+=(_,_)=>{App.Instance.SelectCity(city);App.Instance.OpenWeather();};
        var remove=new MenuFlyoutItem{Text="移除收藏"};
        remove.Click+=(_,_)=>{App.Instance.RemoveSavedCity(city);Render("天气",1);};
        menu.Items.Add(select);
        menu.Items.Add(remove);
        button.Flyout=menu;
        Ui.PressFeedback(button);
        _page.Children.Add(SettingsTwoColumnRow(name,button));
    }

    private static readonly object CollapsibleSetting=new();
    private void SettingsGroup(string? title,Action add)
    {
        if(title!=null)Section(title);
        var start=_page.Children.Count;
        add();
        var content=Ui.Stack(0);
        while(_page.Children.Count>start)
        {
            var item=_page.Children[start];
            _page.Children.RemoveAt(start);
            var separator=content.Children.Count>0?new Border{Height=1,Background=Ui.Brush(ColorHelper.FromArgb(24,128,128,128))}:null;
            if(separator!=null)content.Children.Add(separator);
            // Preserve the old 9 DIP spacing while giving search a rounded inset.
            var row=new Grid{Padding=new Thickness(5),Margin=new Thickness(-5,4,-5,4),CornerRadius=new CornerRadius(8)};
            row.Children.Add(item);
            // A collapsed setting should leave neither padding nor a second divider.
            void SyncVisibility()
            {
                row.Visibility=item.Visibility;
                if(separator!=null)separator.Visibility=item.Visibility;
            }
            if(item is FrameworkElement setting&&ReferenceEquals(setting.Tag,CollapsibleSetting))
            {
                SyncVisibility();
                item.RegisterPropertyChangedCallback(UIElement.VisibilityProperty,(_,_)=>SyncVisibility());
            }
            content.Children.Add(row);
        }
        if(content.Children.Count>0)
        {
            var card=Ui.DataCard(content,13,11);
            card.Tag=SettingsGroupMarker;
            _page.Children.Add(card);
        }
    }

    private void AddSettingsAbout(App app)
    {
        var intro=Ui.Row(16);
        intro.Children.Add(SettingsMark(58));
        var name=Ui.Stack(5);
        var product=Ui.Text("",16);
        product.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        product.Inlines.Add(new Run{Text=Brand.Name});
        var version=typeof(App).Assembly.GetName().Version?.ToString(3);
        if(!string.IsNullOrEmpty(version))
            product.Inlines.Add(new Run{Text=$" ({version})",FontSize=12,FontWeight=Microsoft.UI.Text.FontWeights.Normal});
        name.Children.Add(product);
        name.Children.Add(Ui.Text(Brand.Tagline,13,.78));
        name.VerticalAlignment=VerticalAlignment.Center;
        intro.Children.Add(name);
        var hero=new Grid();
        hero.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        hero.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        hero.Children.Add(intro);
        var github=SettingsButton("GitHub");
        var githubLabel=Ui.Row(6);
        githubLabel.Children.Add(Ui.Text("GitHub",13));
        githubLabel.Children.Add(Ui.Icon("\uE8A7",12));
        github.Content=githubLabel;
        github.VerticalAlignment=VerticalAlignment.Center;
        AutomationProperties.SetName(github,Brand.GitHubLabel);
        ToolTipService.SetToolTip(github,Brand.GitHubLabel);
        github.Click+=(_,_)=>_=Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/mgqlfc/LumiBar-public"));
        Grid.SetColumn(github,1);
        hero.Children.Add(github);
        _page.Children.Add(Ui.DataCard(hero,18,12));

        Section("制作团队");
        var authors=new Grid{ColumnSpacing=14};
        var credits=new[]{("Ma Guanqun","产品与设计"),("Codex","开发与实机验收"),("Antigravity","前端协作与质检")};
        for(var index=0;index<credits.Length;index++)
        {
            authors.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            var credit=Ui.Stack(5);
            var person=Ui.Text(credits[index].Item1,16);
            person.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
            credit.Children.Add(person);
            credit.Children.Add(Ui.Text(credits[index].Item2,12,.78));
            Grid.SetColumn(credit,index);
            authors.Children.Add(credit);
        }
        AutomationProperties.SetName(authors,"制作人");
        _page.Children.Add(Ui.DataCard(authors,16,11));

        SettingsGroup("技术栈",()=>
        {
            AboutItem("前端",app.ExternalRendererActive?$"外部前端 · {app.RendererLeases.Current!.RendererId}":"WinUI 3 · Windows App SDK");
            AboutItem("后端","C# · .NET 8 · C++ 原生任务栏组件");
        });
        var sources=Ui.Stack(10);
        sources.Children.Add(Ui.Text("天气与空气 · 和风天气、Open-Meteo、MET Norway",13));
        sources.Children.Add(Ui.Text("媒体与歌词 · Windows 系统媒体会话、WASAPI、在线歌词及本地 LRC / TTML",13));
        sources.Children.Add(Ui.Text($"默认字体 · 中文 {FontDefaults.Chinese}，西文 {FontDefaults.Western}",13));
        sources.Children.Add(Ui.Text("OPPO Sans 字体版权归 OPPO 广东移动通信有限公司所有。",12,.8));
        _page.Children.Add(new Expander{Header="数据来源与字体",Content=sources,HorizontalAlignment=HorizontalAlignment.Stretch});

        SettingsGroup("独立声明",()=>
        {
            var notice=Ui.Text(Brand.IndependenceNotice,13,.88);
            notice.IsTextSelectionEnabled=true;
            AutomationProperties.SetName(notice,"独立声明");
            _page.Children.Add(notice);
        });
    }
}
