using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
namespace LumiBar;

internal sealed partial class SettingsWindow
{
    internal FrameworkElement InspectScrollArea()=>_pageScroll;
    internal bool InspectSaveWarning()=>_saveWarning.Visibility==Visibility.Visible&&_retrySave.IsEnabled&&_retrySave.IsLoaded;
    internal string InspectPage=>_selected;
    internal string InspectTaskbarStatus=>_taskbarReadout is {} v?$"{v.Status.Text} / {v.Details.Text} / {v.History.Text}":"";
    internal bool InspectTaskbarCard()
    {
        var card=_page.Children.OfType<Border>().First();
        var bottom=card.TransformToVisual(_pageScroll).TransformPoint(new Windows.Foundation.Point(0,card.ActualHeight)).Y;
        var texts=InspectSettingsElements(card).OfType<TextBlock>().ToArray();
        return bottom<=_pageScroll.ActualHeight-_pageScroll.Padding.Bottom+1&&_pageScroll.VerticalOffset<1&&
            texts.All(t=>!t.IsTextTrimmed)&&new[]{"当前状态","图标居中","图标靠左","空间不足"}.All(label=>texts.Any(t=>t.Text==label));
    }
    internal void InspectInvokeButton(string name)
    {
        var button=InspectSettingsElements().OfType<Button>().Single(button=>AutomationProperties.GetName(button)==name);
        if(FrameworkElementAutomationPeer.CreatePeerForElement(button)?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider action)
            throw new InvalidOperationException($"按钮不可用 · {name}");
        action.Invoke();
    }
    internal (bool Rounded,bool Whole,double Top,double Bottom) InspectSearchPosition()
    {
        if(_highlightedSetting is not Grid row)return default;
        var card=_page.Children.OfType<Border>().First(item=>InspectSettingsElements(item).Contains(row));
        var top=card.TransformToVisual(_pageScroll).TransformPoint(new Windows.Foundation.Point()).Y;
        var bottom=top+card.ActualHeight;
        return(row.CornerRadius.TopLeft>=6&&row.Padding.Left>=4,top>=-1&&bottom<=_pageScroll.ActualHeight+1,top,bottom);
    }
    internal bool InspectPluginStates()
    {
        // Exercise the real registry and UI bindings only. Do not activate a renderer
        // or claim a native taskbar slot during an isolated settings inspection.
        var leases=App.Instance.RendererLeases;
        var button=SettingsButton("打开界面");
        var status=Ui.Text("",12);
        const string id="settings-inspection";
        _pluginRows.Add((id,button,status));
        try
        {
            var lease=leases.Register(Environment.ProcessId,1,id,1,2,new(),Environment.TickCount64);
            UpdatePluginStatus();
            var pending=!button.IsEnabled&&status.Text.Contains("等待")&&_pluginOwner!.Text.Contains(id);
            lease.Active=true;
            UpdatePluginStatus();
            var active=!button.IsEnabled&&status.Text=="正在使用"&&_pluginOwner!.Text.EndsWith(id)&&!_pluginOwner.Text.Contains("内置");
            leases.Release("heartbeat_timeout");
            UpdatePluginStatus();
            return pending&&active&&button.IsEnabled&&status.Text.Contains("超时")&&_pluginOwner!.Text.Contains("内置");
        }
        finally
        {
            if(leases.Current?.RendererId==id)leases.Release("user_release");
            _pluginRows.RemoveAll(row=>row.Id==id);
            UpdatePluginStatus();
        }
    }
    internal void InspectSettingsPage(string page,int? tab=null)=>Render(page,tab);
    internal Dictionary<string,double> InspectSettingsRanges()=>InspectSettingsRangeControls().ToDictionary(s=>AutomationProperties.GetName(s),s=>s.Value);
    internal (int Colors,int ColorRows,double ViewportWidth) InspectAppearanceWidth()=>
        (_accentOptions.Count,_accentOptions.Select(Grid.GetRow).Distinct().Count(),_pageScroll.ViewportWidth);
    internal byte InspectPreviewGlassAlpha()=>_previewGlass.Color.A;
    internal List<FrameworkElement> InspectSettingsElements(DependencyObject? scope=null)
    {
        var elements=new List<FrameworkElement>();var seen=new HashSet<DependencyObject>();
        void Visit(DependencyObject node)
        {
            if(!seen.Add(node))return;
            if(node is FrameworkElement element)elements.Add(element);
            if(node is Panel panel)foreach(var child in panel.Children)Visit(child);
            if(node is Border {Child:{} borderChild})Visit(borderChild);
            if(node is ContentControl {Content:DependencyObject content})Visit(content);
            for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)Visit(VisualTreeHelper.GetChild(node,i));
        }
        Visit(scope??Root);return elements;
    }
    internal (string Page,int Tab,bool Found) InspectSettingsSearch(string query,string name)
    {
        _settingsSearch!.Text=query;UpdateSettingsSuggestions(query);
        var target=_settingsSearchMatches.FirstOrDefault(item=>item.Name==name);
        if(target!=null)NavigateToSettingsSearchItem(target);
        return (_selected,_activeSettingsTab,target!=null);
    }
    internal (bool Focused,bool Highlighted,bool OtherHighlighted) InspectExactSetting(string name,string other)
    {
        var controls=InspectSettingsElements(_page).OfType<Control>().ToArray();
        var target=controls.FirstOrDefault(control=>AutomationProperties.GetName(control)==name);
        var marked=(DependencyObject?)_highlightedSetting??_highlightedControl;
        var highlighted=marked==null?[]:InspectSettingsElements(marked);
        return(target!=null&&FocusInside(target),
            highlighted.Any(element=>AutomationProperties.GetName(element)==name),
            highlighted.Any(element=>AutomationProperties.GetName(element)==other));
    }
    internal (bool Sidebar,bool Stretch,bool Focused,int Rows,double StatusHeight) InspectSettingsSearchLayout()
    {
        var sidebar=InspectSettingsElements(_nav).Contains(_settingsSearch!);
        return(sidebar,_settingsSearch!.HorizontalAlignment==HorizontalAlignment.Stretch,FocusInside(_settingsSearch),Body.RowDefinitions.Count,_settingsSearchStatus!.ActualHeight);
    }
    internal (string Status,int Rows) InspectSettingsSearchMiss()
    {
        _settingsSearch!.Text="zzzz-no-setting-0781";UpdateSettingsSuggestions(_settingsSearch.Text);
        return(_settingsSearchStatus!.Text,Body.RowDefinitions.Count);
    }
    internal (double Gap,bool NoBlankFeedback,string? Fill) InspectSettingsIdleSearch()
    {
        var search=_settingsSearch!;
        var heading=(FrameworkElement)_nav.Children[1];
        var bottom=search.TransformToVisual(_nav).TransformPoint(new Windows.Foundation.Point(0,search.ActualHeight)).Y;
        var top=heading.TransformToVisual(_nav).TransformPoint(new Windows.Foundation.Point()).Y;
        var textbox=InspectSettingsElements(search).OfType<TextBox>().FirstOrDefault();
        return(top-bottom,_settingsSearchStatus!.Visibility==Visibility.Collapsed,
            (textbox?.Background as SolidColorBrush)?.Color.ToString());
    }
    internal void InspectOpenLongSuggestion()
    {
        _settingsSearch!.Focus(FocusState.Programmatic);
        _settingsSearch.Text="关闭设置后留在托盘";
        UpdateSettingsSuggestions(_settingsSearch.Text);
    }
    internal (bool Wraps,bool HasDestination,double Height) InspectLongSuggestion()
    {
        var popup=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot);
        var suggestion=popup.Where(item=>item.Child!=null)
            .SelectMany(item=>InspectSettingsElements(item.Child)).OfType<TextBlock>()
            .FirstOrDefault(text=>text.Text.StartsWith("关闭设置后留在托盘\n",StringComparison.Ordinal));
        return(suggestion?.TextWrapping==TextWrapping.Wrap&&suggestion.TextTrimming==TextTrimming.None,
            suggestion?.Text.EndsWith("常规",StringComparison.Ordinal)==true,suggestion?.ActualHeight??0);
    }
    internal void InspectSettingsClearSearch(){_settingsSearch!.Text="";UpdateSettingsSuggestions("");}
    internal (bool Duplicate,bool DirectTabs,bool FixedPreview,double PreviewY,double BodyY,int Tabs) InspectSettingsHeader()
    {
        var title=_selected switch{"天气"=>"天气胶囊","音乐与歌词"=>"音乐胶囊",_=>_selected};
        var duplicate=InspectSettingsElements(_page).OfType<TextBlock>().Any(t=>t.Text==title&&t.FontSize>=22);
        var parent=VisualTreeHelper.GetParent(_settingsTabs) as Panel;
        var direct=parent!=null&&parent.Children.FirstOrDefault()==_settingsTabs;
        var previewY=_settingsPreviewHost.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point()).Y;
        var bodyY=_pageScroll.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point()).Y;
        return(duplicate,direct,!InspectSettingsElements(_page).Contains(_settingsPreviewHost),previewY,bodyY,_settingsTabs.Children.Count);
    }
    internal object? InspectSettingsPreviewIdentity()=>_settingsPreviewHost.Children.FirstOrDefault();
    internal (bool InlineVersion,bool SingleGitHub,bool ExternalIcon) InspectAboutHero()
    {
        var elements=InspectSettingsElements(_page);
        var version=$" ({typeof(App).Assembly.GetName().Version?.ToString(3)})";
        var heading=elements.OfType<TextBlock>().FirstOrDefault(text=>
            text.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().FirstOrDefault()?.Text=="Barbarbar");
        var links=elements.OfType<Button>().Where(button=>AutomationProperties.GetName(button)=="在 GitHub 查看 Barbarbar").ToArray();
        var card=links.Length==1&&VisualTreeHelper.GetParent(links[0]) is Grid hero&&
            Grid.GetColumn(links[0])==1&&InspectSettingsElements(hero).Contains(heading!);
        return(heading?.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Any(run=>run.Text==version)==true,card,
            links.Length==1&&InspectSettingsElements(links[0]).OfType<FontIcon>().Any(icon=>icon.Glyph=="\uE8A7"));
    }
    internal (bool HeaderRemoved,bool HasContent,string[] LargeText) InspectTablessSettings()
    {
        var largeText=InspectSettingsElements(_page).OfType<TextBlock>()
            .Where(text=>text.FontSize>=20&&text.Visibility==Visibility.Visible)
            .Select(text=>text.Text).ToArray();
        var headerRemoved=_settingsHeader.Visibility==Visibility.Collapsed&&
            VisualTreeHelper.GetParent(_settingsHeader) is Grid grid&&grid.RowDefinitions[0].ActualHeight<.5;
        return(headerRemoved,_page.Children.OfType<FrameworkElement>().Any(item=>item.Visibility==Visibility.Visible),largeText);
    }
    internal void InspectSettingsRefreshPreview()=>RefreshIndependentPreview();
    internal void InspectSettingsScrollBottom()=>_pageScroll.ChangeView(null,_pageScroll.ScrollableHeight,null,true);
    internal (bool Reachable,double Height,double Viewport,double Offset,double Scrollable) InspectSettingsBodyEnd()
    {
        var last=_page.Children.OfType<FrameworkElement>().LastOrDefault(element=>element.Visibility==Visibility.Visible);
        var bottom=last==null?0:last.TransformToVisual(_pageScroll).TransformPoint(new Windows.Foundation.Point(0,last.ActualHeight)).Y;
        return(last!=null&&bottom<=_pageScroll.ActualHeight+1&&bottom>=0,_page.ActualHeight,_pageScroll.ViewportHeight,_pageScroll.VerticalOffset,_pageScroll.ScrollableHeight);
    }
    internal List<Slider> InspectSettingsRangeControls()
    {
        var values=new List<Slider>();var seen=new HashSet<DependencyObject>();
        void Visit(DependencyObject node){
            if(!seen.Add(node))return;
            if(node is Slider slider)values.Add(slider);
            if(node is Panel panel)foreach(var child in panel.Children)Visit(child);
            if(node is Border border&&border.Child!=null)Visit(border.Child);
            if(node is ContentControl content&&content.Content is DependencyObject childContent)Visit(childContent);
            for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)Visit(VisualTreeHelper.GetChild(node,i));
        }
        Visit(Body);return values;
    }
}
public partial class App
{
    private async Task InspectSettingsSync()
    {
        var results=new List<object>();var passed=true;
        void Record(string name,bool ok,object detail){results.Add(new{name,pass=ok,detail});passed&=ok;}
        try{
            ApplyTheme(true);SettingsWindow.KeepOpen=true;
            // The constructor created a hidden settings page from the initial
            // profile. Simulate an external preference update before showing it.
            SettingsWindow.InspectSettingsPage("外观",1);
            Prefs.GlassOpacity=.82;Prefs.LyricsFontSize=31;Prefs.Sensitivity=1.7;Prefs.Save();Save(persist:false);
            OpenSettings();await Task.Delay(450);
            var nav=VisibleTree(SettingsWindow.Root).OfType<Button>()
                .First(b=>AutomationProperties.GetName(b)=="音乐胶囊"&&b.IsLoaded);
            var navVisual=Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(nav);
            var motion=Prefs.Animations&&Ui.SystemAnimationsEnabled&&!AccessibilityMode.HighContrast;
            Ui.ApplyPress(nav,true);
            var animated=navVisual.TryGetAnimationController("Scale")!=null;
            nav.IsEnabled=false;
            await Task.Delay(60);
            var resetOnDisable=navVisual.Scale==System.Numerics.Vector3.One&&navVisual.TryGetAnimationController("Scale")==null;
            nav.IsEnabled=true;
            Ui.ApplyPress(nav,true);Ui.ApplyPress(nav,false);
            await Task.Delay(200);
            Record("Navigation hover, press cancellation and disabled reset",(!motion||animated)&&resetOnDisable&&
                navVisual.Scale==System.Numerics.Vector3.One&&
                (AccessibilityMode.HighContrast||nav.Resources.TryGetValue("ButtonBackgroundPointerOver",out _)),
                new{motion,animated,resetOnDisable,scale=navVisual.Scale.X});
            var searchLayout=SettingsWindow.InspectSettingsSearchLayout();
            Record("Sidebar search stretches without stealing startup focus",searchLayout.Sidebar&&searchLayout.Stretch&&!searchLayout.Focused&&searchLayout.Rows==2,new{searchLayout.Sidebar,searchLayout.Stretch,searchLayout.Focused,searchLayout.Rows});
            var idleSearch=SettingsWindow.InspectSettingsIdleSearch();
            Record("Idle search uses the grey fill and keeps its gap to navigation compact",
                idleSearch.NoBlankFeedback&&idleSearch.Gap is >=0 and <=13&&idleSearch.Fill is "#FFEBEAF0" or "#FF373842",
                new{idleSearch.Gap,idleSearch.NoBlankFeedback,idleSearch.Fill});
            var desktop=SettingsWindow.AppWindow.Presenter as OverlappedPresenter;
            var settingsHandle=WinRT.Interop.WindowNative.GetWindowHandle(SettingsWindow);
            var nativeTopmost=((long)Native.GetWindowLong(settingsHandle,-20)&8L)!=0;
            Record("Settings is a normal resizable desktop host with a task-switcher entry",SettingsWindow.IsDesktopHost&&SettingsWindow.AppWindow.IsShownInSwitchers&&desktop is {IsResizable:true,IsMinimizable:true,IsMaximizable:true,IsAlwaysOnTop:false}&&!nativeTopmost,
                new{SettingsWindow.IsDesktopHost,SettingsWindow.AppWindow.IsShownInSwitchers,nativeTopmost,presenterTopmost=desktop?.IsAlwaysOnTop,resizable=desktop?.IsResizable});
            var ranges=SettingsWindow.InspectSettingsRanges();
            var tokens=Resources.MergedDictionaries.Single(dictionary=>dictionary.Source?.OriginalString.EndsWith("GlassTokens.xaml",StringComparison.OrdinalIgnoreCase)==true);
            var contrast=(ResourceDictionary)tokens.ThemeDictionaries["HighContrast"];
            var systemKeys=new[]{"FocusStrokeColorOuterBrush","SliderTrackValueFill","SliderThumbBackground","ToggleSwitchFillOn"};
            var contrastInk=((SolidColorBrush)contrast["AccentFillColorDefaultBrush"]).Color;
            var originalAccent=AccentTheme.Current.Id;
            AccentTheme.Apply(AccentPalettes.All.First(palette=>palette.Id!=originalAccent).Id,false);
            var overridden=contrast.Select(item=>item.Key.ToString()).Where(key=>systemKeys.Contains(key)).ToArray();
            var preserved=contrastInk==((SolidColorBrush)contrast["AccentFillColorDefaultBrush"]).Color;
            AccentTheme.Apply(originalAccent,false);
            Record("Accent changes leave high-contrast focus, switches and slider resources to Windows",
                overridden.Length==0&&preserved,new{overridden,preserved});
            Record("Hidden appearance page reads current external density",ranges.TryGetValue("玻璃密度",out var density)&&Math.Abs(density-.82)<1e-8,new{shown=density,actual=Prefs.GlassOpacity});
            Record("Showing appearance does not write stale density",Math.Abs(Prefs.GlassOpacity-.82)<1e-8,new{actual=Prefs.GlassOpacity});

            SettingsWindow.InspectSettingsPage("音乐与歌词",1);await Task.Delay(200);SettingsWindow.HideImmediately();
            Prefs.LyricsFontSize=29;Prefs.Sensitivity=2.1;Prefs.Save();Save(persist:false);
            OpenSettings();await Task.Delay(450);ranges=SettingsWindow.InspectSettingsRanges();
            Record("Reopened music page reads external lyric size",ranges.TryGetValue("歌词字号",out var size)&&size==29,new{shown=size,actual=Prefs.LyricsFontSize});
            var oldRanges=SettingsWindow.InspectSettingsRangeControls();
            SettingsWindow.InspectSettingsPage("音乐与歌词",0);await Task.Delay(200);ranges=SettingsWindow.InspectSettingsRanges();
            Record("Reopened music page reads external spectrum response",ranges.TryGetValue("胶囊频谱响应",out var response)&&Math.Abs(response-2.1)<1e-8,new{shown=response,actual=Prefs.Sensitivity});
            Record("Showing music does not write stale numeric preferences",Prefs.LyricsFontSize==29&&Math.Abs(Prefs.Sensitivity-2.1)<1e-8,new{Prefs.LyricsFontSize,Prefs.Sensitivity});

            // Keep old managed controls alive after leaving their page, as a
            // queued native ValueChanged callback can do during page removal.
            oldRanges.AddRange(SettingsWindow.InspectSettingsRangeControls());
            SettingsWindow.InspectSettingsPage("外观",1);await Task.Delay(120);
            foreach(var old in oldRanges)old.Value=old.Minimum;
            await Task.Delay(350);
            Record("Detached controls cannot overwrite current preferences",Prefs.LyricsFontSize==29&&Math.Abs(Prefs.Sensitivity-2.1)<1e-8,new{Prefs.LyricsFontSize,Prefs.Sensitivity});
            var saved=Preferences.Load();Record("Persisted values survive page lifecycle",Math.Abs(saved.GlassOpacity-.82)<1e-8&&saved.LyricsFontSize==29&&Math.Abs(saved.Sensitivity-2.1)<1e-8,new{saved.GlassOpacity,saved.LyricsFontSize,saved.Sensitivity});
            var currentDensity=SettingsWindow.InspectSettingsRangeControls().Single(s=>AutomationProperties.GetName(s)=="玻璃密度");
            currentDensity.Value=.69;await Task.Delay(350);saved=Preferences.Load();
            Record("A live current-page edit still previews and persists",Math.Abs(Prefs.GlassOpacity-.69)<1e-8&&Math.Abs(saved.GlassOpacity-.69)<1e-8,new{actual=Prefs.GlassOpacity,saved=saved.GlassOpacity});
            SettingsWindow.HideImmediately();currentDensity.Value=.35;await Task.Delay(350);saved=Preferences.Load();
            Record("A hidden current-page callback cannot overwrite settings",Math.Abs(Prefs.GlassOpacity-.69)<1e-8&&Math.Abs(saved.GlassOpacity-.69)<1e-8,new{actual=Prefs.GlassOpacity,saved=saved.GlassOpacity});

            OpenSettings();await Task.Delay(250);
            var shownRevision=SettingsWindow.VisibilityRevision;
            OpenSettings();
            Record("Opening already visible settings does not replay its reveal",
                shownRevision==SettingsWindow.VisibilityRevision,new{before=shownRevision,after=SettingsWindow.VisibilityRevision});

            var glassAlpha=SettingsWindow.InspectPreviewGlassAlpha();
            var glass=SettingsWindow.InspectSettingsRangeControls().Single(s=>AutomationProperties.GetName(s)=="玻璃密度");
            glass.Value=.85;
            await Task.Delay(350);
            var denser=SettingsWindow.InspectPreviewGlassAlpha();
            Record("Live glass preview changes density",denser>glassAlpha,new{before=glassAlpha,after=denser});
            var settingsPath=Path.Combine(Preferences.DataPath,"settings.json");
            var attributes=File.GetAttributes(settingsPath);
            try
            {
                File.SetAttributes(settingsPath,attributes|FileAttributes.ReadOnly);
                glass.Value=.81;
                SettingsWindow.FlushPendingSettings();
                await Task.Delay(80);
                Record("Read-only settings report the failed write while keeping live values",
                    SettingsUnsaved&&SettingsWindow.InspectSaveWarning()&&Prefs.GlassOpacity==.81&&Preferences.Load().GlassOpacity==.85,
                    new{SettingsUnsaved,Prefs.GlassOpacity,saved=Preferences.Load().GlassOpacity});
            }
            finally{File.SetAttributes(settingsPath,attributes);}
            glass.Value=.83;
            SettingsWindow.FlushPendingSettings();
            Record("The last slider step can be flushed immediately before the debounce timer fires",
                !SettingsUnsaved&&Preferences.Load().GlassOpacity==.83,new{SettingsUnsaved,saved=Preferences.Load().GlassOpacity});
            // This probe only runs with an isolated data directory. Block replacement of the
            // actual file until the automatic retry budget is exhausted, then retry manually.
            using(var locked=new FileStream(settingsPath,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                glass.Value=.77;
                await Task.Delay(2100);
                var beforeRetry=SettingsWindow.InspectSaveWarning();
                SettingsWindow.InspectSettingsPage("关于");
                SettingsWindow.InspectInvokeButton("重试保存设置");
                await Task.Delay(100);
                Record("Locked settings keep the current edit and retry action across navigation",
                    SettingsUnsaved&&beforeRetry&&SettingsWindow.InspectSaveWarning()&&Prefs.GlassOpacity==.77&&Preferences.Load().GlassOpacity==.83,
                    new{SettingsUnsaved,beforeRetry,Prefs.GlassOpacity,saved=Preferences.Load().GlassOpacity});
            }
            SettingsWindow.InspectInvokeButton("重试保存设置");
            await Task.Delay(120);
            Record("Unlocking settings and retrying persists the latest edit and clears the warning",
                !SettingsUnsaved&&!SettingsWindow.InspectSaveWarning()&&Preferences.Load().GlassOpacity==.77,
                new{SettingsUnsaved,saved=Preferences.Load().GlassOpacity});
            SettingsWindow.HideImmediately();OpenSettings();await Task.Delay(120);
            var trayPage=SettingsWindow.InspectPage;
            OpenSettings(music:true);await Task.Delay(120);
            Record("Tray remembers About while the music command opens music settings",
                trayPage=="关于"&&SettingsWindow.InspectPage=="音乐与歌词",new{trayPage,musicPage=SettingsWindow.InspectPage});
            var windowSize=SettingsWindow.AppWindow.Size;
            var scale=Math.Max(1,Native.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(SettingsWindow))/96d);
            var work=DisplayArea.GetFromWindowId(SettingsWindow.AppWindow.Id,DisplayAreaFallback.Primary).WorkArea;
            var minimumWidth=Math.Min(work.Width,(int)Math.Round(LumiBar.SettingsWindow.DesktopMinimumWidth*scale));
            var minimumHeight=Math.Min(work.Height,(int)Math.Round(LumiBar.SettingsWindow.DesktopMinimumHeight*scale));
            SettingsWindow.AppWindow.Resize(new Windows.Graphics.SizeInt32(Math.Max(200,minimumWidth-80),Math.Max(180,minimumHeight-80)));await Task.Delay(150);
            var belowMinimum=SettingsWindow.AppWindow.Size;
            Record("Desktop presenter minimum dimensions use physical monitor pixels",desktop?.PreferredMinimumWidth==minimumWidth&&desktop?.PreferredMinimumHeight==minimumHeight,
                new{expectedWidth=minimumWidth,expectedHeight=minimumHeight,actualWidth=desktop?.PreferredMinimumWidth,actualHeight=desktop?.PreferredMinimumHeight,programmaticResizeClamped=belowMinimum.Width>=minimumWidth&&belowMinimum.Height>=minimumHeight});
            SettingsWindow.InspectSettingsPage("外观",0);await Task.Delay(150);
            var wide=SettingsWindow.InspectAppearanceWidth();
            SettingsWindow.AppWindow.Resize(new Windows.Graphics.SizeInt32(minimumWidth,minimumHeight));
            await Task.Delay(300);
            var narrow=SettingsWindow.InspectAppearanceWidth();
            var actualSize=SettingsWindow.AppWindow.Size;
            Record("Desktop minimum preserves all nine accents and a readable body",
                narrow.Colors==9&&narrow.ViewportWidth>=380&&actualSize.Width>=minimumWidth&&actualSize.Height>=minimumHeight,
                new{wide.Colors,wide.ColorRows,narrowColors=narrow.Colors,narrowRows=narrow.ColorRows,narrowViewport=narrow.ViewportWidth,width=actualSize.Width/scale,height=actualSize.Height/scale});
            var appearance=SettingsWindow.InspectSettingsElements();
            var choices=appearance.OfType<Button>().Count(button=>AutomationProperties.GetName(button).StartsWith("主题 · ",StringComparison.Ordinal));
            Record("Theme buttons expose all three accessible choices without duplicate titles",
                choices==3&&appearance.OfType<TextBlock>().All(text=>text.Text!="主题"),new{choices});
            await CaptureInspectionImage(SettingsWindow.Root,Path.Combine(Preferences.DataPath,"settings-theme.png"));
            var originalMusicWidth=Prefs.MusicWidth;Prefs.MusicWidth=340;
            SettingsWindow.InspectSettingsPage("音乐与歌词",0);SettingsWindow.InspectSettingsRefreshPreview();await Task.Delay(200);
            var previewElements=SettingsWindow.InspectSettingsElements();
            var previewRoot=previewElements.Single(element=>AutomationProperties.GetName(element)=="音乐胶囊独立预览");
            var previewCapsule=previewElements.Single(element=>AutomationProperties.GetName(element)=="音乐预览胶囊");
            var previewMusic=previewElements.OfType<MusicCapsuleContent>().Single();
            var previewModes=previewElements.OfType<Button>().Where(button=>AutomationProperties.GetName(button).StartsWith("音乐",StringComparison.Ordinal)&&AutomationProperties.GetName(button).EndsWith("预览",StringComparison.Ordinal)).ToArray();
            var previewModeBounds=previewModes.Select(button=>{var point=button.TransformToVisual(previewRoot).TransformPoint(new Windows.Foundation.Point());return new{point.X,point.Y,button.ActualWidth,button.ActualHeight};}).ToArray();
            var previewCapsuleRight=previewCapsule.TransformToVisual(previewRoot).TransformPoint(new Windows.Foundation.Point(previewCapsule.ActualWidth,0)).X;
            var sample=previewElements.OfType<TextBlock>().Single(block=>block.Text=="样例");
            Record("The example label remains visible at minimum width",sample.IsLoaded&&sample.Visibility==Visibility.Visible&&sample.ActualWidth>=20,new{sample.ActualWidth});
            Record("Maximum 340 DIP music preview stays unscaled with both mode buttons reachable at minimum size",
                Math.Abs(previewMusic.ActualWidth-340)<.1&&previewModes.Length==2&&previewModeBounds.All(bound=>bound.X>=previewCapsuleRight+1&&bound.Y>=0&&bound.ActualWidth>=20&&bound.X+bound.ActualWidth<=previewRoot.ActualWidth+1&&bound.Y+bound.ActualHeight<=previewRoot.ActualHeight+1),
                new{bodyWidth=previewMusic.ActualWidth,previewWidth=previewRoot.ActualWidth,previewHeight=previewRoot.ActualHeight,previewCapsuleRight,modes=previewModeBounds});
            var source=new Track("试听曲目","设置验收","","inspection",false,0,60,null,Microsoft.UI.Colors.CadetBlue,"settings-probe");
            Track=source;SettingsWindow.InspectSettingsRefreshPreview();await Task.Delay(100);
            SettingsWindow.InspectInvokeButton("下一首");await Task.Delay(130);
            var offered=sample.Text=="样例"&&SettingsWindow.InspectSettingsElements().OfType<Button>()
                .Any(button=>AutomationProperties.GetName(button)=="回到当前歌曲"&&button.Visibility==Visibility.Visible&&button.ActualWidth>0);
            var sampleLabel=SettingsWindow.InspectSettingsElements().OfType<Button>().Select(item=>AutomationProperties.GetName(item)??"")
                .FirstOrDefault(label=>label.EndsWith(" · Barbarbar",StringComparison.Ordinal));
            Record("Music preview announces the new sample artist",sampleLabel!=null,new{sampleLabel});
            // Marquee text has off-screen measuring visuals. Bound the test bitmap to the window.
            var bounds=SettingsWindow.Root;
            var previousClip=bounds.Clip;
            try
            {
                bounds.Clip=new RectangleGeometry{Rect=new Windows.Foundation.Rect(0,0,bounds.ActualWidth,bounds.ActualHeight)};
                await CaptureInspectionImage(bounds,Path.Combine(Preferences.DataPath,"settings-preview-sample.png"));
            }
            finally{bounds.Clip=previousClip;}
            SettingsWindow.InspectInvokeButton("回到当前歌曲");await Task.Delay(130);
            var follows=SettingsWindow.InspectSettingsElements().OfType<Button>().Any(button=>AutomationProperties.GetName(button)=="试听曲目 · 设置验收");
            Record("Preview next and return leave the original track untouched",offered&&follows&&ReferenceEquals(Track,source)&&!SettingsWindow.NeedsPreviewFrames,
                new{offered,follows,SettingsWindow.NeedsPreviewFrames});
            Track=null;
            Prefs.MusicWidth=originalMusicWidth;SettingsWindow.InspectSettingsRefreshPreview();
            SettingsWindow.InspectSettingsPage("音乐与歌词",0);await Task.Delay(150);
            var controls=SettingsWindow.InspectSettingsRangeControls();
            controls.Single(s=>AutomationProperties.GetName(s)=="展开页频谱响应").Value=1.9;
            await Task.Delay(350);
            controls.Single(s=>AutomationProperties.GetName(s)=="展开页频谱响应").StartBringIntoView(
                new BringIntoViewOptions{AnimationDesired=false,VerticalAlignmentRatio=.7});
            await Task.Delay(300);
            await App.CaptureInspectionImage(SettingsWindow.InspectScrollArea(),Path.Combine(Preferences.DataPath,"spectrum-settings.png"));
            controls.Single(s=>AutomationProperties.GetName(s)=="胶囊频谱响应").Value=.5+7*.1;
            await Task.Delay(350);
            var units=SettingsWindow.InspectSettingsElements().OfType<TextBlock>().Select(text=>text.Text).Where(value=>value.EndsWith("逻辑像素")||value.EndsWith("×")).ToArray();
            Record("Width uses logical pixels and both responses use multipliers",units.Contains($"{Prefs.MusicWidth} 逻辑像素")&&units.Contains($"{1.2:0.0}×")&&units.Contains($"{1.9:0.0}×"),new{units});
            SettingsWindow.InspectSettingsPage("音乐与歌词",1);await Task.Delay(150);
            SettingsWindow.InspectSettingsRangeControls().Single(s=>AutomationProperties.GetName(s)=="歌词字号").Value=Math.BitDecrement(26);
            await Task.Delay(400);
            saved=Preferences.Load();
            Record("Slider saves the displayed step without stray decimals",
                Prefs.Sensitivity==1.2&&saved.Sensitivity==1.2&&saved.ExpandedResponse==1.9&&Prefs.LyricsFontSize==26&&saved.LyricsFontSize==26,
                new{Prefs.Sensitivity,Prefs.LyricsFontSize,savedSensitivity=saved.Sensitivity,savedLyricsFontSize=saved.LyricsFontSize});
            ToggleSwitch LyricSwitch(string name)=>SettingsWindow.InspectSettingsElements().OfType<ToggleSwitch>()
                .Single(t=>AutomationProperties.GetName(t)==name);
            var karaoke=LyricSwitch("卡拉 OK 逐字高亮");
            var hdr=LyricSwitch("HDR 歌词高亮");
            Record("Karaoke is on and optional HDR is directly below it",karaoke.IsOn&&!hdr.IsOn&&hdr.IsEnabled&&
                hdr.TransformToVisual(karaoke).TransformPoint(new()).Y>0,new{karaoke=karaoke.IsOn,hdr=hdr.IsOn});
            Button Level(string label)=>SettingsWindow.InspectSettingsElements().OfType<Button>()
                .Single(b=>AutomationProperties.GetName(b)=="HDR 歌词亮度 · "+label);
            bool Picked(Button button)=>AutomationProperties.GetItemStatus(button)=="已选中";
            var lowButton=Level("低亮 1.3×");
            var highButton=Level("高亮 1.6×");
            var levelRow=(FrameworkElement)highButton.Parent;
            Record("HDR levels are hidden until HDR is enabled",levelRow.Visibility==Visibility.Collapsed&&
                !highButton.IsEnabled&&!SettingsWindow.InspectSettingsSearch("1.6倍","HDR 歌词亮度").Found,new{levelRow.Visibility,highButton.IsEnabled});
            hdr.IsOn=true;
            await Task.Delay(240);
            Record("HDR level defaults to high and appears directly below the switch",levelRow.Visibility==Visibility.Visible&&
                highButton.IsEnabled&&lowButton.IsEnabled&&Picked(highButton)&&!Picked(lowButton)&&
                highButton.TransformToVisual(hdr).TransformPoint(new()).Y>0&&
                Preferences.Load().HdrLyricBrightness==LyricHdrPolicy.High,
                new{levelRow.Visibility,highButton.IsEnabled,Prefs.HdrLyricBrightness});
            await CaptureInspectionImage(SettingsWindow.InspectScrollArea(),Path.Combine(Preferences.DataPath,"lyrics-hdr.png"));
            SettingsWindow.InspectInvokeButton("HDR 歌词亮度 · 低亮 1.3×");await Task.Delay(190);
            Record("Low HDR is selected and saved",Picked(lowButton)&&!Picked(highButton)&&
                Preferences.Load().HdrLyricBrightness==LyricHdrPolicy.Low,new{Prefs.HdrLyricBrightness});
            await CaptureInspectionImage(SettingsWindow.InspectScrollArea(),Path.Combine(Preferences.DataPath,"lyrics-hdr-low.png"));
            karaoke.IsOn=false;
            await Task.Delay(160);
            var hidden=hdr.Parent is FrameworkElement {Visibility:Visibility.Collapsed};
            await CaptureInspectionImage(SettingsWindow.InspectScrollArea(),Path.Combine(Preferences.DataPath,"lyrics-no-karaoke.png"));
            var hiddenSearch=SettingsWindow.InspectSettingsSearch("HDR","HDR 歌词高亮");
            var inactive=Preferences.Load();
            Record("Karaoke hides brightness, disables both levels and keeps low",levelRow.Visibility==Visibility.Collapsed&&
                !lowButton.IsEnabled&&!highButton.IsEnabled&&!SettingsWindow.InspectSettingsSearch("低亮","HDR 歌词亮度").Found&&
                inactive.HdrLyricBrightness==LyricHdrPolicy.Low,new{levelRow.Visibility,inactive.HdrLyricBrightness});
            Record("Turning karaoke off hides the HDR row and its search result",hidden&&!hdr.IsEnabled&&!hiddenSearch.Found&&
                !inactive.KaraokeHighlight&&inactive.HdrLyricHighlights,new{hidden,hdr.IsEnabled,hiddenSearch.Found});
            karaoke.IsOn=true;
            await Task.Delay(160);
            Record("Turning karaoke on restores the HDR choice",hdr.IsEnabled&&hdr.IsOn&&
                hdr.Parent is FrameworkElement {Visibility:Visibility.Visible}&&Preferences.Load().KaraokeHighlight,new{hdr.IsEnabled,hdr.IsOn});
            hdr.IsOn=false;await Task.Delay(160);
            Record("HDR off collapses the selector without forgetting low",levelRow.Visibility==Visibility.Collapsed&&
                Preferences.Load().HdrLyricBrightness==LyricHdrPolicy.Low,new{levelRow.Visibility});
            hdr.IsOn=true;await Task.Delay(220);
            Record("HDR on restores the saved low choice",levelRow.Visibility==Visibility.Visible&&Picked(lowButton)&&lowButton.IsEnabled,new{Prefs.HdrLyricBrightness});
            SettingsWindow.InspectInvokeButton("HDR 歌词亮度 · 高亮 1.6×");await Task.Delay(170);
            var foundLevel=SettingsWindow.InspectSettingsSearch("1.6倍","HDR 歌词亮度");await Task.Delay(230);
            Record("The level is searchable only when active and high survives navigation",foundLevel.Found&&foundLevel.Tab==1&&
                Picked(Level("高亮 1.6×"))&&Preferences.Load().HdrLyricBrightness==LyricHdrPolicy.High,new{foundLevel.Found,Prefs.HdrLyricBrightness});
            LyricSwitch("HDR 歌词高亮").IsOn=false;await Task.Delay(160);
            Prefs.Spectrum=false;SettingsWindow.InspectSettingsPage("音乐与歌词",0);await Task.Delay(150);
            var sensitivity=SettingsWindow.InspectSettingsRangeControls().Single(s=>AutomationProperties.GetName(s)=="胶囊频谱响应");
            Record("Disabled spectrum also disables its response slider without losing its value",!sensitivity.IsEnabled&&Math.Abs(sensitivity.Value-1.2)<.001,new{sensitivity.IsEnabled,sensitivity.Value});
            var responsePanel=(Grid)((Grid)sensitivity.Parent).Parent;
            var responseLabel=(TextBlock)responsePanel.Children[0];
            var disabledOpacity=responseLabel.Opacity;
            sensitivity.StartBringIntoView(new BringIntoViewOptions{AnimationDesired=false});
            await Task.Delay(120);
            await CaptureInspectionImage(SettingsWindow.InspectScrollArea(),Path.Combine(Preferences.DataPath,"disabled-feedback.png"));
            var spectrumSwitch=LyricSwitch("背景频谱");
            spectrumSwitch.IsOn=true;
            await Task.Delay(120);
            Record("Disabled slider label dims and returns with the control",disabledOpacity<.8&&responseLabel.Opacity==1&&sensitivity.IsEnabled,
                new{disabledOpacity,responseLabel.Opacity,sensitivity.IsEnabled});
            spectrumSwitch.IsOn=false;
            Prefs.CoverGlow=false;SettingsWindow.InspectSettingsPage("外观",1);await Task.Delay(150);
            var colors=SettingsWindow.InspectSettingsRangeControls().Where(s=>AutomationProperties.GetName(s) is "着色浓度" or "封面饱和度").ToArray();
            Record("Disabled cover glow disables both color sliders",colors.Length==2&&colors.All(s=>!s.IsEnabled),new{count=colors.Length});
            foreach(var item in new[]{
                (Query:"蒲氏风级",Name:"风速单位",Page:"天气",Tab:0),
                (Query:"m/s",Name:"风速单位",Page:"天气",Tab:0),
                (Query:"Universal Serial Bars",Name:"在 GitHub 查看 Barbarbar",Page:"关于",Tab:0),
                (Query:"USB-IF",Name:"独立声明",Page:"关于",Tab:0),
                (Query:"LumiBar",Name:"在 GitHub 查看 Barbarbar",Page:"关于",Tab:0),
                (Query:"退出 Barbarbar",Name:"退出 Barbarbar",Page:"常规",Tab:0),
                (Query:"刷新列表",Name:"刷新列表",Page:"插件",Tab:0),
                (Query:"动态光效",Name:"界面动画",Page:"外观",Tab:1),
                (Query:"薄荷绿",Name:"强调色",Page:"外观",Tab:0),
                (Query:"音乐",Name:"打开音乐浮窗",Page:"音乐与歌词",Tab:1),
                (Query:"中文字体",Name:"中文字体",Page:"外观",Tab:2),
                (Query:"显示天气胶囊",Name:"显示天气胶囊",Page:"天气",Tab:0),
                (Query:"选择城市",Name:"选择城市 / 自动定位",Page:"天气",Tab:1),
                (Query:"天气服务地址",Name:"天气服务地址",Page:"天气",Tab:2),
                (Query:"显示音乐胶囊",Name:"显示音乐胶囊",Page:"音乐与歌词",Tab:0),
                (Query:"音乐胶囊宽度",Name:"音乐胶囊宽度",Page:"音乐与歌词",Tab:0),
                (Query:"卡拉OK",Name:"卡拉 OK 逐字高亮",Page:"音乐与歌词",Tab:1),
                (Query:"HDR",Name:"HDR 歌词高亮",Page:"音乐与歌词",Tab:1),
                (Query:"自动补逐字歌词",Name:"自动补逐字歌词",Page:"音乐与歌词",Tab:1)})
            {
                var route=SettingsWindow.InspectSettingsSearch(item.Query,item.Name);await Task.Delay(180);
                if(item.Query=="USB-IF")
                {
                    var position=SettingsWindow.InspectSearchPosition();
                    Record("USB-IF search highlights the entire declaration",position.Rounded&&position.Whole,new{position.Rounded,position.Whole,position.Top,position.Bottom});
                }
                Record($"Sidebar search routes {item.Name} to its exact tab",route.Found&&route.Page==item.Page&&route.Tab==item.Tab,new{route.Found,route.Page,route.Tab});
            }
            var rowsBefore=SettingsWindow.InspectSettingsSearchLayout().Rows;
            Prefs.CoverGlow=true;
            foreach(var (name,other) in new[]{("西文字体","中文字体"),("封面饱和度","玻璃密度")})
            {
                SettingsWindow.InspectSettingsSearch(name,name);await Task.Delay(160);
                var exact=SettingsWindow.InspectExactSetting(name,other);
                Record($"Search focuses and highlights only {name}",exact.Focused&&exact.Highlighted&&!exact.OtherHighlighted,exact);
                if(name=="西文字体")
                {
                    var position=SettingsWindow.InspectSearchPosition();
                    Record("Font search keeps the entire card in view with a rounded inset",position.Rounded&&position.Whole,
                        new{position.Rounded,position.Whole,position.Top,position.Bottom});
                    await CaptureInspectionImage(SettingsWindow.Root,Path.Combine(Preferences.DataPath,"settings-font-focus.png"));
                }
            }
            SettingsWindow.InspectOpenLongSuggestion();await Task.Delay(160);
            var longSuggestion=SettingsWindow.InspectLongSuggestion();
            Record("Long search suggestion renders its name and destination on multiple lines",
                longSuggestion.Wraps&&longSuggestion.HasDestination&&longSuggestion.Height>=26,
                new{longSuggestion.Wraps,longSuggestion.HasDestination,longSuggestion.Height});
            var miss=SettingsWindow.InspectSettingsSearchMiss();await Task.Delay(100);
            var statusHeight=SettingsWindow.InspectSettingsSearchLayout().StatusHeight;
            Record("Unknown search stays inline without changing shell rows",miss.Status=="没有找到设置项"&&miss.Rows==rowsBefore&&statusHeight>=12.5,new{miss.Status,miss.Rows,statusHeight});
            SettingsWindow.InspectSettingsClearSearch();
            foreach(var page in new[]{"外观","天气","音乐与歌词"})
            {
                SettingsWindow.InspectSettingsPage(page,0);await Task.Delay(120);
                var header=SettingsWindow.InspectSettingsHeader();
                Record($"{page} starts directly with tabs and no duplicate page title",!header.Duplicate&&header.DirectTabs&&header.Tabs==(page=="音乐与歌词"?2:3),new{header.Duplicate,header.DirectTabs,header.Tabs});
                if(page=="外观")continue;
                var preview=SettingsWindow.InspectSettingsPreviewIdentity();
                for(var iteration=0;iteration<4;iteration++)SettingsWindow.InspectSettingsPage(page,iteration%2);
                await Task.Delay(160);
                var after=SettingsWindow.InspectSettingsHeader();
                Record($"{page} preview is pinned and reused across tab rebuilds",preview!=null&&ReferenceEquals(preview,SettingsWindow.InspectSettingsPreviewIdentity())&&after.FixedPreview&&Math.Abs(header.PreviewY-after.PreviewY)<1&&after.BodyY>after.PreviewY,new{after.FixedPreview,after.PreviewY,after.BodyY});
            }
            foreach(var page in new[]{"常规","任务栏","插件","关于","plugin-menu:inspection-offline"})
            {
                SettingsWindow.InspectSettingsPage(page);await Task.Delay(120);
                var layout=SettingsWindow.InspectTablessSettings();
                if(page=="任务栏")
                {
                    // Isolated frontend mode has no native reservation. Exercise the live
                    // controls with the same slot transitions as the built-in renderer.
                    var original=(Prefs.ShowWeather,Prefs.ShowMusic,Prefs.TaskbarPosition);
                    Prefs.ShowWeather=Prefs.ShowMusic=true;
                    Prefs.TaskbarPosition="Right";
                    var bar=new ScreenRect(0,1000,1920,1048);
                    CapsuleSlots Example(bool left,bool lite=false)=>SlotPlanner.Calculate(bar,left?160:1700,8,34,
                        new(lite?64:104,lite?48:238,lite, lite?136:366,false),true,dockLeft:left);
                    void Status(params string[] expected)
                    {
                        var actual=SettingsWindow.InspectTaskbarStatus;
                        Record("Taskbar status · "+string.Join(" ",expected),expected.All(actual.Contains),new{actual,Prefs.TaskbarPosition,ActiveSlots?.State});
                    }
                    async Task CaptureTaskbar(string name)
                    {
                        await Task.Delay(145);
                        Record("Taskbar card fits minimum window · "+name,SettingsWindow.InspectTaskbarCard(),new{SettingsWindow.InspectTaskbarStatus});
                        await CaptureInspectionImage(SettingsWindow.Root,Path.Combine(Preferences.DataPath,"taskbar-"+name+".png"));
                    }
                    SetSlots(Example(false));
                    Status("胶囊在右侧","完整模式","使用空白区","天气 104 px","音乐 238 px");
                    await CaptureTaskbar("right");
                    SetSlots(Example(false,true));
                    Status("胶囊在右侧","Lite","使用空白区");
                    SetSlots(Example(false,true),TaskbarState.Squeezed);
                    Status("Lite","挤压中","系统预留位");
                    await CaptureTaskbar("squeeze");
                    SetSlots(Example(false),TaskbarState.Reserved);
                    Status("完整模式","使用系统预留位");
                    SetSlots(Example(false),TaskbarState.Retained);
                    Status("沿用上次测量的位置");
                    _activeDockLeft=true;
                    SetSlots(Example(true));
                    Status("右侧空间不足，已移至左侧");
                    SettingsWindow.InspectInvokeButton("任务栏位置 · 任务栏左侧");await Task.Delay(180);
                    Status("胶囊在左侧","完整模式");
                    Record("Left taskbar choice persists",Preferences.Load().TaskbarPosition=="Left",new{Prefs.TaskbarPosition});
                    await CaptureTaskbar("left");
                    _activeDockLeft=false;
                    SetSlots(Example(false));
                    Status("左侧空间不足，已移至右侧");
                    SettingsWindow.InspectInvokeButton("任务栏位置 · 任务栏右侧");await Task.Delay(180);
                    Status("胶囊在右侧");
                    Record("Right taskbar choice persists",Preferences.Load().TaskbarPosition=="Right",new{Prefs.TaskbarPosition});
                    var hiddenSlots=new CapsuleSlots(new(null,"hidden"),new(null,"hidden"),"hidden");
                    SetSlots(hiddenSlots,TaskbarState.NoSpace);
                    Status("已隐藏","两侧都放不下 Lite");
                    await CaptureTaskbar("hidden");
                    SetSlots(hiddenSlots,TaskbarState.AutoHidden);
                    Status("任务栏已自动收起");
                    SetSlots(hiddenSlots,TaskbarState.BarHidden);
                    Status("系统任务栏不可见");
                    SetSlots(hiddenSlots,TaskbarState.Waiting);
                    Status("等待系统预留位置");
                    SetSlots(hiddenSlots,TaskbarState.Unmeasured);
                    Status("暂时无法测量空位");
                    SetSlots(Example(false));
                    SetSlots(hiddenSlots,TaskbarState.Fullscreen);
                    Status("全屏应用覆盖任务栏");
                    SetSlots(Example(false));
                    Status("上次隐藏","全屏应用覆盖任务栏","胶囊在右侧");
                    await CaptureTaskbar("recovered");
                    SetSlots(hiddenSlots with{State="unavailable"},TaskbarState.Unavailable);
                    Status("暂时无法获取任务栏位置");
                    Prefs.ShowWeather=false;
                    var prevTrack=Track;Track=null;
                    SetSlots(hiddenSlots with{State="full"});
                    Status("等待播放音乐","天气 已关闭","音乐 未检测到播放会话");
                    Track=prevTrack;
                    Prefs.ShowMusic=false;
                    SettingsWindow.UpdateTaskbarLayoutStatus();
                    Status("两个胶囊均已关闭");
                    (Prefs.ShowWeather,Prefs.ShowMusic,Prefs.TaskbarPosition)=original;
                    ActiveSlots=null;
                    LastTaskbarHide=null;
                    Prefs.Save();
                }
                if(page=="插件")Record("Renderer registration, takeover and timeout refresh plugin controls",SettingsWindow.InspectPluginStates(),new{scope="isolated registry"});
                Record($"{page} starts at usable content without a large heading or reserved header",
                    layout.HeaderRemoved&&layout.HasContent&&layout.LargeText.Length==0,
                    new{layout.HeaderRemoved,layout.HasContent,layout.LargeText});
            }
            foreach(var page in new[]{("外观",1),("天气",2),("音乐与歌词",1),("关于",0)})
            {
                SettingsWindow.InspectSettingsPage(page.Item1,page.Item2);await Task.Delay(140);
                if(page.Item1=="关于")
                {
                    ((ScrollViewer)SettingsWindow.InspectScrollArea()).ChangeView(null,0,null,true);
                    await Task.Delay(150);
                    await CaptureInspectionImage(SettingsWindow.Root,Path.Combine(Preferences.DataPath,"settings-about.png"));
                }
                SettingsWindow.InspectSettingsScrollBottom();await Task.Delay(140);
                var end=SettingsWindow.InspectSettingsBodyEnd();
                Record($"{page.Item1} final content remains reachable at desktop minimum",end.Reachable&&end.Viewport>=120,new{end.Reachable,end.Height,end.Viewport,end.Offset,end.Scrollable});
            }
            await CaptureInspectionImage(SettingsWindow.Root,Path.Combine(Preferences.DataPath,"settings-about-notice.png"));
            var notice=SettingsWindow.InspectSettingsElements().OfType<TextBlock>().SingleOrDefault(t=>t.Text==Brand.IndependenceNotice);
            Record("About displays the full USB-IF notice at minimum width",
                notice is {ActualHeight:>0,IsTextTrimmed:false,TextWrapping:TextWrapping.Wrap}&&
                notice.Text.StartsWith("Barbarbar（Universal Serial Bars）")&&notice.Text.EndsWith("USB Implementers Forum（USB-IF）无任何关联、授权或赞助关系。"),
                new{notice?.ActualHeight,notice?.IsTextTrimmed});
            var authors=SettingsWindow.InspectSettingsElements().OfType<TextBlock>().Select(t=>t.Text).ToArray();
            Record("About names all three contributors",new[]{"Ma Guanqun","Codex","Antigravity"}.All(authors.Contains),new{authors=authors.Where(t=>t is "Ma Guanqun" or "Codex" or "Antigravity").ToArray()});
            var assets=Path.Combine(AppContext.BaseDirectory,"Assets","Fonts");
            var font=new System.Windows.Media.GlyphTypeface(new Uri(Path.Combine(assets,"OPPOSans4.ttf")));
            Record("About credits OPPO Sans 4.0 and the bundled Windows font contains Chinese glyphs",
                SettingsWindow.InspectSettingsElements().OfType<Expander>().Any(e=>e.Content is StackPanel panel&&
                    panel.Children.OfType<TextBlock>().Any(t=>t.Text=="默认字体 · 中文 OPPO Sans 4.0，西文 Geist"))&&font.FamilyNames.Values.Contains("OPPO Sans 4.0")&&
                "中文雨雪".All(character=>font.CharacterToGlyphMap.ContainsKey(character))&&
                File.Exists(Path.Combine(assets,"OPPOSans4-LICENSE.txt")),
                new{families=font.FamilyNames.Values.ToArray(),font.CharacterToGlyphMap.Count});
            Record("About uses the public name and standalone tagline",SettingsWindow.Title=="Barbarbar 设置"&&
                authors.Count(t=>t=="Universal Serial Bars")==1&&!authors.Any(t=>t.Contains("LumiBar")),new{SettingsWindow.Title});
            var about=SettingsWindow.InspectAboutHero();
            Record("About places the bracketed version beside the product and has one external GitHub button",
                about.InlineVersion&&about.SingleGitHub&&about.ExternalIcon,about);
            SettingsWindow.AppWindow.Resize(windowSize);
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var hovered=typeof(WeatherWindow).GetField("_centerToggleHovered",flags)!;
            var update=typeof(WeatherWindow).GetMethod("UpdateCenterToggle",flags)!;
            var backText=(TextBlock)typeof(WeatherWindow).GetField("_backToggleText",flags)!.GetValue(WeatherWindow)!;
            var backIcon=(FontIcon)typeof(WeatherWindow).GetField("_backToggleIcon",flags)!.GetValue(WeatherWindow)!;
            hovered.SetValue(WeatherWindow,false);update.Invoke(WeatherWindow,[false,false]);
            Record("The resting return caption and glyph are translucent",Math.Abs(backText.Opacity-.64)<.001&&Math.Abs(backIcon.Opacity-.64)<.001,new{backText.Opacity});
            hovered.SetValue(WeatherWindow,true);update.Invoke(WeatherWindow,[false,false]);
            Record("The hovered return caption and glyph retain their full opacity",backText.Opacity==1&&backIcon.Opacity==1,new{backText.Opacity});
            hovered.SetValue(WeatherWindow,false);
            _lyricManager = new LyricLibraryWindow();
            await _lyricManager.Show(SettingsWindow, locate:false);
            var settingsMaterial = SettingsWindow.DesktopGlass!;
            var libraryMaterial = _lyricManager.DesktopGlass;
            var originalBackdrop = SettingsWindow.SystemBackdrop;
            foreach (var theme in new[] { "Light", "Dark" })
            {
                Prefs.Theme = theme;
                ApplyTheme(true);
                await Task.Delay(160);
                var matches = true;
                var samples = new List<double>();
                for (var step = 0; step <= 18; step++)
                {
                    Prefs.GlassOpacity = GlassDensity.Minimum + (GlassDensity.Maximum - GlassDensity.Minimum) * step / 18;
                    PreviewGlass();
                    samples.Add(settingsMaterial.Wash.Opacity);
                    matches &= Math.Abs(settingsMaterial.Wash.Opacity - libraryMaterial.Wash.Opacity) < .001;
                }
                var actual = (SettingsWindow.Root.ActualTheme).ToString();
                var washColor = ((SolidColorBrush)settingsMaterial.Wash.Background).Color;
                var libraryColor = ((SolidColorBrush)libraryMaterial.Wash.Background).Color;
                var accent = (LinearGradientBrush)settingsMaterial.Glow.Background;
                var libraryAccent = (LinearGradientBrush)libraryMaterial.Glow.Background;
                var settingsDither = settingsMaterial.Dither.Opacity;
                var libraryDither = libraryMaterial.Dither.Opacity;
                var expectedDither = theme == "Light" ? .18 : .65;
                var sameBackdrop = originalBackdrop is DesktopAcrylicBackdrop
                    && ReferenceEquals(originalBackdrop, SettingsWindow.SystemBackdrop)
                    && _lyricManager.SystemBackdrop is DesktopAcrylicBackdrop;
                Record($"{theme} native acrylic parity across changing density",
                    matches && actual == theme && washColor == libraryColor
                    && Math.Abs(settingsDither - expectedDither) < .001
                    && Math.Abs(libraryDither - expectedDither) < .001
                    && accent.GradientStops[0].Color.A == libraryAccent.GradientStops[0].Color.A
                    && sameBackdrop,
                    new { actual, wash = washColor.ToString(), libraryWash = libraryColor.ToString(), samples,
                        matches, settingsDither, libraryDither, sameBackdrop,
                        accentAlpha = accent.GradientStops[0].Color.A, libraryAccentAlpha = libraryAccent.GradientStops[0].Color.A });
            }
        }catch(Exception ex){Record("Inspection completes",false,new{error=ex.ToString()});}
        finally{
            File.WriteAllText(Path.Combine(Preferences.DataPath,"settings-sync-result.json"),JsonSerializer.Serialize(new{pass=passed,results},new JsonSerializerOptions{WriteIndented=true}));
            Exiting=true;SettingsWindow.HideImmediately();Exit();Environment.Exit(passed?0:1);
        }
    }
}
