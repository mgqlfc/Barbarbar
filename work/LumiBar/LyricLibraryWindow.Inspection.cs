using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace LumiBar;

internal sealed partial class LyricLibraryWindow
{
    private sealed record InspectionCase(string Name,bool Pass,object? Detail);
    private Func<LyricLibraryEntry,LyricSearchTerms,bool,CancellationToken,
        Task<(LyricCandidate[] Items,bool PartialFailure)>>? _candidateSearchInspection;

    internal async Task RunLibraryInspection(string outputPath)
    {
        if(!App.FrontendBackend||string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LUMIBAR_DATA_DIR")))
            throw new InvalidOperationException("Library inspection requires isolated frontend-backend mode.");
        var libraryDirectory=Path.Combine(Preferences.DataPath,"lyric-library");
        if(Directory.Exists(libraryDirectory)&&Directory.EnumerateFiles(libraryDirectory,"*.json").Any())
            throw new InvalidOperationException("Use a new data directory for the library inspection.");

        var checks=new List<InspectionCase>();
        void Record(string name,bool pass,object? detail=null)=>checks.Add(new(name,pass,detail));
        async Task Step(string name,Func<Task> run)
        {
            App.Trace("library-inspection",name);
            try{await run();}
            catch(Exception error){Record(name,false,error.ToString());}
        }
        var cover=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"Assets","weather-icons-clean.png"));
        Track Sample(string key,string title,double duration=182)=>new(title,"LumiBar Ensemble",
            "Library inspection","cloudmusic.exe",false,10,duration,cover,Windows.UI.Color.FromArgb(255,81,142,217),key,
            Kind:PlaybackKind.Music);
        var music=Sample("library-inspection-music","City Lights");
        var duplicate=Sample("library-inspection-duplicate","City Lights",186);
        var plain=Sample("library-inspection-plain","Moonlit Glass");
        var blocked=Sample("library-inspection-video","Video without lyric access",0) with
            {Kind=PlaybackKind.Video,Source="msedge.exe",BrowserSite=BrowserMediaSite.Video};
        var words=new LyricWord[]{new(6,7,"City "),new(7,8,"lights"),new(8,9," return")};
        var openingLines=new[]
        {
            new LyricLine(6,"City lights return",words,9,"城市灯火归来","网易云音乐"),
            new LyricLine(12,"Meet me on the bridge",Translation:"在桥上等我"),
            new LyricLine(18,"The river takes us home"),
            new LyricLine(24,"A window stays open"),
            new LyricLine(30,"Can you see the light again?")
        };
        var timed=openingLines.Concat(Enumerable.Range(0,10).Select(index=>new LyricLine(36+index*4,
            index==9?"Last line in complete preview":$"Another verse from the bridge {index+1}"))
            .Select(line=>line with{Words=[new(line.Seconds,line.Seconds+1,line.Text[..5]),
                new(line.Seconds+1,line.Seconds+3,line.Text[5..])],VocalEnd=line.Seconds+3})).ToArray();
        var initialTheme=Owner.Prefs.Theme;
        var initialTrack=Owner.Track;
        var initialAutoLyrics=Owner.Prefs.AutoLyrics;
        Owner.Prefs.AutoLyrics=false;
        var anchor=Owner.MusicWindow;
        var previousCandidateSearch=_candidateSearchInspection;
        _candidateSearchInspection=(recording,terms,_,token)=>Service.SearchCandidates(recording,terms,false,token);
        try
        {
            await Step("空库与不可定位媒体",async()=>
            {
                var empty=new LyricLibraryWindow();
                Owner.Track=blocked;
                Directory.CreateDirectory(libraryDirectory);
                var busy=Path.Combine(libraryDirectory,"inspection-held.json");
                using(var held=File.Open(busy,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
                {
                    await empty.Show(anchor,false);
                    var warned=await WaitForInspection(()=>empty._readWarning.Visibility==Visibility.Visible&&
                        empty._readRetry.IsEnabled&&empty._readRetry.IsLoaded&&empty._songEmptyPanel.Visibility==Visibility.Collapsed);
                    Record("曲库文件占用时提供重试，不误报空库或显示清除筛选",warned&&empty._clearFilters.Visibility==Visibility.Collapsed);
                }
                File.Move(busy,busy+".done");
                if(empty._readRetry.IsEnabled&&empty._readWarning.Visibility==Visibility.Visible)InvokeInspectionButton(empty._readRetry);
                Record("解除占用后重试恢复正常空库",await WaitForInspection(()=>empty._readWarning.Visibility==Visibility.Collapsed&&
                    empty._songEmptyPanel.Visibility==Visibility.Visible&&empty._clearFilters.Visibility==Visibility.Collapsed));
                await empty.Show(anchor,true);
                var loaded=await WaitForInspection(()=>empty._root.IsLoaded&&empty._root.ActualWidth>0);
                var left=empty._songsEmpty.Visibility==Visibility.Visible&&!string.IsNullOrWhiteSpace(empty._songsEmpty.Text);
                var right=empty._timelineEmpty.Visibility==Visibility.Visible&&!string.IsNullOrWhiteSpace(empty._timelineEmpty.Text);
                Record("首次定位失败仍显示双窗格空态",loaded&&left&&right&&empty._entry==null,
                    new{loaded,left,right,width=empty._root.ActualWidth,visible=empty.IsOpen,feedback=empty._feedback.Text});
                empty.AppWindow.Hide();
            });

            var entry=Service.Observe(music);
            entry=Service.Library.Replace(entry,entry with{Source="逐字歌词 · 网易云音乐",Lines=timed,Locked=true});
            Service.Observe(duplicate);
            Service.Observe(plain);
            var imported=Path.Combine(Preferences.DataPath,"lyrics-imported");
            Directory.CreateDirectory(imported);
            File.WriteAllText(Path.Combine(imported,LyricLibraryStore.FileToken(music.Key)+".ttml"),LyricDocument.Export(timed,true));

            var alternative=timed.Select((line,index)=>line with
            {
                Text=index==0?"Alternative lyric source":line.Text,
                Translation=null,
                TranslationSource=null
            }).ToArray();
            File.WriteAllText(Path.Combine(imported,LyricLibraryStore.FileToken(music.Key)+".lrc"),
                LyricDocument.Export(alternative,false));
            var cached=LyricLibraryStore.CacheFile(Preferences.DataPath,music.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
            File.WriteAllText(cached,"[00:01.00]A third source from the lyric cache");

            Record("窗口不在正文显示父级快捷键提示，Ctrl+F 搜索快捷键仍保留",
                _root.KeyboardAcceleratorPlacementMode==KeyboardAcceleratorPlacementMode.Hidden&&
                _root.KeyboardAccelerators.Any(key=>key.Key==Windows.System.VirtualKey.F&&
                    key.Modifiers==Windows.System.VirtualKeyModifiers.Control));

            await Step("冷启动候选弹窗",async()=>
            {
                Owner.Track=music with{Playing=true};
                Owner.Prefs.Theme="Dark";
                var previousAccent=AccentTheme.Current.Id;
                AccentTheme.Apply("berry",false);
                var onlineSearches=0;
                var previousSearch=_candidateSearchInspection;
                var releaseSearch=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var failRefresh=false;
                var onlineScenario=0;
                _candidateSearchInspection=async(recording,terms,online,token)=>
                {
                    if(online)
                    {
                        Interlocked.Increment(ref onlineSearches);
                        await releaseSearch.Task.WaitAsync(token);
                        if(failRefresh)throw new IOException("Inspection: source unavailable");
                        if(onlineScenario!=0)
                        {
                            var (local,_)=await Service.SearchCandidates(recording,terms,false,token);
                            if(onlineScenario==2)return(local.Take(1).ToArray(),true);
                            var example=local[0] with{Source="测试在线来源",OriginalLines=local[0].Lines.ToArray(),
                                Lines=local[0].Lines.Select(line=>line with{Words=line.Words?.ToArray()}).ToArray(),
                                SavedKey=null,CatalogId="inspection"};
                            return (local.Append(example).ToArray(),false);
                        }
                    }
                    return await Service.SearchCandidates(recording,terms,false,token);
                };
                var opening=Show(anchor,true,true);
                ContentDialog? dialog=null;
                try
                {
                    var shown=await WaitForInspection(()=> (dialog=InspectionPopup()) is {ActualWidth:>0});
                    if(!shown||dialog==null)
                    {
                        Record("音乐浮窗入口直接显示选词弹窗",false,new{loaded=_root.IsLoaded,feedback=_feedback.Text});
                        return;
                    }
                    var content=(FrameworkElement)dialog.Content;
                    await WaitForInspection(()=>content.ActualWidth>0);
                    var buttons=InspectionTree(content).OfType<Button>().Where(button=>
                        InspectionButtonLabel(button) is "刷新来源" or "恢复自动匹配" or "本地版本").ToArray();
                    await WaitForInspection(()=>buttons.All(button=>button.ActualWidth>0));
                    var bounds=buttons.Select(button=>
                    {
                        var position=button.TransformToVisual(content).TransformPoint(new(0,0));
                        return new{label=InspectionButtonLabel(button),left=position.X,right=position.X+button.ActualWidth,
                            width=button.ActualWidth};
                    }).ToArray();
                    Record("冷启动选词弹窗宽度与三个操作按钮实测",content.ActualWidth>=320&&bounds.Length==3&&
                        bounds.All(button=>button.width>=56&&button.left>=-1&&button.right<=content.ActualWidth+1),
                        new{dialog=dialog.ActualWidth,content=content.ActualWidth,bounds});
                    var frame=InspectionTree(dialog).OfType<Border>()
                        .FirstOrDefault(element=>element.Name=="BackgroundElement");
                    await WaitForInspection(()=>Volatile.Read(ref onlineSearches)==1);
                    var pendingHeight=content.ActualHeight;
                    var placeholder=InspectionTree(content).OfType<FrameworkElement>().Any(e=>
                        Equals(e.Tag,"candidate-loading")&&IsVisibleInside(e,content));
                    await App.CaptureInspectionImage(content,Path.Combine(Preferences.DataPath,"candidate-loading.png"));
                    releaseSearch.TrySetResult();
                    var expandedSize=await WaitForInspection(()=>content.ActualHeight is >=430 and <=485);
                    Record("新版选词弹窗宽高在预期预算内",expandedSize&&content.ActualWidth is >=480 and <=513&&
                        (frame==null||frame.ActualWidth<=566&&frame.ActualHeight<=630),
                        new{width=content.ActualWidth,height=content.ActualHeight,frameWidth=frame?.ActualWidth,
                            frameHeight=frame?.ActualHeight});
                    Record("首次选词弹窗继承深色主题",dialog.RequestedTheme==ElementTheme.Dark&&dialog.ActualTheme==ElementTheme.Dark,
                        new{requested=dialog.RequestedTheme.ToString(),actual=dialog.ActualTheme.ToString()});

                    var preview=InspectionTree(content).OfType<ListView>()
                        .Single(item=>AutomationProperties.GetName(item)=="完整歌词预览");
                    var candidates=InspectionTree(content).OfType<ListView>()
                        .Single(item=>AutomationProperties.GetName(item)=="歌词候选版本");
                    var score=InspectionTree(content).OfType<TextBlock>()
                        .FirstOrDefault(item=>Equals(item.Tag,"lyric-candidate-score")||
                            AutomationProperties.GetName(item)=="歌词评分详情");
                    var fullPreview=await WaitForInspection(()=>preview.Items.Count==timed.Length&&candidates.Items.Count>=3);
                    var refreshSources=FindInspectionButton(content,"刷新来源");
                    var onlineInitial=await WaitForInspection(()=>Volatile.Read(ref onlineSearches)==1&&refreshSources?.IsEnabled==true);
                    Record("首屏查询与结果等高，慢请求有占位",placeholder&&Math.Abs(pendingHeight-content.ActualHeight)<=2,
                        new{placeholder,pendingHeight,readyHeight=content.ActualHeight});
                    await App.CaptureInspectionImage(content,Path.Combine(Preferences.DataPath,"candidate-ready.png"));
                    Record("打开切换歌词即查找在线来源，本地已有歌词也不跳过",onlineInitial&&fullPreview,
                        new{onlineRequests=onlineSearches,candidates=candidates.Items.Count});
                    Record("刷新来源使用简短提示且不会默认选用歌词",refreshSources!=null&&
                        Equals(ToolTipService.GetToolTip(refreshSources),"重新查找在线歌词")&&
                        dialog.DefaultButton==ContentDialogButton.None,
                        new{label=refreshSources==null?null:InspectionButtonLabel(refreshSources),
                            tooltip=refreshSources==null?null:ToolTipService.GetToolTip(refreshSources)?.ToString(),
                            defaultButton=dialog.DefaultButton.ToString()});
                    var localVersions=FindInspectionButton(content,"本地版本");
                    Record("本地版本说明缓存和导入范围",localVersions!=null&&
                        Equals(ToolTipService.GetToolTip(localVersions),"查看已缓存或导入的歌词"));
                    if(refreshSources is {IsEnabled:true})InvokeInspectionButton(refreshSources);
                    var refreshed=await WaitForInspection(()=>Volatile.Read(ref onlineSearches)==2&&
                        refreshSources?.IsEnabled==true&&preview.Items.Count==timed.Length);
                    Record("刷新来源重新发出在线查询并保留完整候选预览",refreshed,new{onlineRequests=onlineSearches});
                    failRefresh=true;
                    var sourceKeyboard=refreshSources?.Focus(FocusState.Keyboard)==true;
                    if(refreshSources is {IsEnabled:true})InvokeInspectionButton(refreshSources);
                    var retained=await WaitForInspection(()=>Volatile.Read(ref onlineSearches)==3&&refreshSources?.IsEnabled==true&&
                        IsVisibleInside(preview,content)&&IsVisibleInside(candidates,content)&&
                        preview.Items.Count==timed.Length&&candidates.SelectedIndex>=0&&
                        InspectionTree(content).OfType<TextBlock>().Any(block=>block.Text.Contains("保留上次")));
                    Record("刷新异常保留可见的相同查询结果并允许重试",retained,new{onlineSearches,candidates.SelectedIndex});
                    Record("键盘刷新来源失败后可直接按空格重试",sourceKeyboard&&refreshSources?.FocusState==FocusState.Keyboard,
                        new{sourceKeyboard,after=refreshSources?.FocusState.ToString()});
                    failRefresh=false;
                    if(refreshSources is {IsEnabled:true})InvokeInspectionButton(refreshSources);
                    Record("重试后恢复预览",await WaitForInspection(()=>Volatile.Read(ref onlineSearches)==4&&
                        refreshSources?.IsEnabled==true&&preview.Items.Count==timed.Length));
                    var localCount=candidates.Items.Count;
                    async Task<bool> RefreshScenario(int mode)
                    {
                        onlineScenario=mode;
                        var before=Volatile.Read(ref onlineSearches);
                        if(refreshSources is not {IsEnabled:true})return false;
                        InvokeInspectionButton(refreshSources);
                        return await WaitForInspection(()=>Volatile.Read(ref onlineSearches)==before+1&&refreshSources.IsEnabled);
                    }
                    var mixed=await RefreshScenario(1)&&candidates.Items.Count==localCount+1;
                    if(mixed)candidates.SelectedIndex=localCount;
                    await Task.Delay(60);
                    var originalRows=preview.ItemsSource;
                    var kept=mixed&&await RefreshScenario(2)&&candidates.Items.Count==localCount+1&&
                        candidates.SelectedIndex==localCount&&ReferenceEquals(originalRows,preview.ItemsSource)&&dialog.IsPrimaryButtonEnabled;
                    Record("在线源断网只返回现用版时保留选中项和原预览",kept,
                        new{localCount,count=candidates.Items.Count,candidates.SelectedIndex});
                    var stable=await RefreshScenario(1)&&candidates.SelectedIndex==localCount&&ReferenceEquals(originalRows,preview.ItemsSource);
                    Record("同条件刷新成功后仍选中同一版本",stable,new{candidates.SelectedIndex});
                    await RefreshScenario(0);
                    candidates.SelectedIndex=0;
                    var sourceViewport=InspectionTree(candidates).OfType<ScrollViewer>().FirstOrDefault();
                    var thirdVisible=await WaitForInspection(()=>sourceViewport is {ViewportHeight:>0}&&
                        candidates.ContainerFromIndex(0) is ListViewItem firstItem&&
                        candidates.ContainerFromIndex(2) is ListViewItem {ActualHeight:>0} thirdItem&&
                        firstItem.TransformToVisual(sourceViewport).TransformPoint(new(0,0)).Y>=-1&&
                        thirdItem.TransformToVisual(sourceViewport).TransformPoint(new(0,thirdItem.ActualHeight)).Y<=sourceViewport.ViewportHeight+1);
                    Record("三个歌词来源同时完整可见",fullPreview&&thirdVisible,
                        new{count=candidates.Items.Count,available=sourceViewport?.ViewportHeight,extent=sourceViewport?.ExtentHeight});
                    ScrollViewer? previewScroll=null;
                    if(fullPreview)await WaitForInspection(()=>
                        (previewScroll=InspectionTree(preview).OfType<ScrollViewer>().FirstOrDefault())?.ScrollableHeight>0);
                    var hasTranslation=preview.Items.FirstOrDefault() is LineRow first&&first.Translation==timed[0].Translation;
                    Record("歌词来源列表显示固定类型与译文标签",
                        candidates.Items.OfType<CandidateRow>().Any(row=>row.Format=="逐字"&&row.HasTranslation)&&
                        candidates.Items.OfType<CandidateRow>().Any(row=>row.Format=="逐行")&&
                        InspectionTree(candidates).Any(node=>AutomationProperties.GetName(node)=="有译文"));
                    content.UpdateLayout();
                    var initialTop=ScoreTop();
                    var initialScore=score?.Text??"";
                    Record("现用版置顶且不对自身打分或重复锁定",initialScore.Contains("排序依据")&&initialScore.Contains("现用版")&&initialScore.Contains("未记录")&&!dialog.IsPrimaryButtonEnabled,
                        initialScore);

                    var initialPreviewReady=fullPreview&&await WaitForInspection(()=>VisibleLyricRows(preview)>=2);
                    Record("宽窗选词时初始预览至少完整显示两句歌词",initialPreviewReady,
                        new{visibleRows=VisibleLyricRows(preview),previewHeight=preview.ActualHeight,
                            viewport=previewScroll?.ViewportHeight});
                    var scroll=InspectionTree(dialog).OfType<ScrollViewer>().FirstOrDefault(element=>element.Name=="ContentScrollViewer");
                    var bodyChrome=scroll?.Content as Grid;
                    var footer=InspectionTree(dialog).OfType<Grid>().FirstOrDefault(element=>element.Name=="CommandSpace");
                    static Windows.UI.Color? ColorOf(Brush? brush)=>(brush as SolidColorBrush)?.Color;
                    var bodyColor=ColorOf(bodyChrome?.Background);
                    var frameColor=ColorOf(frame?.Background);
                    var footerColor=ColorOf(footer?.Background);
                    Record("选词弹窗正文和按钮区使用同一底色且无分隔线",bodyChrome!=null&&footer!=null&&
                        bodyColor?.A==0&&frameColor!=null&&footerColor==frameColor&&
                        bodyChrome.BorderThickness.Left==0&&bodyChrome.BorderThickness.Top==0&&
                        bodyChrome.BorderThickness.Right==0&&bodyChrome.BorderThickness.Bottom==0,
                        new{bodyColor=bodyColor?.ToString(),frameColor=frameColor?.ToString(),
                            footerColor=footerColor?.ToString(),separator=bodyChrome?.BorderThickness.Bottom});
                    var actions=InspectionTree(footer).OfType<Button>().Where(button=>
                        button.Name is "PrimaryButton" or "SecondaryButton" or "CloseButton").ToArray();
                    var states=new List<object>();
                    var expectedTheme=AccentTheme.Current;
                    var expectedStop=AccentTheme.Color(expectedTheme.Middle,42);
                    var correctColors=actions.Length==3;
                    foreach(var action in actions)
                    {
                        var presenter=InspectionTree(action).OfType<ContentPresenter>()
                            .FirstOrDefault(item=>item.Name=="ContentPresenter");
                        var changed=VisualStateManager.GoToState(action,"PointerOver",false);
                        var grad=presenter?.Background as LinearGradientBrush;
                        var actual=grad is {GradientStops.Count:>=2}?grad.GradientStops[1].Color:(Windows.UI.Color?)null;
                        correctColors&=changed&&actual==expectedStop;
                        states.Add(new{action.Name,changed,actual=actual?.ToString()});
                        VisualStateManager.GoToState(action,"Normal",false);
                    }
                    Record("选词底部三个按钮的悬停色跟随设置强调色",correctColors,
                        new{palette=expectedTheme.Id,expected=expectedStop.ToString(),states});

                    if(fullPreview)preview.ScrollIntoView(preview.Items[^1]);
                    var finalLineVisible=await WaitForInspection(()=>previewScroll?.VerticalOffset>0&&
                        InspectionTree(preview).OfType<TextBlock>().Any(text=>text.Text==timed[^1].Text&&text.ActualHeight>0));
                    Record("本地候选预览保留译文并能滚到末句",fullPreview&&hasTranslation&&finalLineVisible,
                        new{fullPreview,hasTranslation,finalLineVisible,offset=previewScroll?.VerticalOffset});
                    var scrolledTop=ScoreTop();
                    Record("歌词滚到底后评分详情仍固定在预览顶部",finalLineVisible&&ScoreVisibleAboveLyrics()&&
                        Math.Abs(scrolledTop-initialTop)<=1&&score?.Text==initialScore,
                        new{initialTop,scrolledTop,scoreHeight=score?.ActualHeight,scrollOffset=previewScroll?.VerticalOffset});

                    var alternativeIndex=Array.FindIndex(candidates.Items.OfType<CandidateRow>().ToArray(),row=>row.Format=="逐行");
                    if(alternativeIndex>0)candidates.SelectedIndex=alternativeIndex;
                    var changedSource=await WaitForInspection(()=>alternativeIndex>0&&candidates.SelectedIndex==alternativeIndex&&
                        preview.Items.FirstOrDefault() is LineRow row&&row.Text==alternative[0].Text&&
                        score?.Text is {Length:>0} explanation&&explanation!=initialScore);
                    await Task.Delay(90);
                    var changedTop=ScoreTop();
                    Record("切换来源时评分随候选更新且保持在顶部",changedSource&&ScoreVisibleAboveLyrics()&&
                        Math.Abs(changedTop-initialTop)<=1&&score?.Text.Contains("/100")==true,
                        new{initialTop,changedTop,initialScore,updatedScore=score?.Text,changedSource});

                    var scores=candidates.Items.OfType<CandidateRow>().Skip(1).ToArray();
                    Record("综合评分按整数显示，逐字版本领先逐行版本，预览列出各项得分",
                        scores.All(item=>int.TryParse(item.Score,out var n)&&n is >=0 and <=100)&&
                        scores.FirstOrDefault()?.Format=="逐字"&&scores.Any(item=>item.Format=="逐行"&&item.Score=="80")&&
                        scores.Select(c=>int.Parse(c.Score)).SequenceEqual(scores.Select(c=>int.Parse(c.Score)).OrderDescending())&&
                        score?.Text.Contains("综合评分 80/100")==true&&score.Text.Contains("歌曲 60 · 逐行 20 · 逐字 0 · 译文 0"),
                        new{grades=scores.Select(item=>new{item.Format,item.Score,item.Grade}),explanation=score?.Text});
                    await App.CaptureInspectionImage(content,Path.Combine(Preferences.DataPath,"candidate-grades.png"));
                    var flag=FindInspectionButton(content,"标错");
                    var keyFocus=flag?.Focus(FocusState.Keyboard)==true;
                    if(flag is {IsEnabled:true})InvokeInspectionButton(flag);
                    var marked=await WaitForInspection(()=>FindInspectionButton(content,"撤销标错") is {IsEnabled:true}
                        &&!dialog.IsPrimaryButtonEnabled&&Service.Library.Find(music.Key)?.ExcludedLyrics?.Length==1);
                    bool SelectionInView()
                    {
                        if(candidates.ContainerFromIndex(candidates.SelectedIndex) is not ListViewItem {ActualHeight:>0} row)return false;
                        var top=row.TransformToVisual(candidates).TransformPoint(new(0,0)).Y;
                        return top>=-1&&top+row.ActualHeight<=candidates.ActualHeight+1;
                    }
                    async Task<bool> SelectionSettled()
                    {
                        if(!await WaitForInspection(SelectionInView))return false;
                        var offset=sourceViewport?.VerticalOffset;
                        for(var step=0;step<8;step++)
                        {
                            await Task.Delay(85);
                            if(step>1&&offset==sourceViewport?.VerticalOffset&&SelectionInView())return true;
                            offset=sourceViewport?.VerticalOffset;
                        }
                        return false;
                    }
                    var markedVisible=marked&&await SelectionSettled();
                    var focusAfterMark=flag?.FocusState==FocusState.Keyboard;
                    await App.CaptureInspectionImage(content,Path.Combine(Preferences.DataPath,"candidate-flag.png"));
                    if(marked)InvokeInspectionButton(FindInspectionButton(content,"撤销标错")!);
                    var undone=await WaitForInspection(()=>dialog.IsPrimaryButtonEnabled&&
                        FindInspectionButton(content,"标错") is {IsEnabled:true}&&Service.Library.Find(music.Key)?.ExcludedLyrics==null);
                    entry=Service.Library.Find(music.Key)!;
                    var restoredVisible=undone&&await SelectionSettled();
                    Record("键盘标错和撤销后焦点留在操作按钮",keyFocus&&focusAfterMark&&flag?.FocusState==FocusState.Keyboard,
                        new{keyFocus,focusAfterMark,focusAfterUndo=flag?.FocusState.ToString()});
                    Record("标错和撤销后重排仍能看见选中版本",markedVisible&&restoredVisible,new{markedVisible,restoredVisible});
                    Record("标错和撤销只作用于当前候选，已锁定正文与本地候选均保留",marked&&undone&&entry.Locked&&entry.HasLyrics&&
                        Service.Candidates(entry,default).Length>=3&&ScoreVisibleAboveLyrics(),new{marked,undone});
                    var searchTitle=InspectionTree(content).OfType<TextBox>().Single(field=>Equals(field.Header,"歌名"));
                    var originalTerms=searchTitle.Text;
                    var filledHeight=content.ActualHeight;
                    searchTitle.Text+=" (alternative search)";
                    FrameworkElement? Guidance()=>InspectionTree(content).OfType<FrameworkElement>()
                        .FirstOrDefault(element=>Equals(element.Tag,"candidate-empty-guidance")&&IsVisibleInside(element,content));
                    var hidesStale=await WaitForInspection(()=>!dialog.IsPrimaryButtonEnabled&&
                        (preview.Items.Count==0||!IsVisibleInside(preview,content))&&
                        (candidates.Items.Count==0||!IsVisibleInside(candidates,content))&&
                        Math.Abs(content.ActualHeight-filledHeight)<=2&&Guidance()!=null);
                    var editHeight=content.ActualHeight;
                    Record("改输入后保持窗口位置，隐藏旧候选并显示搜索指引",hidesStale,
                        new{previewCount=preview.Items.Count,candidateCount=candidates.Items.Count,
                            canLock=dialog.IsPrimaryButtonEnabled,filledHeight,editHeight,hasGuidance=Guidance()!=null});
                    if(refreshSources is {IsEnabled:true})InvokeInspectionButton(refreshSources);
                    var changedNotice=await WaitForInspection(()=>refreshSources?.IsEnabled==true&&candidates.Items.Count>0&&
                        InspectionTree(content).OfType<TextBlock>().Any(block=>IsVisibleInside(block,content)&&
                        block.Text.Contains("按搜索词评分")&&block.Text.Contains("自动匹配仍用原曲信息")));
                    Record("改用搜索词后，候选和自动匹配依据同时可见",changedNotice);
                    searchTitle.Text=originalTerms;
                    // A real click occurs after WinUI delivers the edit's TextChanged event.
                    await Task.Delay(100);
                    var localButton=FindInspectionButton(content,"本地版本");
                    var localReady=localButton is {IsEnabled:true,ActualHeight:>0};
                    if(localReady)InvokeInspectionButton(localButton!);
                    var reopened=await WaitForInspection(()=>!dialog.IsPrimaryButtonEnabled&&candidates.SelectedIndex==0&&
                        score?.Text.Contains("现用版")==true&&
                        Math.Abs(content.ActualHeight-filledHeight)<=2&&ScoreVisibleAboveLyrics()&&
                        VisibleLyricRows(preview)>=2);
                    var message=InspectionTree(content).OfType<TextBlock>().FirstOrDefault(block=>
                        AutomationProperties.GetLiveSetting(block)==AutomationLiveSetting.Polite)?.Text;
                    Record("本地候选重新出现后扩大预览，评分仍在歌词上方",reopened&&message?.Contains("个本地版本")==true,
                        new{height=content.ActualHeight,scoreTop=ScoreTop(),visibleRows=VisibleLyricRows(preview),
                            localReady,message,terms=searchTitle.Text,candidateCount=candidates.Items.Count});

                    double ScoreTop()=>score?.TransformToVisual(content).TransformPoint(new(0,0)).Y??double.NaN;
                    bool ScoreVisibleAboveLyrics()=>score is {Visibility:Visibility.Visible,ActualHeight:>0,Opacity:>0}&&
                        ScoreTop()>=0&&ScoreTop()+score.ActualHeight<=content.ActualHeight+1&&
                        ScoreTop()+score.ActualHeight<=preview.TransformToVisual(content).TransformPoint(new(0,0)).Y+1;
                }
                finally
                {
                    (dialog??InspectionPopup())?.Hide();
                    await opening.WaitAsync(TimeSpan.FromSeconds(5));
                    _candidateSearchInspection=previousSearch;
                    releaseSearch.TrySetResult();
                    AccentTheme.Apply(previousAccent,false);
                }
            });

            await Step("关闭选词弹窗取消在线查询",async()=>
            {
                var previousSearch=_candidateSearchInspection;
                var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var cancelled=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _candidateSearchInspection=async(recording,terms,online,token)=>
                {
                    if(!online)return await Service.SearchCandidates(recording,terms,false,token);
                    started.TrySetResult();
                    try{await Task.Delay(Timeout.Infinite,token);return ([],false);}
                    catch(OperationCanceledException) when(token.IsCancellationRequested){cancelled.TrySetResult();throw;}
                };
                var opening=CandidateDialog(entry);
                ContentDialog? dialog=null;
                try
                {
                    var shown=await WaitForInspection(()=> (dialog=InspectionPopup()) is {ActualWidth:>0}&&started.Task.IsCompleted);
                    dialog?.Hide();
                    await opening.WaitAsync(TimeSpan.FromSeconds(5));
                    var stopped=await WaitForInspection(()=>cancelled.Task.IsCompleted&&!OperationInProgress);
                    Record("关闭正在搜索的弹窗会取消请求并恢复曲库操作",shown&&stopped,
                        new{started=started.Task.IsCompleted,cancelled=cancelled.Task.IsCompleted,busy=OperationInProgress});
                }
                finally
                {
                    (dialog??InspectionPopup())?.Hide();
                    await opening.WaitAsync(TimeSpan.FromSeconds(5));
                    _candidateSearchInspection=previousSearch;
                }
            });

            await Step("选词弹窗恢复自动匹配",async()=>
            {
                var current=Service.Library.Find(music.Key)!;
                var manual=Service.Library.Replace(current,current with{ManualSource=true,Locked=true});
                TrackLyricTiming.Set(Owner.Prefs.LyricsOffsets,music.Key,.6);
                async Task OpenPicker(bool? confirm,bool offset=false)
                {
                    var operation=CandidateDialog(Service.Library.Find(music.Key)!);
                    try
                    {
                        var label=confirm.HasValue?"恢复自动匹配":"自动匹配";
                        Button? action=null;
                        var visible=await WaitForInspection(()=>InspectionPopup() is {Content:FrameworkElement body}&&
                            FindInspectionButton(body,"本地版本") is {IsEnabled:true}&&
                            (action=FindInspectionButton(body,label)) is {ActualWidth:>0});
                        if(!visible||action==null)throw new InvalidOperationException($"找不到{label}");
                        if(!confirm.HasValue)
                        {
                            Record(offset?"偏移单独保护，自动匹配仍不可用":"归零后原位显示可用的自动匹配",
                                action.IsEnabled==!offset&&(!offset||ToolTipService.GetToolTip(action)?.ToString()?.Contains("偏移")==true));
                            return;
                        }
                        InvokeInspectionButton(action);
                        ContentDialog? prompt=null;
                        if(!await WaitForInspection(()=>(prompt=InspectionPopup()) is {Title:"恢复自动匹配",ActualWidth:>0})||prompt==null)
                            throw new InvalidOperationException("未打开恢复确认框");
                        var choice=FindInspectionButton(prompt,confirm.Value?prompt.PrimaryButtonText:prompt.CloseButtonText);
                        InvokeInspectionButton(choice!);
                        await operation.WaitAsync(TimeSpan.FromSeconds(6));
                    }
                    finally
                    {
                        InspectionPopup()?.Hide();
                        await operation.WaitAsync(TimeSpan.FromSeconds(6));
                    }
                }
                try
                {
                    await OpenPicker(false);
                    Record("取消恢复保留手选和锁定",ReferenceEquals(Service.Library.Find(music.Key),manual));
                    await OpenPicker(true);
                    var restored=Service.Library.Find(music.Key)!;
                    Record("确认恢复保留歌词、来源和偏移，解除手选和锁定",
                        restored is {ManualSource:false,Locked:false,AutomaticMatchingRestored:true}&&
                        restored.Source==manual.Source&&manual.Lines is {Length:>0}&&restored.Lines?.SequenceEqual(manual.Lines)==true&&
                        TrackLyricTiming.Get(Owner.Prefs.LyricsOffsets,music.Key)==.6);
                    await OpenPicker(null,offset:true);
                    Owner.Prefs.LyricsOffsets.Remove(music.Key);
                    await OpenPicker(null);
                }
                finally
                {
                    Owner.Prefs.LyricsOffsets.Remove(music.Key);
                    var latest=Service.Library.Find(music.Key)!;
                    entry=Service.Library.Replace(latest,latest with{Locked=true,ManualSource=false,AutomaticMatchingRestored=false});
                }
            });

            await Step("曲库、元数据与先前定位失败",async()=>
            {
                Owner.Track=blocked;
                await Show(anchor,true);
                var titles=_shown.Select(item=>item.Title).ToArray();
                Record("定位失败保留现有曲库并说明原因",titles.Length==3&&titles.Count(title=>title==music.Title)==2&&
                    !string.IsNullOrWhiteSpace(_feedback.Text),new{titles,feedback=_feedback.Text});
                Owner.Track=music;
                await Show(anchor,true);
                await WaitForInspection(()=>_timeline.Items.Count==timed.Length);
                var names=_songs.Items.Cast<object>().OfType<SongRow>().Select(row=>row.AccessibleName).ToArray();
                var rowItem=_songs.ContainerFromItem(_songs.SelectedItem) as ListViewItem;
                var surface=InspectionTree(rowItem).OfType<Microsoft.UI.Xaml.Controls.Primitives.ListViewItemPresenter>().FirstOrDefault();
                bool Nine(CornerRadius corner)=>new[]{corner.TopLeft,corner.TopRight,corner.BottomLeft,corner.BottomRight}.All(value=>value==9);
                Record("歌曲行原生悬停和选中背景与键盘焦点共用 9 DIP 圆角",rowItem!=null&&surface!=null&&
                    Nine(rowItem.CornerRadius)&&Nine(surface.CornerRadius)&&rowItem.UseSystemFocusVisuals&&
                    surface.PointerOverBackground!=null&&surface.SelectedBackground!=null&&
                    _songs.Resources.ThemeDictionaries["HighContrast"] is ResourceDictionary {Count:0},
                    new{container=rowItem?.CornerRadius.TopLeft,presenter=surface?.CornerRadius.TopLeft,
                        systemFocus=rowItem?.UseSystemFocusVisuals,hover=surface?.PointerOverBackground?.GetType().Name,
                        selection=surface?.SelectedBackground?.GetType().Name});
                Record("同名曲目可用播放器和时长区分",names.Any(name=>name.Contains("3:02")&&name.Contains("网易云"))&&
                    names.Any(name=>name.Contains("3:06")&&name.Contains("网易云")),names);
                var coverTile=_artworkSlot?.Content as Border;
                await WaitForInspection(()=>coverTile?.IsLoaded==true);
                var clip=coverTile==null?null:ElementCompositionPreview.GetElementVisual(coverTile).Clip;
                Record("原生封面节点在圆角内裁剪",clip is Microsoft.UI.Composition.CompositionGeometricClip,
                    new{hasTile=coverTile!=null,clip=clip?.GetType().Name});
                Record("输入框、筛选和列表沿用设定字体",_search.FontFamily.Source==Typography.Default.Source&&
                    _filter.FontFamily.Source==Typography.Default.Source&&_songs.FontFamily.Source==Typography.Default.Source);
            });

            await Step("一体式标题栏与当前播放定位",async()=>
            {
                await RefreshEntries(duplicate.Key);
                Owner.Track=music with{Playing=true};
                UpdatePlayback();
                var supported=AppWindowTitleBar.IsCustomizationSupported();
                var titleBarReady=await WaitForInspection(()=>_titleHeader.ActualHeight>=40&&
                    (!supported||_captionInset.ActualWidth>0));
                var captionReserved=_captionInset.ActualWidth;
                var titleBarWidth=_titleHeader.ActualWidth;
                var locateX=_locate.TransformToVisual(_titleHeader).TransformPoint(new(0,0)).X;
                var marker=_songRows.FirstOrDefault(item=>item.Key==music.Key);
                Record("自绘标题栏为系统标题按钮留位，播放状态在同一行",
                    titleBarReady&&(!supported||_usesCustomTitleBar&&ExtendsContentIntoTitleBar)&&
                    locateX+_locate.ActualWidth+captionReserved<=titleBarWidth+1&&
                    _locate.IsEnabled&&_now.Text.Contains(music.Title)&&marker?.StateName=="正在播放",
                    new{supported,extends=ExtendsContentIntoTitleBar,captionReserved,locateX,titleBarWidth,current=marker?.StateName});
                if(_locate.IsEnabled)InvokeInspectionButton(_locate);
                var located=await WaitForInspection(()=>_entry?.Key==music.Key&&!OperationInProgress);
                Record("从顶栏定位按钮选中当前播放记录",located,_entry?.Key);
                ListViewItem? row=null;
                var realized=await WaitForInspection(()=>(row=_songs.ContainerFromItem(marker) as ListViewItem) is {ActualWidth:>0});
                Record("列表卡片不占用时长位置，悬停以分隔点显示歌曲资料和时长",
                    realized&&!InspectionTree(row).OfType<TextBlock>().Any(block=>Equals(block.Tag,"library-tabular"))&&
                    marker?.AccessibleName.Contains(" · 03:02 · 网易云音乐",StringComparison.Ordinal)==true&&
                    marker.AccessibleName.StartsWith(music.Title+" · "+music.Artist+" · "+music.Album+" · ",StringComparison.Ordinal),
                    new{tooltip=marker?.AccessibleName,rowWidth=row?.ActualWidth});
                var coverLoaded=await WaitForInspection(()=>marker?.Artwork!=null&&
                    InspectionTree(row).OfType<Image>().Any(image=>image.Source!=null));
                Record("歌曲列表使用实际封面且成功替代原占位图标",coverLoaded&&marker?.GlyphVisibility==Visibility.Collapsed);
                if(marker!=null)
                {
                    var overlay=marker.SoftArtwork!=null&&marker.PlaybackVisibility==Visibility.Visible&&
                        ReferenceEquals(marker.ArtworkSource,marker.SoftArtwork);
                    marker.SetPlaying(true,false);
                    var paused=marker.Glyph=="\uE769"&&marker.PlaybackVisibility==Visibility.Visible;
                    marker.SetPlaying(false,false);
                    var sharp=marker.PlaybackVisibility==Visibility.Collapsed&&ReferenceEquals(marker.ArtworkSource,marker.Artwork);
                    marker.SetPlaying(true,true);
                    Record("播放与暂停图标覆盖轻微模糊封面，其他歌曲仍用清晰封面",overlay&&paused&&sharp);
                }

            });

            await Step("侧栏直接筛选与查询计数",async()=>
            {
                var expectedModes=new[]{0,4,3,1};
                if(_quickFilters.Count!=expectedModes.Length)
                    throw new InvalidOperationException("Missing direct state filters.");
                var toolbar=_filterOptions.Parent as FrameworkElement
                    ??throw new InvalidOperationException("Missing filter toolbar.");
                double Left(FrameworkElement item)=>item.TransformToVisual(toolbar).TransformPoint(new(0,0)).X;
                var hasLayout=await WaitForInspection(()=>_filterOptions.ActualWidth>0&&
                    _quickFilters.All(chip=>chip.Button.ActualWidth>0&&chip.Count.ActualWidth>0));
                var filterLeft=Left(_filterOptions);
                var filterRight=filterLeft+_filterOptions.ActualWidth;
                var chipRight=_quickFilters.Max(chip=>Left(chip.Button)+chip.Button.ActualWidth);
                var states=_quickFilters.Select(chip=>chip.Mode).ToArray();
                var labels=_quickFilters.Select(chip=>AutomationProperties.GetName(chip.Button)).ToArray();
                string[] Counts()=>_quickFilters.Select(chip=>chip.Count.Text).ToArray();
                var originalCounts=Counts();
                Record("四个歌词状态显示数量，右侧筛选图标独立靠边",
                    hasLayout&&states.SequenceEqual(expectedModes)&&
                    labels.Zip(states).All(pair=>pair.First.StartsWith(Filters[pair.Second],StringComparison.Ordinal))&&
                    originalCounts.SequenceEqual(new[]{"3","1","0","2"})&&filterLeft>=chipRight-1&&
                    Math.Abs(filterRight-toolbar.ActualWidth)<=1.5&&_filterOptions.Content is FontIcon,
                    new{states,labels,originalCounts,filterLeft,filterRight,chipRight,toolbarWidth=toolbar.ActualWidth});
                try
                {
                    var missing=_quickFilters.Single(chip=>chip.Mode==1);
                    InvokeInspectionButton(missing.Button);
                    var selected=await WaitForInspection(()=>_filterMode==1&&_shown.Length==2&&
                        _shown.All(item=>!item.HasLyrics&&!item.Instrumental));
                    var selectedAccent=missing.Button.Background is LinearGradientBrush&&
                        _quickFilters.Where(chip=>chip.Mode!=1).All(chip=>chip.Button.Background is not LinearGradientBrush);
                    Record("点击缺词筛选即时更新列表和选中样式",
                        selected&&selectedAccent,new{selected,selectedAccent,shown=_shown.Length});
                    _search.Text=plain.Title;
                    var narrowed=await WaitForInspection(()=>_shown.Length==1&&_shown[0].Key==plain.Key&&
                        Counts().SequenceEqual(new[]{"1","0","0","1"}));
                    Record("搜索时每种状态数量随匹配歌曲刷新",
                        narrowed,new{query=_search.Text,counts=Counts(),shown=_shown.Length});
                }
                finally{ResetFilters();}
            });

            await Step("筛选排序浮层可筛出缺词并复原",async()=>
            {
                var filters=(Flyout)_filterOptions.Flyout!;
                if(filters.Content is not FrameworkElement panel)throw new InvalidOperationException("No filters content.");
                var shownBefore=_shown.Length;
                _search.ApplyTemplate();
                var placeholder=InspectionTree(_search).OfType<FrameworkElement>()
                    .FirstOrDefault(node=>node.Name.Contains("PlaceholderTextContent",StringComparison.Ordinal));
                var searchIcon=InspectionTree(_search.Parent as FrameworkElement).OfType<FontIcon>()
                    .FirstOrDefault(icon=>icon.Glyph=="\uE721");
                var searchHeight=_search.ActualHeight;
                var placeholderCenter=placeholder?.TransformToVisual(_search).TransformPoint(new(0,0)).Y+
                    placeholder?.ActualHeight*.5;
                var iconCenter=searchIcon?.TransformToVisual(_search).TransformPoint(new(0,0)).Y+
                    searchIcon?.ActualHeight*.5;
                Record("搜索图标与输入框占位提示竖向居中",
                    searchHeight>=34&&_search.VerticalContentAlignment==VerticalAlignment.Center&&
                    _search.Padding.Top==_search.Padding.Bottom&&iconCenter.HasValue&&
                    Math.Abs(iconCenter.Value-searchHeight*.5)<=1.5&&
                    (!placeholderCenter.HasValue||Math.Abs(placeholderCenter.Value-searchHeight*.5)<=2.5),
                    new{searchHeight,placeholder=placeholder?.Name,placeholderCenter,iconCenter});
                if(_search.Parent is Grid {Parent:Grid searchHost})
                {
                    var focus=searchHost.Children.OfType<Border>().FirstOrDefault();
                    _filterOptions.Focus(FocusState.Programmatic);
                    if(!await WaitForInspection(()=>_search.FocusState==FocusState.Unfocused&&focus?.Visibility==Visibility.Collapsed))
                        throw new InvalidOperationException("The search field remained focused before its idle snapshot.");
                    var outlineIdle=focus?.Visibility==Visibility.Collapsed;
                    var idleAlpha=(searchHost.Background as LinearGradientBrush)?.GradientStops[0].Color.A;
                    await App.CaptureInspectionImage(searchHost,Path.Combine(Preferences.DataPath,"library-search-idle.png"));
                    await App.CaptureInspectionImage(_root,Path.Combine(Preferences.DataPath,"library-search-idle-window.png"));
                    var idleWidth=searchHost.ActualWidth;var idleHeight=searchHost.ActualHeight;
                    _search.Focus(FocusState.Programmatic);
                    await WaitForInspection(()=>_search.FocusState!=FocusState.Unfocused);
                    await Task.Delay(70);
                    await App.CaptureInspectionImage(searchHost,Path.Combine(Preferences.DataPath,"library-search-focused.png"));
                    await App.CaptureInspectionImage(_root,Path.Combine(Preferences.DataPath,"library-search-focused-window.png"));
                    var focusedAlpha=(searchHost.Background as LinearGradientBrush)?.GradientStops[0].Color.A;
                    var outlineBounds=focus?.TransformToVisual(searchHost).TransformPoint(new Windows.Foundation.Point());
                    var tile=InspectionTree(_search).OfType<Border>().FirstOrDefault(border=>border.Name=="BorderElement");
                    Record("聚焦时沿用搜索行的圆角和尺寸，输入框内不出现第二层底",
                        outlineIdle&&idleAlpha==13&&focusedAlpha==42&&focus?.Visibility==Visibility.Visible&&
                        focus.CornerRadius.Equals(searchHost.CornerRadius)&&outlineBounds is {X:0,Y:0}&&
                        Math.Abs(focus.ActualWidth-searchHost.ActualWidth)<.1&&Math.Abs(focus.ActualHeight-searchHost.ActualHeight)<.1&&
                        Math.Abs(idleWidth-searchHost.ActualWidth)<.1&&Math.Abs(idleHeight-searchHost.ActualHeight)<.1&&
                        tile?.Background is SolidColorBrush {Color.A:0},
                        new{idleWidth,idleHeight,activeWidth=searchHost.ActualWidth,activeHeight=searchHost.ActualHeight,
                            outlineIdle,focus=focus?.Visibility.ToString(),idleAlpha,focusedAlpha,outlineWidth=focus?.ActualWidth,outlineHeight=focus?.ActualHeight,inner=tile?.Background?.ToString()});
                }
                InvokeInspectionButton(_filterOptions);
                var opened=await WaitForInspection(()=>panel.IsLoaded&&panel.ActualHeight>0);
                try
                {
                    if(opened)_filter.SelectedIndex=1;
                    Record("无可清理副本时筛选浮层不显示清理操作",
                        opened&&_cleanupDuplicates?.Visibility==Visibility.Collapsed);
                    var filtered=await WaitForInspection(()=>_filterMode==1&&_shown.Length>0&&
                        _shown.All(item=>!item.HasLyrics&&!item.Instrumental));
                    Record("原生筛选浮层列出状态、来源与排序并立即更新列表",
                        opened&&filtered&&_filter.IsLoaded&&_source.IsLoaded&&_sort.IsLoaded,
                        new{opened,filtered,matching=_shown.Length});
                    var reset=FindInspectionButton(panel,"恢复全部");
                    if(reset!=null)InvokeInspectionButton(reset);
                    var restored=await WaitForInspection(()=>_shown.Length==shownBefore&&_filterMode==0);
                    Record("从浮层恢复全部后显示原列表",restored&&reset!=null,_shown.Length);
                }
                finally{filters.Hide();ResetFilters();}
            });

            await Step("连续刷新与逐字时间条",async()=>
            {
                _timeline.SelectedIndex=0;
                Record("选择逐字歌词自动展开，工具栏没有独立逐词按钮",
                    _showWordInspector&&_wordPanel.Visibility==Visibility.Visible&&
                    !InspectionTree(_actions).Contains(_wordInspectorToggle)&&
                    InspectionTree(_wordPanel).Contains(_wordInspectorToggle));
                if(!_showWordInspector&&_wordInspectorToggle.Visibility==Visibility.Visible)InvokeInspectionButton(_wordInspectorToggle);
                await WaitForInspection(()=>_wordInspector.ActualHeight>0);
                var previousCover=_artworkSlot?.Content;
                var previousWords=_wordInspector.Items.Count;
                var live=Service.Library.Find(music.Key)!;
                var revised=Service.Library.Replace(live,live with{ManualSource=true});
                LibraryChanged();
                await WaitForInspection(()=>ReferenceEquals(_entry,revised));
                Record("同曲后台更新保留封面、选中行和逐字条",ReferenceEquals(_entry,revised)&&
                    ReferenceEquals(previousCover,_artworkSlot?.Content)&&_timeline.SelectedIndex==0&&
                    _wordInspector.Visibility==Visibility.Visible&&_wordInspector.Items.Count==previousWords&&previousWords==words.Length,
                    new{sameCover=ReferenceEquals(previousCover,_artworkSlot?.Content),selected=_timeline.SelectedIndex,previousWords});
                Record("逐字条预留竖向空间",_wordInspector.MaxHeight>55&&_wordInspector.ActualHeight>=50,
                    new{actual=_wordInspector.ActualHeight,max=_wordInspector.MaxHeight});
                var stageReady=await WaitForInspection(()=>_readingStage.ActualHeight>0&&_timeline.ActualHeight>0&&
                    _wordInspector.ActualHeight>0);
                var tags=InspectionTree(_detailTags).OfType<TextBlock>().Select(text=>text.Text).ToArray();
                Record("阅读区域和逐字时间卡正常排布，歌曲信息显示独立标签",
                    stageReady&&_readingStage.Children.Contains(_timeline)&&_wordPanel.Visibility==Visibility.Visible&&
                    ScrollViewer.GetHorizontalScrollMode(_wordInspector)==ScrollMode.Enabled&&
                    _wordInspector.Items.OfType<WordTimeRow>().Any()&&tags.Contains("逐字")&&
                    InspectionTree(_detailTags).Any(node=>AutomationProperties.GetName(node)=="有译文")&&tags.Contains("已锁定"),
                    new{timelineHeight=_timeline.ActualHeight,wordHeight=_wordInspector.ActualHeight,tags});
                var timing=_timingTools;
                var stepper=timing?.Children.OfType<Border>()
                    .FirstOrDefault(item=>AutomationProperties.GetName(item)=="歌词时移");
                var toggleOrder=stepper?.Child is StackPanel stepperControls&&stepperControls.Children.Count==3&&
                    ReferenceEquals(stepperControls.Children[0],_later)&&
                    ReferenceEquals(stepperControls.Children[1],_offsetButton)&&
                    InspectionTree(_offsetButton).Contains(_offsetReadout)&&
                    ReferenceEquals(stepperControls.Children[2],_earlier);
                var choose=FindInspectionButton(_actions,"切换歌词");
                var edit=FindInspectionButton(_actions,"编辑");
                var more=FindInspectionButton(_actions,"更多歌词操作");
                double CenterY(FrameworkElement? item)=>item==null?double.NaN:
                    item.TransformToVisual(_actions).TransformPoint(new(0,item.ActualHeight*.5)).Y;
                var rowCenters=new[]{CenterY(choose),CenterY(edit),CenterY(more),CenterY(_timeSlot)};
                Record("时移减号、当前值与加号组成一组，与其它歌词工具同排",
                    timing is {Visibility:Visibility.Visible,ActualWidth:>0}&&ReferenceEquals(_timeSlot.Content,timing)&&
                    _actions.Children.Contains(_timeSlot)&&toggleOrder&&rowCenters.All(double.IsFinite)&&
                    rowCenters.Max()-rowCenters.Min()<=1.5&&FindInspectionButton(_actions,"跳到这句")==null&&
                    FindInspectionButton(_actions,"归零")==null,new{timingWidth=timing?.ActualWidth,toggleOrder,rowCenters});

                var rowTarget=-1;
                var lyricMenu=LyricContextMenu(0);
                var lyricActions=lyricMenu.Items.OfType<MenuFlyoutItem>().Select(command=>command.Text).ToArray();
                Record("歌词右键菜单围绕编辑和播放，不重复歌曲管理菜单",
                    lyricActions.Contains("编辑这句歌词")&&lyricActions.Contains("跳到这句")&&
                    lyricActions.Contains("复制原文")&&lyricActions.Contains("复制译文")&&
                    !lyricActions.Contains("删除此曲信息")&&_timeline.ContextFlyout==null,lyricActions);
                var blankTarget=TimelineTarget(_timeline);
                TextBlock? clickedText=null;
                var realized=await WaitForInspection(()=>
                {
                    var container=_timeline.ContainerFromIndex(1) as ListViewItem;
                    clickedText=InspectionTree(container).OfType<TextBlock>().FirstOrDefault(
                        block=>block.Text==timed[1].Text&&block.ActualHeight>0);
                    return clickedText!=null;
                });
                if(clickedText!=null)rowTarget=TimelineTarget(clickedText);
                Record("双击歌词解析到所点的那行，留白不误触，Enter 仍可跳到选中行",
                    realized&&rowTarget==1&&blankTarget==-1&&_timeline.SelectedIndex==0&&
                    _timeline.KeyboardAccelerators.Any(item=>item.Key==Windows.System.VirtualKey.Enter&&
                        ReferenceEquals(item.ScopeOwner,_timeline)),
                    new{realized,rowTarget,blankTarget,selected=_timeline.SelectedIndex});
            });

            await Step("双栏与底部可见边界对齐",async()=>
            {
                if(_compact)throw new InvalidOperationException("Wide-window alignment requires both columns.");
                static double Edge(FrameworkElement item,FrameworkElement root,bool bottom=false)=>
                    item.TransformToVisual(root).TransformPoint(new(0,bottom?item.ActualHeight:0)).Y;
                var originalFeedback=_feedback.Text;
                try
                {
                    _timeline.SelectedIndex=0;
                    if(!_showWordInspector&&_wordInspectorToggle.Visibility==Visibility.Visible)
                        InvokeInspectionButton(_wordInspectorToggle);
                    var expanded=await WaitForInspection(()=>_wordPanel.Visibility==Visibility.Visible&&
                        _wordPanel.ActualHeight>0&&_readingCard.ActualHeight>0);
                    await Task.Delay(85);
                    var expandedSidebarBottom=Edge(_sidebarSurface,_layout,true);
                    var expandedReadBottom=Edge(_readingCard,_layout,true);
                    var wordBottom=Edge(_wordPanel,_layout,true);
                    Record("展开逐字时间时，两栏外框底边对齐且词条位于阅读卡内",
                        expanded&&Math.Abs(expandedSidebarBottom-expandedReadBottom)<=1.25&&
                        wordBottom<=expandedReadBottom+1.25&&
                        Edge(_readingStage,_layout,true)<=Edge(_wordPanel,_layout)+1.25,
                        new{expanded,expandedSidebarBottom,expandedReadBottom,wordBottom});
                    if(_showWordInspector&&_wordInspectorToggle.Visibility==Visibility.Visible)
                        InvokeInspectionButton(_wordInspectorToggle);
                    var collapsed=await WaitForInspection(()=>_wordPanel.Visibility==Visibility.Visible&&
                        _wordInspector.Visibility==Visibility.Collapsed&&_wordInspectorToggle.Visibility==Visibility.Visible);
                    await Task.Delay(85);
                    var closedSidebarBottom=Edge(_sidebarSurface,_layout,true);
                    var closedReadBottom=Edge(_readingCard,_layout,true);
                    var sidebarTop=Edge(_sidebarSurface,_layout);
                    var detailTop=Edge(_detailHeading,_layout);
                    Record("收起逐字时间仅留下标题，左右两栏上边和底边仍对齐",
                        collapsed&&Math.Abs(closedSidebarBottom-closedReadBottom)<=1.25&&Math.Abs(sidebarTop-detailTop)<=1.25,
                        new{collapsed,closedSidebarBottom,closedReadBottom,sidebarTop,detailTop});

                    ClearFeedback();
                    var hidden=await WaitForInspection(()=>_feedbackStrip.Visibility==Visibility.Collapsed);
                    await Task.Delay(85);
                    var bottomPadding=_root.ActualHeight-Edge(_layout,_root,true);
                    Record("无状态提示时底部只保留设定边距",
                        hidden&&Math.Abs(bottomPadding-_root.Padding.Bottom)<=1.25,
                        new{hidden,bottomPadding,expected=_root.Padding.Bottom});
                }
                finally{ShowFeedback(originalFeedback);}
            });

            await Step("歌词跟随按设置强调色逐字高亮",async()=>
            {
                var oldAccent=AccentTheme.Current.Id;
                var oldTrack=Owner.Track;
                var oldTheme=Owner.Prefs.Theme;
                var oldFollow=_followEnabled;
                try
                {
                    Owner.Prefs.Theme="Dark";
                    AccentTheme.Apply("berry",false);
                    ApplyTheme();
                    Owner.Track=music with{Playing=false,Position=7.25,PositionStamp=0};
                    await RefreshEntries(music.Key);
                    _followEnabled=true;
                    _timeline.ScrollIntoView(_timeline.Items[0],ScrollIntoViewAlignment.Leading);
                    UpdatePlayback();
                    var row=(LineRow)_timeline.Items[0];
                    KaraokeLyricLine? View()=>row.KaraokeContent as KaraokeLyricLine;
                    static Windows.UI.Color? Ink(Brush? brush)=>(brush as SolidColorBrush)?.Color;
                    TextBlock? Natural()=>View()?.Children.OfType<TextBlock>().FirstOrDefault(text=>text.Inlines.Count==words.Length);
                    RectangleGeometry? Clip()=>View()?.Children.OfType<TextBlock>()
                        .Where(text=>text.Visibility==Visibility.Visible&&text.Clip is RectangleGeometry)
                        .Select(text=>(RectangleGeometry)text.Clip).OrderByDescending(clip=>clip.Rect.Width).FirstOrDefault();
                    var darkInk=AccentTheme.Color(AccentTheme.Current.DarkInk);
                    var visible=await WaitForInspection(()=>View()?.IsLoaded==true&&Natural()!=null&&Clip()?.Rect.Width>0);
                    var originalView=View();
                    var runs=Natural()?.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().ToArray()??[];
                    var initials=runs.Select(run=>Ink(run.Foreground)?.ToString()).ToArray();
                    var firstWidth=Clip()?.Rect.Width??0;
                    var correctFirst=visible&&runs.Length==3&&Ink(runs[0].Foreground)==darkInk&&
                        Ink(runs[2].Foreground)!=darkInk;
                    Owner.Track=music with{Playing=false,Position=7.75,PositionStamp=0};
                    UpdatePlayback();
                    var grew=await WaitForInspection(()=>Clip()?.Rect.Width>firstWidth+1);
                    Record("跟随时完成字使用莓果主题色，当前字按进度扫色",correctFirst&&grew&&ReferenceEquals(originalView,View()),
                        new{firstWidth,secondWidth=Clip()?.Rect.Width,initials,expectedDark=darkInk.ToString()});
                    var widthBeforeFrame=Clip()?.Rect.Width??0;
                    var rowsBeforeFrame=_timeline.ItemsSource;
                    var coverBeforeFrame=_artworkSlot?.Content;
                    if(!_foreground)Activate();
                    await WaitForInspection(()=>_foreground);
                    Owner.Track=music with{Playing=true,Position=7.95,PositionStamp=0};
                    UpdateKaraokeFrame();
                    var frameAdvanced=await WaitForInspection(()=>Clip()?.Rect.Width>widthBeforeFrame+1);
                    Record("播放中的轻量逐字帧继续推进，不重建歌词列表或封面",
                        frameAdvanced&&ReferenceEquals(originalView,View())&&ReferenceEquals(rowsBeforeFrame,_timeline.ItemsSource)&&
                        ReferenceEquals(coverBeforeFrame,_artworkSlot?.Content),
                        new{widthBeforeFrame,widthAfterFrame=Clip()?.Rect.Width,foreground=_foreground});
                    Owner.Prefs.Theme="Light";
                    AccentTheme.Apply("lavender",false);
                    ApplyTheme();
                    UpdatePlayback();
                    var lightInk=AccentTheme.Color(AccentTheme.Current.LightInk);
                    var switched=await WaitForInspection(()=>Natural()?.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>()
                        .FirstOrDefault() is {} completed&&Ink(completed.Foreground)==lightInk);
                    Record("跟随逐字的主题色随深浅主题和设置强调色刷新",switched,
                        new{expectedLight=lightInk.ToString(),
                            shown=Ink(Natural()?.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().FirstOrDefault()?.Foreground)?.ToString()});
                    var beforeRewind=Owner.Track?.LivePosition;
                    Owner.Track=music with{Playing=true,Position=6.25,PositionStamp=0};
                    UpdatePlayback();
                    Microsoft.UI.Xaml.Documents.Run? RunAt(int index)=>Natural()?.Inlines
                        .OfType<Microsoft.UI.Xaml.Documents.Run>().Skip(index).FirstOrDefault();
                    bool ShowsRewoundWord()
                    {
                        var firstInk=Ink(RunAt(0)?.Foreground);
                        var pendingInk=Ink(Natural()?.Foreground);
                        var fallbackBlend=firstInk!=null&&firstInk!=pendingInk&&firstInk!=lightInk;
                        return RunAt(1) is {} pending&&Ink(pending.Foreground)!=lightInk&&
                            (Clip()?.Rect.Width>0||fallbackBlend);
                    }
                    var rewound=await WaitForInspection(ShowsRewoundWord);
                    var rewindDetail=new{ink=Ink(RunAt(0)?.Foreground)?.ToString(),pending=Ink(RunAt(1)?.Foreground)?.ToString(),
                        baseInk=Ink(Natural()?.Foreground)?.ToString(),clipWidth=Clip()?.Rect.Width,beforeRewind,
                        afterRewind=Owner.Track?.LivePosition,
                        followed=_followed,hasView=View()!=null};
                    _followEnabled=false;
                    UpdatePlayback();
                    var off=await WaitForInspection(()=>View()==null);
                    _followEnabled=true;
                    Owner.Track=music with{Playing=false,Position=7.75,PositionStamp=0};
                    UpdatePlayback();
                    var returned=await WaitForInspection(()=>View()!=null);
                    Owner.Track=plain;
                    UpdatePlayback();
                    var cleared=await WaitForInspection(()=>View()==null);
                    Record("后跳、关闭跟随与切歌清除旧逐字高亮",rewound&&off&&returned&&cleared,
                        new{rewound,off,returned,cleared,rewindDetail});
                }
                finally
                {
                    Owner.Prefs.Theme=oldTheme;
                    Owner.Track=oldTrack;
                    _followEnabled=oldFollow;
                    AccentTheme.Apply(oldAccent,false);
                    ApplyTheme();
                    UpdatePlayback();
                }
            });

            await Step("跟随播放在工具条最右侧",async()=>
            {
                var sizeBefore=AppWindow.Size;
                var handle=WinRT.Interop.WindowNative.GetWindowHandle(this);
                var scale=Math.Max(1,Native.GetDpiForWindow(handle)/96d);
                async Task Verify(bool narrow,bool reached)
                {
                    var more=FindInspectionButton(_actions,"更多歌词操作");
                    var choose=FindInspectionButton(_actions,"切换歌词");
                    var edit=FindInspectionButton(_actions,"编辑");
                    var shown=await WaitForInspection(()=>more is {ActualWidth:>0}&&
                        _follow is {Visibility:Visibility.Visible,ActualWidth:>0}&&_follow.Parent==_toolStrip);
                    double X(FrameworkElement? item)=>item==null?double.NaN:
                        item.TransformToVisual(_toolStrip).TransformPoint(new(0,0)).X;
                    double Center(FrameworkElement? item)=>item==null?double.NaN:
                        item.TransformToVisual(_toolStrip).TransformPoint(new(0,item.ActualHeight*.5)).Y;
                    var moreRight=X(more)+(more?.ActualWidth??0);
                    var followLeft=X(_follow);
                    var followRight=followLeft+_follow.ActualWidth;
                    var centers=new[]{Center(choose),Center(edit),Center(_timeSlot),Center(more),Center(_follow)};
                    var original=_followEnabled;
                    string? FollowGlyph()=>InspectionTree(_follow).OfType<FontIcon>().FirstOrDefault()?.Glyph;
                    bool CorrectGlyph(bool active)=>FollowGlyph()==(active?"\uE73A":"\uE739");
                    var initialGlyph=FollowGlyph();
                    if(shown)InvokeInspectionButton(_follow);
                    var toggled=await WaitForInspection(()=>_followEnabled!=original&&CorrectGlyph(!original));
                    var toggledGlyph=FollowGlyph();
                    if(_followEnabled!=original)InvokeInspectionButton(_follow);
                    var restored=await WaitForInspection(()=>_followEnabled==original&&CorrectGlyph(original));
                    var correctGlyph=initialGlyph==(original?"\uE73A":"\uE739")&&toggled&&restored;
                    Record(narrow?"刚进入双栏的窄窗口，跟随播放仍与其它工具同排且靠右":
                        "宽窗口跟随播放在更多菜单右侧，居于整排末端且可开关",
                        reached&&shown&&moreRight<=followLeft+1.25&&
                        Math.Abs(followRight-_toolStrip.ActualWidth)<=1.25&&centers.All(double.IsFinite)&&
                        centers.Max()-centers.Min()<=1.5&&(_follow.Content is FontIcon)==narrow&&correctGlyph,
                        new{reached,shown,rootWidth=_root.ActualWidth,toolbarWidth=_toolStrip.ActualWidth,
                            moreRight,followLeft,followRight,centers,toggled,restored,initialGlyph,toggledGlyph});
                }
                await Verify(narrow:false,reached:!_compact);
                try
                {
                    var target=new SizeInt32((int)Math.Round(729*scale),sizeBefore.Height);
                    AppWindow.Resize(target);
                    var reached=await WaitForInspection(()=>!_compact&&_root.ActualWidth is >=710 and <725&&
                        _toolStrip.ActualWidth<480&&Math.Abs(AppWindow.Size.Width-target.Width)<=2);
                    await Task.Delay(85);
                    await Verify(narrow:true,reached);
                }
                finally
                {
                    AppWindow.Resize(sizeBefore);
                    await WaitForInspection(()=>!_compact&&Math.Abs(AppWindow.Size.Width-sizeBefore.Width)<=2);
                }
            });

            await Step("轻微并发冲突可重试",async()=>
            {
                var expected=_entry!;
                var revised=Service.Library.Replace(expected,expected with{Locked=false});
                await Change(expected,expected with{Instrumental=true},"演练");
                await WaitForInspection(()=>ReferenceEquals(_entry,revised));
                var reported=_feedback.Text;
                Record("版本冲突保留对方更新并刷新当前选中项",ReferenceEquals(_entry,revised)&&
                    Service.Library.Find(music.Key)==revised&&!revised.Instrumental&&!string.IsNullOrWhiteSpace(reported),reported);
                if(!ReferenceEquals(_entry,revised))return;
                await Change(revised,revised with{Locked=true},"验收版重试成功");
                var saved=Service.Library.Find(music.Key);
                Record("同一首歌无需重开即可重试",saved is {Locked:true,Instrumental:false});
            });

            await Step("模板主题与多选期间刷新",async()=>
            {
                Owner.Prefs.Theme="Light";
                ApplyTheme();
                var confirmation=Dialog("主题检查",new TextBlock{Text="LumiBar Lyric Library"});
                var showing=ShowDialog(confirmation);
                try
                {
                    await WaitForInspection(()=>confirmation.IsLoaded&&confirmation.ActualWidth>0);
                    Record("浅色确认弹窗与主窗同主题",confirmation.RequestedTheme==ElementTheme.Light&&
                        confirmation.ActualTheme==ElementTheme.Light,
                        new{requested=confirmation.RequestedTheme.ToString(),actual=confirmation.ActualTheme.ToString()});
                }
                finally{confirmation.Hide();await showing.WaitAsync(TimeSpan.FromSeconds(4));}
                var enterBatch=FindInspectionButton(_batchBar,"多选")!;
                double CenterY(FrameworkElement item)=>item.TransformToVisual(_sidebar).TransformPoint(new(0,item.ActualHeight/2)).Y;
                var beforeCenter=CenterY(enterBatch);
                await SetMultiple(true);
                var options=FindInspectionButton(_batchBar,"批量操作")!;
                await WaitForInspection(()=>options.ActualWidth>0&&_batchLabel is {ActualWidth:>0});
                var countRight=_batchLabel!.TransformToVisual(_batchBar).TransformPoint(new(_batchLabel.ActualWidth,0)).X;
                var batchCenter=CenterY(options);
                var doneCenter=CenterY(_finishBatch!);
                Record("多选后的两个按钮留在原高度，数量与左栏右边缘对齐",
                    Math.Abs(beforeCenter-batchCenter)<=1&&Math.Abs(doneCenter-batchCenter)<=1&&
                    Math.Abs(CenterY(_batchLabel)-batchCenter)<=1&&Math.Abs(_batchBar.ActualWidth-countRight)<=1,
                    new{beforeCenter,batchCenter,doneCenter,countRight,footerWidth=_batchBar.ActualWidth});
                var listed=Service.Library.Find(music.Key)!;
                var hold=new TaskCompletionSource<BatchOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
                var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _checked.Add(listed.Key);
                SetBusy(true);
                var processing=RunBatch([listed],(_,_)=>{entered.TrySetResult();return hold.Task;});
                try
                {
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
                    var source=Service.Library.Find(plain.Key)!;
                    var updated=Service.Library.Replace(source,source with{Source="纯文本 · 验收"});
                    LibraryChanged();
                    Record("批处理期间锁定曲库与筛选",!_songs.IsEnabled&&!_search.IsEnabled&&!_filter.IsEnabled&&
                        !_sort.IsEnabled&&!_source.IsEnabled&&_checked.Count==1);
                    hold.TrySetResult(BatchOutcome.Saved);
                    await processing.WaitAsync(TimeSpan.FromSeconds(5));
                    SetBusy(false);
                    await WaitForInspection(()=>_memory.Any(item=>ReferenceEquals(item,updated)));
                    Record("批处理退出补齐后台刷新",_memory.Any(item=>ReferenceEquals(item,updated))&&!_checked.Contains(listed.Key));
                }
                finally{hold.TrySetResult(BatchOutcome.Retry);SetBusy(false);}
                Owner.Track=music;
                await Show(anchor,true);
                Record("定位当前曲自动退出多选",!_multiple&&_entry?.Key==music.Key);
            });

            await Step("过滤条件空态与一键清除",async()=>
            {
                _search.Text="词库里绝对不存在这个标题";
                await WaitForInspection(()=>_shown.Length==0);
                var clear=InspectionTree(_sidebar).OfType<Button>().FirstOrDefault(button=>
                    button.Visibility==Visibility.Visible&&InspectionButtonLabel(button) is "清除筛选" or "清空筛选");
                Record("空筛选有一键清除入口",_shown.Length==0&&clear!=null,new{shown=_shown.Length});
                if(clear!=null)InvokeInspectionButton(clear);
                await WaitForInspection(()=>_shown.Length==3);
                Record("一键清除恢复全部歌曲",_shown.Length==3&&string.IsNullOrEmpty(_search.Text));
                _search.Text="";
            });

            Control? InlineControl(int index,string name)
            {
                if(_draftLines==null||index<0||index>=_inlineRows.Count)return null;
                return _draftLines.ContainerFromItem(_inlineRows[index]) is ListViewItem {ContentTemplateRoot:FrameworkElement row}
                    ?row.FindName(name) as Control:null;
            }
            async Task<TextBox> InlineInput(int index,string name)
            {
                TextBox? input=null;
                FocusEditorLine(index,name);
                if(!await WaitForInspection(()=>(input=InlineControl(index,name) as TextBox) is {ActualWidth:>0})||input==null)
                    throw new InvalidOperationException($"第 {index+1} 行的 {name} 编辑框没有出现。");
                return input;
            }

            await Step("纯文本编辑与曲库持久化",async()=>
            {
                await RefreshEntries(plain.Key);
                await BeginEditor(_entry!);
                if(_editor==null)
                {
                    Record("缺词曲目打开页内草稿",false);
                    return;
                }
                (await InlineInput(0,"Original")).Text="Under the moon";
                Record("编辑草稿时禁用曲库重读，不让重试打断输入",IsDirty&&!_readRetry.IsEnabled);
                await AddEditorLine();
                (await InlineInput(1,"Original")).Text="There's a familiar tune";
                await SaveEditor();
                var installed=Service.Library.Find(plain.Key);
                var reopened=new LyricLibraryStore(Path.Combine(Preferences.DataPath,"lyric-library")).Find(plain.Key);
                Record("无时间戳歌词可保存、重开且保持两行",_editor==null&&installed?.Lines is {Length:2} lines&&
                    lines.All(line=>!double.IsFinite(line.Seconds))&&reopened?.Lines?.Length==2&&
                    lines[0].Text=="Under the moon"&&lines[1].Text=="There's a familiar tune",
                    new{lines=installed?.Lines?.Length,feedback=_feedback.Text});
            });

            await Step("逐行草稿切换与译文保存",async()=>
            {
                await RefreshEntries(music.Key);
                if(!await WaitForInspection(()=>_entry?.Key==music.Key&&_entry.HasWords))
                {
                    Record("切换到指定逐字歌曲",false,new{key=_entry?.Key,hasWords=_entry?.HasWords});
                    return;
                }
                await BeginEditor(_entry!);
                try
                {
                    var sourceHidden=_editor?.Visibility==Visibility.Collapsed;
                    var original=await InlineInput(0,"Original");
                    var originalText=original.Text;
                    var editable=!original.IsReadOnly;
                    original.Text=originalText+" 验收原文";
                    await SaveEditor();
                    var invalidStayed=_editor!=null&&IsDirty&&_editorError is {IsOpen:true}&&
                        _editorError.Message.Contains("原文与逐字片段不同")&&_inlineRows[0].DetailsExpanded&&
                        Service.Library.Find(music.Key)?.Lines?[0].Words?.SequenceEqual(timed[0].Words!)==true;
                    Record("逐字歌词原文可直接输入，不一致时留在页内指出逐字片段并保护原记录",
                        editable&&invalidStayed,new{editable,invalidStayed});
                    (await InlineInput(0,"Original")).Text=originalText;
                    (await InlineInput(0,"Translation")).Text="验收译文第一行";
                    (await InlineInput(1,"Translation")).Text="验收译文第二行";
                    var remembered=(await InlineInput(0,"Translation")).Text;
                    Record("逐字稿通过页内编辑打开，切换焦点保留草稿",
                        sourceHidden&&remembered=="验收译文第一行"&&IsDirty&&InspectionPopup()==null,
                        new{sourceHidden,remembered});
                    await SaveEditor();
                    var saved=Service.Library.Find(music.Key);
                    Record("两行译文同时保存并保留逐字时间",saved?.Lines?[0].Translation=="验收译文第一行"&&
                        saved.Lines[1].Translation=="验收译文第二行"&&saved.HasWords&&
                        saved.Lines[0].Words!.SequenceEqual(timed[0].Words!),
                        new{editorClosed=_editor==null,feedback=_feedback.Text});
                }
                finally{if(_editor!=null){EndEditor();RenderDetail();}}
            });

            await Step("清空逐字片段后直接修改原文",async()=>
            {
                var target=Service.Observe(Sample("inline-clear-words","Clear word timing"));
                target=Service.Library.Replace(target,target with{Source="逐字歌词 · 验收",Lines=[timed[0]]});
                await RefreshEntries(target.Key,force:true);
                await BeginEditor(_entry!);
                try
                {
                    _inlineRows[0].Words="";
                    (await InlineInput(0,"Original")).Text="A revised line";
                    await SaveEditor();
                    var updated=Service.Library.Find(target.Key);
                    Record("明确清空片段后成功保存逐行歌词，时间与译文仍保留",
                        _editor==null&&updated is {HasWords:false,Lines:[var line]}&&
                        line.Text=="A revised line"&&line.Seconds==timed[0].Seconds&&line.Translation==timed[0].Translation);
                }
                finally{if(_editor!=null){EndEditor();RenderDetail();}}
                await RefreshEntries(music.Key,force:true);
            });

            await Step("紧凑窗口布局与可逆视图",async()=>
            {
                var wide=AppWindow.Size;
                var handle=WinRT.Interop.WindowNative.GetWindowHandle(this);
                var scale=Math.Max(1,Native.GetDpiForWindow(handle)/96d);
                var presenter=AppWindow.Presenter as OverlappedPresenter;
                Record("原生窗口设置可用的最小宽高",presenter!=null&&presenter.PreferredMinimumWidth>=480*scale&&
                    presenter.PreferredMinimumHeight>=470*scale,
                    new{minWidth=presenter?.PreferredMinimumWidth,minHeight=presenter?.PreferredMinimumHeight,scale});
                AppWindow.Resize(new SizeInt32((int)Math.Round(662*scale),wide.Height));
                await WaitForInspection(()=>_compact);
                Owner.Track=music;
                await Show(anchor,true);
                Record("原生紧凑宽度正确进入歌词详情",_compact&&_detail.Visibility==Visibility.Visible&&
                    _sidebarSurface.Visibility==Visibility.Collapsed&&_paneSwitch.Visibility==Visibility.Visible&&
                    Equals(_paneSwitch.Content,"歌曲列表"),
                    new{width=_root.ActualWidth,compact=_compact});
                ShowCompactPane(false);
                Record("从紧凑歌词详情可返回歌曲列表",_compact&&_sidebarSurface.Visibility==Visibility.Visible&&
                    _detail.Visibility==Visibility.Collapsed&&Equals(_paneSwitch.Content,"歌词详情"),
                    new{button=_paneSwitch.Content?.ToString()});
                try
                {
                    var size=new SizeInt32((int)Math.Round(MinimumWidth*scale),
                        (int)Math.Round((MinimumHeight+24)*scale));
                    AppWindow.Resize(size);
                    var minimum=await WaitForInspection(()=>_compact&&Math.Abs(AppWindow.Size.Width-size.Width)<=2);
                    Owner.Track=music;
                    await Show(anchor,true);
                    await Task.Delay(85);
                    var title=InspectionTree(_titleHeader).OfType<TextBlock>()
                        .FirstOrDefault(text=>text.Text=="歌词管理");
                    double FirstX(FrameworkElement control)=>
                        control.TransformToVisual(_titleHeader).TransformPoint(new(0,0)).X;
                    var titleEnd=title==null?double.NaN:FirstX(title)+title.ActualWidth;
                    var currentX=FirstX(_locate);
                    var currentEnd=currentX+_locate.ActualWidth;
                    var toggleX=FirstX(_paneSwitch);
                    var toggleEnd=toggleX+_paneSwitch.ActualWidth;
                    var captionStart=_titleHeader.ActualWidth-_captionInset.ActualWidth;
                    Record("520 DIP 紧凑窗的标题、定位、返回和系统按钮互不遮挡",
                        minimum&&title is {ActualWidth:>=40}&&_locate.ActualWidth>=32&&
                        _paneSwitch.Visibility==Visibility.Visible&&_paneSwitch.ActualWidth>=32&&
                        titleEnd<=currentX+1.25&&currentEnd<=toggleX+1.25&&toggleEnd<=captionStart+1.25&&
                        !_titleHeader.Children.Contains(_follow),
                        new{minimum,width=_titleHeader.ActualWidth,titleEnd,currentX,currentEnd,toggleX,toggleEnd,captionStart});
                    var dragArea=toggleX-currentEnd-_titleHeader.ColumnSpacing*2;
                    var narrowTip=ToolTipService.GetToolTip(_locate)?.ToString()??"";
                    Record("最窄窗只缩短左置播放胶囊，保留状态图标与歌名并留下拖拽空白",
                        _narrowTitle&&_now.Text==music.Title&&_locate.MaxWidth<=112&&dragArea>=38&&
                        narrowTip.Contains(music.Title)&&narrowTip.Contains(music.Playing?"正在播放":"已暂停")&&
                        (_meter.Visibility==Visibility.Visible||_pausedIcon.Visibility==Visibility.Visible),
                        new{dragArea,title=_now.Text,_locate.MaxWidth,narrowTip});
                }
                finally
                {
                    AppWindow.Resize(wide);await WaitForInspection(()=>!_compact&&!_narrowTitle);
                    UpdatePlayback();
                    Record("返回宽窗后播放胶囊恢复原状态文案与宽度",
                        !_narrowTitle&&_locate.MaxWidth==210&&_now.Text.Contains("已暂停")&&_now.Text.Contains(music.Title));
                }
            });

            await Step("离线偏移提示和归零",async()=>
            {
                Owner.Track=duplicate;
                await RefreshEntries(music.Key);
                TrackLyricTiming.Set(Owner.Prefs.LyricsOffsets,music.Key,.8);
                PlaybackTimingChanged();
                TrackLyricTiming.Set(Owner.Prefs.LyricsOffsets,duplicate.Key,-.3);
                var offset=_offsetButton;
                var icon=_offsetResetIcon;
                _offsetHovered=false;
                UpdateOffsetResetVisual();
                var explainsOffline=offset!=null&&AutomationProperties.GetHelpText(offset).Contains("此曲未播放")&&
                    AutomationProperties.GetHelpText(offset).Contains("归零");
                var readoutVisible=_offsetReadout is {Visibility:Visibility.Visible,Opacity:>.5};
                var iconAtRest=icon is {Visibility:Visibility.Visible,Opacity:>.5};
                var available=offset is {IsEnabled:true,IsTabStop:true}&&explainsOffline&&readoutVisible&&!iconAtRest;
                Record("离线歌曲显示已存时差，微调禁用，静止时只显示数值",
                    _earlier is {IsEnabled:false}&&_later is {IsEnabled:false}&&available,_offsetReadout?.Text);
                var width=offset?.ActualWidth??0;
                try
                {
                    _offsetHovered=true;
                    UpdateOffsetResetVisual();
                    var hoverSwapped=await WaitForInspection(()=>icon is {Visibility:Visibility.Visible,Opacity:>.5}&&
                        _offsetReadout is {} label&&(label.Visibility==Visibility.Collapsed||label.Opacity<.5));
                    var stayedInPlace=offset!=null&&width>0&&Math.Abs(offset.ActualWidth-width)<=.5;
                    if(hoverSwapped&&offset is {IsEnabled:true})InvokeInspectionButton(offset);
                    var cleared=await WaitForInspection(()=>TrackLyricTiming.Get(Owner.Prefs.LyricsOffsets,music.Key)==0&&
                        icon is not {Visibility:Visibility.Visible,Opacity:>.5}&&
                        _offsetReadout is {Text:"原始时间",Visibility:Visibility.Visible,Opacity:>.5});
                    Record("悬停原位显示归零图标，无需菜单，点击只清除此曲偏移",
                        hoverSwapped&&stayedInPlace&&cleared&&Math.Abs(TrackLyricTiming.Get(Owner.Prefs.LyricsOffsets,duplicate.Key)+.3)<.001,
                        new{hoverSwapped,stayedInPlace,cleared,other=TrackLyricTiming.Get(Owner.Prefs.LyricsOffsets,duplicate.Key)});
                }
                finally{_offsetHovered=false;UpdateOffsetResetVisual();}
            });

            await Step("手动选词不受时长缺失限制",async()=>
            {
                var noDuration=Sample("library-inspection-no-duration","Unknown track length",0);
                File.WriteAllText(Path.Combine(imported,LyricLibraryStore.FileToken(noDuration.Key)+".ttml"),
                    LyricDocument.Export(timed,true));
                Owner.Track=noDuration;
                var wide=AppWindow.Size;
                var scale=Math.Max(1,Native.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))/96d);
                AppWindow.Resize(new SizeInt32((int)Math.Round(550*scale),(int)Math.Round(555*scale)));
                await WaitForInspection(()=>_compact);
                var opening=Show(anchor,true,true);
                try
                {
                    ContentDialog? popup=null;
                    var visible=await WaitForInspection(()=>(popup=InspectionPopup()) is {ActualWidth:>0});
                    Record("播放器未报时长时可手动选词",visible&&Service.Library.Find(noDuration.Key)==null,_feedback.Text);
                    if(popup!=null)
                    {
                        var native=popup;
                        var nativePreview=InspectionTree(native).OfType<ListView>().Single(
                            element=>AutomationProperties.GetName(element)=="完整歌词预览");
                        var choices=InspectionTree(native).OfType<ListView>().Single(
                            element=>AutomationProperties.GetName(element)=="歌词候选版本");
                        var populated=await WaitForInspection(()=>choices.Items.Count==1&&
                            nativePreview.Items.Count==timed.Length&&nativePreview.ActualHeight>0);
                        var enoughRows=populated&&await WaitForInspection(()=>VisibleLyricRows(nativePreview)>=2);
                        Record("紧凑窗口也有至少两句完整歌词可读",enoughRows,
                            new{visibleRows=VisibleLyricRows(nativePreview),previewHeight=nativePreview.ActualHeight});
                        var panel=InspectionTree(native).OfType<TextBlock>().FirstOrDefault(
                            element=>Equals(element.Tag,"lyric-candidate-score"));
                        var previewPosition=nativePreview.TransformToVisual((FrameworkElement)native.Content)
                            .TransformPoint(new(0,0)).Y;
                        var panelPosition=panel?.TransformToVisual((FrameworkElement)native.Content)
                            .TransformPoint(new(0,0)).Y??double.NaN;
                        Record("紧凑单候选为歌词预览释放高度且评分固定在上面",populated&&_compact&&
                            nativePreview.ActualHeight>choices.ActualHeight&&panel is {ActualHeight:>0}&&
                            panelPosition+panel.ActualHeight<=previewPosition+1,
                            new{compact=_compact,choices=choices.Items.Count,choicesHeight=choices.ActualHeight,
                                previewHeight=nativePreview.ActualHeight,panelPosition,previewPosition});
                    }
                }
                finally
                {
                    InspectionPopup()?.Hide();
                    await opening.WaitAsync(TimeSpan.FromSeconds(5));
                    AppWindow.Resize(wide);
                }
                Record("关闭临时选词不写入未确认曲目",Service.Library.Find(noDuration.Key)==null);
            });

            await Step("已删除曲目可定位并恢复",async()=>
            {
                var before=Service.Library.Find(duplicate.Key)!;
                Service.Clear(before);
                LibraryChanged();
                Owner.Track=duplicate;
                await Show(anchor,true);
                Record("定位已删除歌曲提供可见恢复入口",_entry is {Deleted:true} hidden&&hidden.Key==duplicate.Key&&
                    _emptyAction.Visibility==Visibility.Visible&&_emptyAction.Content?.ToString()?.Contains("恢复")==true,
                    new{feedback=_feedback.Text,action=_emptyAction.Content?.ToString()});
                if(_entry?.Deleted!=true||_emptyAction.Visibility!=Visibility.Visible)return;
                InvokeInspectionButton(_emptyAction);
                ContentDialog? confirm=null;
                var shown=await WaitForInspection(()=>(confirm=InspectionPopup()) is {ActualWidth:>0});
                try
                {
                    var restore=confirm==null?null:FindInspectionButton(confirm,confirm.PrimaryButtonText);
                    if(shown&&restore!=null)InvokeInspectionButton(restore);
                    else Record("恢复前要求用户确认",false);
                    await WaitForInspection(()=>Service.Library.Find(duplicate.Key)?.Deleted==false);
                    var newDialog=await WaitForInspection(()=>InspectionPopup() is { } candidate&&candidate!=confirm&&candidate.ActualWidth>0);
                    Record("恢复后原曲可见并进入重新搜索",Service.Library.Find(duplicate.Key) is {Deleted:false,HasLyrics:false}&&newDialog,
                        new{newDialog,feedback=_feedback.Text});
                }
                finally
                {
                    InspectionPopup()?.Hide();
                    await WaitForInspection(()=>!OperationInProgress);
                }
            });

            await Step("清空歌词保留曲目和偏移并进入重搜",async()=>
            {
                var alternate=Service.Library.Find(duplicate.Key)!;
                Service.Library.Replace(alternate,alternate with{Lines=timed,Source="同步歌词 · LRCLIB"});
                TrackLyricTiming.Set(Owner.Prefs.LyricsOffsets,music.Key,.6);
                Owner.Track=music;
                await Show(anchor,true);
                var operation=ClearForRescan(_entry!);
                ContentDialog? confirm=null;
                try
                {
                    await WaitForInspection(()=>(confirm=InspectionPopup()) is {ActualWidth:>0});
                    var primary=confirm==null?null:FindInspectionButton(confirm,confirm.PrimaryButtonText);
                    if(primary!=null)InvokeInspectionButton(primary);
                    var results=await WaitForInspection(()=>InspectionPopup() is { } candidate&&candidate!=confirm&&
                        candidate.IsPrimaryButtonEnabled);
                    var saved=Service.Library.Find(music.Key);
                    Record("确认清空后歌曲仍在库中，打开可用的重新搜索",saved is {Deleted:false,HasLyrics:false}&&
                        TrackLyricTiming.Get(Owner.Prefs.LyricsOffsets,music.Key)==.6&&results,
                        new{results,offset=TrackLyricTiming.Get(Owner.Prefs.LyricsOffsets,music.Key)});
                }
                finally{InspectionPopup()?.Hide();await operation.WaitAsync(TimeSpan.FromSeconds(6));}
            });

            await Step("普通 LRC 打开逐行视图并保留校验和焦点",async()=>
            {
                var song=Sample("library-inspection-editor-lrc","LRC focus sample");
                var entry=Service.Observe(song);
                var edited=Service.Library.Replace(entry,entry with
                {
                    Source="同步歌词 · 验收样本",Lines=[new(6,"Keep the first line"),new(18,"Keep the second line")]
                });
                await RefreshEntries(edited.Key);
                if(_entry?.Key!=edited.Key)throw new InvalidOperationException("The LRC song could not be selected.");
                await BeginEditor(_entry);
                try
                {
                    var visual=await WaitForInspection(()=>_editor?.Visibility==Visibility.Collapsed&&
                        _draftLines is {Visibility:Visibility.Visible,ActualHeight:>0}&&_draftLines.Items.Count==2);
                    Record("普通 LRC 默认看到可直接输入的歌词行",
                        visual&&FindInspectionButton(_actions,"LRC 源码")!=null&&!(await InlineInput(0,"Original")).IsReadOnly,
                        new{visual,lineCount=_draftLines?.Items.Count});
                    var pristine=!IsDirty;
                    await ToggleEditorSource();
                    await ToggleEditorSource();
                    Record("未改歌词时往返源码不制造未保存草稿",pristine&&!IsDirty&&!_editorSourceVisible&&
                        (await InlineInput(0,"Original")).Text=="Keep the first line");

                    await ToggleEditorSource();
                    var originalSource=_editor!.Text;
                    _editor.Text=originalSource.Replace("Keep the first line","Temporary edit",StringComparison.Ordinal);
                    await ToggleEditorSource();
                    await ToggleEditorSource();
                    _editor.Text=originalSource;
                    await ToggleEditorSource();
                    Record("源码改写后恢复原文再返回逐行，不残留假脏态",!IsDirty&&!_editorSourceVisible&&
                        (await InlineInput(0,"Original")).Text=="Keep the first line");

                    var timing=await InlineInput(0,"Timestamp");
                    timing.Text="not a time";
                    await SaveEditor();
                    Record("无效时间给出行号并保留原稿",_editorError is {IsOpen:true}&&_editorError.Message.Contains("第 1 行")&&
                        Service.Library.Find(edited.Key)?.Lines?[0].Seconds==6);
                    timing.Text="6";
                    for(var index=0;index<2;index++)
                    {
                        FocusEditorLine(index);
                        if(InlineControl(index,"Remove") is not Microsoft.UI.Xaml.Controls.Primitives.ToggleButton remove)
                            throw new InvalidOperationException("没有找到删除行按钮。");
                        remove.IsChecked=true;
                    }
                    await SaveEditor();
                    Record("逐行编辑禁止移除全部歌词并给出可见提示",
                        _editorError is {IsOpen:true}&&_editorError.Message.Contains("请保留一行歌词")&&
                        Service.Library.Find(edited.Key)?.Lines?.Length==2);
                    if(InlineControl(1,"Remove") is Microsoft.UI.Xaml.Controls.Primitives.ToggleButton restore)
                        restore.IsChecked=false;
                    FocusEditorLine(1);
                    var focused=await WaitForInspection(()=>InspectionFocusIsInside(_editorPane));
                    var shortcut=_root.KeyboardAccelerators.Any(accelerator=>
                        accelerator.Key==Windows.System.VirtualKey.S&&
                        accelerator.Modifiers==Windows.System.VirtualKeyModifiers.Control&&
                        ReferenceEquals(accelerator.ScopeOwner,_root));
                    Record("焦点留在页内编辑区，保留 Ctrl+S",focused&&shortcut&&_editor?.Visibility==Visibility.Collapsed,
                        new{focused,shortcut,foreground=_foreground});
                    await SaveEditor();
                    Record("保留的 LRC 歌词成功写回原曲",Service.Library.Find(edited.Key)?.Lines is [{Text:"Keep the second line"}]&&
                        _editor==null);
                }
                finally{if(_editor!=null){EndEditor();RenderDetail();}}
            });

            await Step("旧版缺词重复项与原曲",async()=>
            {
                const string song="街角的风";
                const double songDuration=206.2;
                const double staleDuration=172.5;
                var library=Service.Library;
                var storeFolder=Path.Combine(Preferences.DataPath,"lyric-library");

                LyricLibraryEntry Seed(string title,double seconds,bool populated)
                {
                    var key=MediaRules.TrackKey(music.Source,title,music.Artist,music.Album,seconds);
                    var item=library.Observe(key,title,music.Artist,music.Album,music.Source,seconds);
                    return populated?library.Replace(item,item with
                    {
                        Source="同步歌词 · 验收样本",
                        Lines=[new(6,"街边亮起了灯"),new(18,"风经过长街"),new(40,"今晚正好")]
                    }):item;
                }

                var original=Seed(song,songDuration,true);
                var duplicateWithoutLyrics=Seed(song,staleDuration,false);
                var previousTrack=Seed("夜晚的另一首歌",staleDuration,true);
                ResetFilters(apply:false);
                await RefreshEntries(original.Key);
                await WaitForInspection(()=>_shown.Any(item=>item.Key==original.Key)&&
                    _shown.Any(item=>item.Key==previousTrack.Key));
                var visible=_shown.Where(item=>item.Title==song).ToArray();
                var originalOnDisk=File.Exists(Path.Combine(storeFolder,LyricLibraryStore.FileToken(original.Key)+".json"));
                var duplicateOnDisk=File.Exists(Path.Combine(storeFolder,LyricLibraryStore.FileToken(duplicateWithoutLyrics.Key)+".json"));
                var preservedRecords=original.Key!=duplicateWithoutLyrics.Key&&originalOnDisk&&duplicateOnDisk;
                Record("旧版同曲缺词副本不再显示，歌词及磁盘记录保留",
                    visible.Length==1&&visible[0].Key==original.Key&&visible[0].HasLyrics&&!visible[0].HasTranslation&&
                    _shown.Any(item=>item.Key==previousTrack.Key)&&preservedRecords,
                    new{visible=visible.Length,originalOnDisk,duplicateOnDisk,preservedRecords});

                var originalFile=Path.Combine(storeFolder,LyricLibraryStore.FileToken(original.Key)+".json");
                var duplicateFile=Path.Combine(storeFolder,LyricLibraryStore.FileToken(duplicateWithoutLyrics.Key)+".json");
                var originalBytes=File.ReadAllBytes(originalFile);
                var duplicateBytes=File.ReadAllBytes(duplicateFile);
                var cleanup=_cleanupDuplicates??throw new InvalidOperationException("Missing cleanup button.");
                var filters=(Flyout)_filterOptions.Flyout!;
                var cleanupWasAvailable=false;
                async Task<bool> ConfirmCleanup(bool apply)
                {
                    ContentDialog? confirmation=null;
                    try
                    {
                        InvokeInspectionButton(_filterOptions);
                        var commandVisible=await WaitForInspection(()=>cleanup.IsLoaded&&
                            cleanup.Visibility==Visibility.Visible&&cleanup.ActualHeight>0);
                        cleanupWasAvailable|=commandVisible;
                        if(!commandVisible)return false;
                        InvokeInspectionButton(cleanup);
                        var visible=await WaitForInspection(()=>(confirmation=InspectionPopup()) is {ActualWidth:>0});
                        if(!visible||confirmation==null)return false;
                        if(apply)
                        {
                            var primary=FindInspectionButton(confirmation,confirmation.PrimaryButtonText);
                            if(primary==null)return false;
                            InvokeInspectionButton(primary);
                            await WaitForInspection(()=>!OperationInProgress);
                        }
                        else
                        {
                            var cancel=FindInspectionButton(confirmation,confirmation.CloseButtonText);
                            if(cancel==null)return false;
                            InvokeInspectionButton(cancel);
                            await WaitForInspection(()=>!OperationInProgress);
                        }
                        return confirmation.Title?.ToString()?.Contains("清理无词重复项")==true;
                    }
                    finally
                    {
                        if(OperationInProgress)confirmation?.Hide();
                        filters.Hide();
                        await WaitForInspection(()=>!OperationInProgress&&cleanup.Visibility==Visibility.Collapsed);
                    }
                }

                var cancelled=await ConfirmCleanup(false);
                Record("检测到旧版副本时从筛选浮层打开清理确认",cleanupWasAvailable&&cancelled);
                Record("取消清理保留两份原始记录字节",cancelled&&
                    File.ReadAllBytes(originalFile).SequenceEqual(originalBytes)&&
                    File.ReadAllBytes(duplicateFile).SequenceEqual(duplicateBytes));
                var accepted=await ConfirmCleanup(true);
                var archived=library.Find(duplicateWithoutLyrics.Key);
                var validArchive=accepted&&archived is {Deleted:true,HasLyrics:false}&&
                    File.Exists(duplicateFile)&&File.ReadAllBytes(originalFile).SequenceEqual(originalBytes);
                Record("确认清理后仅归档无词副本，原歌词文件与归档记录保留",
                    validArchive,new{accepted,archived=archived?.Deleted,lyricsPreserved=library.Find(original.Key)?.HasLyrics});
                if(!validArchive)return;

                var systemDeleted=Array.IndexOf(Filters,"已删除");
                ResetFilters(systemDeleted,apply:false);
                await RefreshEntries(duplicateWithoutLyrics.Key);
                var selectable=await WaitForInspection(()=>_entry?.Key==duplicateWithoutLyrics.Key&&
                    _entry.Deleted&&_emptyAction.Visibility==Visibility.Visible);
                Record("归档副本可从已删除列表选择并恢复",selectable&&
                    _shown.Any(item=>item.Key==duplicateWithoutLyrics.Key&&item.Deleted));
                if(!selectable)return;
                InvokeInspectionButton(_emptyAction);
                ContentDialog? restoreDialog=null;
                try
                {
                    if(!await WaitForInspection(()=>(restoreDialog=InspectionPopup()) is {ActualWidth:>0})||
                        restoreDialog==null)throw new InvalidOperationException("Missing archive restore dialog.");
                    var restore=FindInspectionButton(restoreDialog,restoreDialog.PrimaryButtonText)
                        ??throw new InvalidOperationException("Missing archive restore button.");
                    InvokeInspectionButton(restore);
                    var restored=await WaitForInspection(()=>library.Find(duplicateWithoutLyrics.Key)?.Deleted==false&&
                        InspectionPopup() is { } selection&&selection!=restoreDialog&&selection.IsPrimaryButtonEnabled);
                    Record("恢复归档后可在候选中找回原录音的歌词",
                        restored&&File.Exists(duplicateFile)&&File.ReadAllBytes(originalFile).SequenceEqual(originalBytes),
                        new{restored,key=_entry?.Key});
                }
                finally{InspectionPopup()?.Hide();await WaitForInspection(()=>!OperationInProgress);}
            });

            await Step("纯音乐修改提示自动消失",async()=>
            {
                Owner.Track=plain;
                var original=Service.Library.Find(music.Key)!;
                await RefreshEntries(music.Key);
                ClearFeedback();
                await Task.Delay(85);
                double CardBottom()=>_readingCard.TransformToVisual(_root).TransformPoint(new(0,_readingCard.ActualHeight)).Y;
                var before=CardBottom();
                ShowFeedback("歌词已保存");
                _root.UpdateLayout();
                var normalFooter=_feedbackStrip.TransformToVisual(_root).TransformPoint(new(0,0));
                var normalWidth=_feedbackStrip.ActualWidth;
                await ToggleInstrumental(original);
                var visible=_feedbackStrip.Visibility==Visibility.Visible&&_feedback.Text==$"《{music.Title}》已标记为纯音乐";
                await Task.Delay(85);
                var whileShown=CardBottom();
                var footer=_feedbackStrip.TransformToVisual(_root).TransformPoint(new(0,0));
                var sameFooter=Grid.GetRow(_feedbackHost)==2&&Math.Abs(footer.Y-normalFooter.Y)<=1&&
                    Math.Abs(footer.X-normalFooter.X)<=1&&Math.Abs(_feedbackStrip.ActualWidth-normalWidth)<=1;
                var heights=new HashSet<int>();
                var fullFooterHeight=_feedbackHost.ActualHeight;
                void SampleFooter(object? sender,SizeChangedEventArgs e)
                {
                    if(_feedbackExit!=null&&e.NewSize.Height>1&&e.NewSize.Height<fullFooterHeight-1)
                        heights.Add((int)Math.Round(e.NewSize.Height));
                }
                _feedbackHost.SizeChanged+=SampleFooter;
                bool cleared;
                try{cleared=await WaitForInspection(()=>_feedbackStrip.Visibility==Visibility.Collapsed&&_feedback.Text.Length==0);}
                finally{_feedbackHost.SizeChanged-=SampleFooter;}
                await Task.Delay(85);
                var after=CardBottom();
                Record("纯音乐短提示沿用底部状态栏并在收起后恢复歌词区",visible&&cleared&&sameFooter&&
                    whileShown<=footer.Y&&Math.Abs(before-after)<=1,new{before,whileShown,after,sameFooter,footer.Y,normalWidth});
                Record("底部提示退出时歌词区逐帧接回高度",!Owner.Prefs.Animations||!Ui.SystemAnimationsEnabled||heights.Count>=2,
                    new{intermediateHeights=heights.OrderDescending().ToArray()});
                var stillInstrumental=Service.Library.Find(music.Key)?.Instrumental==true&&
                    _timelineEmpty.Visibility==Visibility.Visible&&_timelineEmpty.Text.Contains("纯音乐");
                Record("标记纯音乐成功提示自动收起，曲目状态仍保留",visible&&cleared&&stillInstrumental,
                    new{visible,cleared,stillInstrumental});

                var marked=Service.Library.Find(music.Key)!;
                await ToggleInstrumental(marked);
                var returned=_feedbackStrip.Visibility==Visibility.Visible&&_feedback.Text==$"《{music.Title}》已取消纯音乐标记";
                ShowFeedback("读取歌词失败，请重试。",FeedbackKind.Error);
                await Task.Delay(3300);
                var errorRetained=_feedbackStrip.Visibility==Visibility.Visible&&_feedback.Text=="读取歌词失败，请重试。";
                Record("取消纯音乐的短提示不会误清新错误",returned&&errorRetained&&Service.Library.Find(music.Key)?.Instrumental==false,
                    new{returned,errorRetained});
                ClearFeedback();
            });

            await Step("普通、进度和错误提示的统一收尾",async()=>
            {
                const string matched="已自动匹配：酷狗音乐";
                await AfterChange(music.Key,matched,reloadPlayback:false);
                var shown=_feedback.Text==matched&&_feedbackDismissal?.Interval==TimeSpan.FromSeconds(3);
                await RefreshEntries(music.Key,force:true);
                var stillShown=_feedback.Text==matched;
                var expired=await WaitForInspection(()=>_feedback.Text.Length==0&&_feedbackStrip.Visibility==Visibility.Collapsed);
                Record("自动匹配提示在同一曲目刷新时保留并自行淡出",shown&&stillShown&&expired);

                SetBusy(true);
                ShowFeedback("正在导出 1 / 2",FeedbackKind.Progress);
                await Task.Delay(3200);
                var held=_feedback.Text=="正在导出 1 / 2"&&_feedbackDismissal==null;
                SetBusy(false);
                var stopped=await WaitForInspection(()=>_feedback.Text.Length==0);
                Record("进行中的进度持续显示，停止后收起",held&&stopped);

                ShowFeedback("歌词已复制");
                var firstTimer=_feedbackDismissal;
                ShowFeedback("歌词已复制");
                var keptFresh=_feedbackDismissal!=null&&!ReferenceEquals(firstTimer,_feedbackDismissal);
                ShowFeedback("导出失败，请重试。",FeedbackKind.Error);
                var longer=_feedbackDismissal?.Interval==TimeSpan.FromSeconds(9);
                DismissFeedback();
                var dismissed=await WaitForInspection(()=>_feedback.Text.Length==0);
                Record("相同提示重开计时，错误能单独关闭",keptFresh&&longer&&dismissed);
            });

            await Step("曲目信息右键菜单",async()=>
            {
                var other=Service.Observe(Sample("library-menu-target","Menu test") with{Album=""});
                ResetFilters(apply:false);
                await RefreshEntries(music.Key,force:true);
                var card=_detailHeading.Children.OfType<Border>().First();
                var heroMenu=(MenuFlyout)card.ContextFlyout!;
                heroMenu.ShowAt(card);
                await WaitForInspection(()=>heroMenu.Items.Count>0);
                var copies=new[]{"复制歌名","复制歌手名","复制专辑名","全部复制"};
                Record("歌曲信息卡只显示四个复制操作",heroMenu.Items.OfType<MenuFlyoutItem>()
                    .Select(item=>item.Text).SequenceEqual(copies));
                heroMenu.Hide();
                MenuFlyout? rowMenu=null;
                bool IsMenuItemReady(MenuFlyoutItem item)=>item.IsLoaded&&item.IsEnabled&&item.ActualHeight>0&&
                    _root.XamlRoot is {} root&&VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
                        .Any(popup=>popup.IsOpen&&InspectionTree(popup.Child).Any(node=>ReferenceEquals(node,item)));
                async Task<MenuFlyoutItem> OpenRowCommand(string key,string label)
                {
                    if(!await WaitForInspection(()=>!OperationInProgress&&!_selecting&&!_locating&&!_refreshing&&
                        !_multiple&&_editor==null&&!heroMenu.Items.OfType<MenuFlyoutItem>().Any(IsMenuItemReady)))
                        throw new InvalidOperationException($"曲库仍忙，无法检查歌曲行菜单：忙碌={OperationInProgress}，"+
                            $"选择={_selecting}，定位={_locating}，刷新={_refreshing}，多选={_multiple}，编辑={_editor!=null}。");
                    var targetRow=_songRows.Single(row=>row.Key==key);
                    _songs.ScrollIntoView(targetRow);
                    ListViewItem? container=null;
                    if(!await WaitForInspection(()=>(container=_songs.ContainerFromItem(targetRow) as ListViewItem) is
                        {IsLoaded:true,IsEnabled:true,ContextFlyout:MenuFlyout}&&ReferenceEquals(container.Content,targetRow))||
                        container?.ContextFlyout is not MenuFlyout menu)
                        throw new InvalidOperationException("没有找到当前歌曲行的菜单。");
                    rowMenu=menu;
                    menu.ShowAt(container);
                    MenuFlyoutItem? command=null;
                    if(!await WaitForInspection(()=>(command=menu.Items.OfType<MenuFlyoutItem>()
                        .SingleOrDefault(item=>item.Text==label)) is {} item&&IsMenuItemReady(item)&&
                        FrameworkElementAutomationPeer.CreatePeerForElement(item)?.IsEnabled()==true)||command==null)
                        throw new InvalidOperationException($"歌曲行菜单的《{label}》未就绪。可用={command?.IsEnabled}，已加载={command?.IsLoaded}。");
                    return command;
                }
                async Task<bool> DeleteFromRow(MenuFlyoutItem remove,LyricLibraryEntry target,bool accept)
                {
                    ContentDialog? dialog=null;
                    try
                    {
                        if(FrameworkElementAutomationPeer.CreatePeerForElement(remove)?.GetPattern(PatternInterface.Invoke)
                            is not IInvokeProvider invoke)return false;
                        invoke.Invoke();
                        if(!await WaitForInspection(()=>(dialog=InspectionPopup()) is {ActualWidth:>0})||dialog==null)return false;
                        var namesTarget=dialog.Content is TextBlock message&&message.Text.Contains(target.Title)&&
                            !message.Text.Contains(music.Title)&&dialog.DefaultButton==ContentDialogButton.Close;
                        var button=FindInspectionButton(dialog,accept?dialog.PrimaryButtonText:dialog.CloseButtonText);
                        if(button==null)return false;
                        InvokeInspectionButton(button);
                        await WaitForInspection(()=>!OperationInProgress);
                        return namesTarget;
                    }
                    finally
                    {
                        dialog?.Hide();
                        rowMenu?.Hide();
                        await WaitForInspection(()=>!IsMenuItemReady(remove)&&InspectionPopup()==null&&!OperationInProgress);
                    }
                }
                try
                {
                    const string removeLabel="删除此曲信息";
                    var command=await OpenRowCommand(other.Key,removeLabel);
                    var labels=rowMenu!.Items.Select(item=>item is MenuFlyoutItem cmd?cmd.Text:"—").ToArray();
                    Record("列表右键含四种复制、分隔、纯音乐与红色删除，缺专辑时禁用复制专辑",
                        labels.SequenceEqual(copies.Concat(new[]{"—","标记为纯音乐",removeLabel}))&&
                        rowMenu.Items[2] is MenuFlyoutItem {IsEnabled:false}&&
                        command.Foreground is SolidColorBrush critical&&critical.Color.R>critical.Color.G,
                        labels);
                    var cancelled=await DeleteFromRow(command,other,false);
                    Record("右键非当前歌曲取消删除后两首曲目都保留",cancelled&&_entry?.Key==music.Key&&
                        Service.Library.Find(other.Key)?.Deleted==false&&Service.Library.Find(music.Key)?.Deleted==false);
                    var mark=await OpenRowCommand(other.Key,"标记为纯音乐");
                    var playbackKey=Owner.Track?.Key;
                    if(FrameworkElementAutomationPeer.CreatePeerForElement(mark)?.GetPattern(PatternInterface.Invoke)
                        is not IInvokeProvider markAction)throw new InvalidOperationException("纯音乐菜单无法调用");
                    markAction.Invoke();
                    await WaitForInspection(()=>!OperationInProgress&&Service.Library.Find(other.Key)?.Instrumental==true);
                    Record("右键标记另一首为纯音乐时保留歌曲详情和播放器，底栏提示带歌名",
                        _entry?.Key==music.Key&&(_songs.SelectedItem as SongRow)?.Key==music.Key&&Owner.Track?.Key==playbackKey&&
                        Service.Library.Find(other.Key)?.Instrumental==true&&_feedback.Text==$"《{other.Title}》已标记为纯音乐");
                    rowMenu?.Hide();
                    await WaitForInspection(()=>!IsMenuItemReady(mark));
                    var accepted=await DeleteFromRow(await OpenRowCommand(other.Key,removeLabel),other,true);
                    Record("二次确认只删除右键的曲目，保留原详情并显示被删除的歌名",accepted&&
                        Service.Library.Find(other.Key)?.Deleted==true&&Service.Library.Find(music.Key)?.Deleted==false&&
                        _entry?.Key==music.Key&&Owner.Track?.Key==playbackKey&&_feedback.Text==$"已删除《{other.Title}》的歌词记录");
                    var selected=Service.Observe(Sample("library-menu-selected","Selected menu test"));
                    await RefreshEntries(selected.Key,force:true);
                    var acceptedSelected=await DeleteFromRow(await OpenRowCommand(selected.Key,removeLabel),selected,true);
                    Record("右键删除当前曲后保留它的已删除详情",acceptedSelected&&_entry is {Deleted:true} deleted&&deleted.Key==selected.Key&&
                        _songs.SelectedIndex==-1&&Owner.Track?.Key==playbackKey&&_feedback.Text==$"已删除《{selected.Title}》的歌词记录");
                }
                finally
                {
                    rowMenu?.Hide();heroMenu.Hide();InspectionPopup()?.Hide();
                    await WaitForInspection(()=>InspectionPopup()==null&&!OperationInProgress);
                }
            });

            await Step("空歌词草稿识别 LRC 与 TTML",async()=>
            {
                var entryToEdit=Service.Observe(Sample("library-inspection-paste-format","Pasted lyrics"));
                ResetFilters(apply:false);
                await RefreshEntries(entryToEdit.Key,force:true);
                if(!await WaitForInspection(()=>_entry?.Key==entryToEdit.Key&&!OperationInProgress&&!_selecting&&!_locating&&!_multiple))
                    throw new InvalidOperationException("没有选中测试草稿对应的歌曲。");
                await BeginEditor(_entry!);
                if(_editor is not {} editor)throw new InvalidOperationException("没有打开空草稿");
                try
                {
                    await ToggleEditorSource();
                    editor.Text="[00:02.10]Pasted from LRC";
                    var lrc=await WaitForInspection(()=>_editorSourceTimed&&!_editorTtml&&
                        FindInspectionButton(_actions,"返回逐行视图")!=null&&
                        editor.FontFamily.Source.Contains("Cascadia Mono")&&FindInspectionButton(_actions,"插入播放时间")!=null);
                    Record("空草稿粘贴 LRC 后启用等宽和时间戳操作",lrc,
                        new{_editorSourceTimed,_editorTtml,font=editor.FontFamily.Source});
                    editor.Text="<tt><body><div><p begin=\"1s\" end=\"3s\">Pasted from TTML</p></div></body></tt>";
                    var ttml=await WaitForInspection(()=>_editorTtml&&FindInspectionButton(_actions,"插入播放时间")==null);
                    var serialized=editor.Text;
                    await CaptureTime();
                    await ToggleEditorSource();
                    var parsed=await InlineInput(0,"Original");
                    Record("空草稿粘贴 TTML 后保护 XML，并可回到同页的编辑行",ttml&&editor.Text==serialized&&
                        !_editorSourceVisible&&parsed.Text=="Pasted from TTML"&&IsDirty,new{ttml,_editorSourceVisible});
                    await ToggleEditorSource();
                    editor.Text="<tt><body>";
                    await ToggleEditorSource();
                    Record("无效 TTML 给出可关闭的草稿错误",_editorError is {IsOpen:true,IsClosable:true}&&
                        _editorSourceVisible&&editor.Text=="<tt><body>");
                }
                finally{EndEditor();RenderDetail();}
            });

            await Step("已删除记录支持批量恢复",async()=>
            {
                var fixtures=Enumerable.Range(1,3).Select(index=>Service.Clear(Service.Observe(
                    Sample($"library-batch-restore-{index}",$"Batch restore {index}")))).ToArray();
                ResetFilters(9,false);
                await RefreshEntries(force:true);
                await SetMultiple(true);
                try
                {
                    var targets=fixtures.Take(2).ToArray();
                    if(targets.Any(target=>_shown.All(item=>item.Key!=target.Key||!item.Deleted)))
                        throw new InvalidOperationException("缺少已删除的验收曲目");
                    foreach(var target in targets)_checked.Add(target.Key);
                    ApplyFilter();
                    var restore=RestoreChecked();
                    ContentDialog? dialog=null;
                    try
                    {
                        if(!await WaitForInspection(()=>(dialog=InspectionPopup()) is {ActualWidth:>0})||dialog==null)
                            throw new InvalidOperationException("没有打开恢复记录确认");
                        InvokeInspectionButton(FindInspectionButton(dialog,"恢复记录")!);
                        await restore.WaitAsync(TimeSpan.FromSeconds(5));
                        Record("批量恢复仅恢复已选记录，并从已删除视图移除",
                            targets.All(target=>Service.Library.Find(target.Key) is {Deleted:false,HasLyrics:false})&&
                            targets.All(target=>_shown.All(row=>row.Key!=target.Key)&&!_checked.Contains(target.Key))&&
                            Service.Library.Find(fixtures[2].Key)?.Deleted==true&&
                            _feedback.Text.Contains("已恢复 2 首"));
                    }
                    finally{dialog?.Hide();await restore.WaitAsync(TimeSpan.FromSeconds(5));}
                }
                finally{ExitMultiple();ResetFilters();}
            });
        }
        catch(Exception error){Record("检查完成",false,error.ToString());}
        finally
        {
            Owner.Prefs.Theme=initialTheme;
            Owner.Track=initialTrack;
            Owner.Prefs.AutoLyrics=initialAutoLyrics;
            _candidateSearchInspection=previousCandidateSearch;
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            await File.WriteAllTextAsync(outputPath,JsonSerializer.Serialize(new
            {
                passed=checks.Count(check=>check.Pass),
                total=checks.Count,
                checks
            },new JsonSerializerOptions
            {
                WriteIndented=true,
                NumberHandling=System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
            }));
        }
    }

    private static bool IsVisibleInside(DependencyObject element,DependencyObject ancestor)
    {
        for(var node=element;node!=null;node=VisualTreeHelper.GetParent(node))
        {
            if(node is UIElement {Visibility:Visibility.Collapsed})return false;
            if(ReferenceEquals(node,ancestor))return true;
        }
        return false;
    }

    private static int VisibleLyricRows(ListView preview)
    {
        var viewport=InspectionTree(preview).OfType<ScrollViewer>().FirstOrDefault();
        if(viewport==null||viewport.ViewportHeight<=0)return 0;
        var visible=0;
        foreach(var item in InspectionTree(preview).OfType<ListViewItem>())
        {
            if(item.Content is not LineRow row)continue;
            var original=InspectionTree(item).OfType<TextBlock>().FirstOrDefault(block=>block.Text==row.Text);
            if(original is not {ActualHeight:>0,Visibility:Visibility.Visible})continue;
            var top=original.TransformToVisual(viewport).TransformPoint(new(0,0)).Y;
            if(top>=-1&&top+original.ActualHeight<=viewport.ViewportHeight+1)visible++;
        }
        return visible;
    }

    private ContentDialog? InspectionPopup()=>
        _root.XamlRoot is {} root?VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
            .SelectMany(popup=>InspectionTree(popup.Child)).OfType<ContentDialog>().LastOrDefault():null;

    private static IEnumerable<DependencyObject> InspectionTree(DependencyObject? parent)
    {
        if(parent==null)yield break;
        yield return parent;
        for(var index=0;index<VisualTreeHelper.GetChildrenCount(parent);index++)
            foreach(var element in InspectionTree(VisualTreeHelper.GetChild(parent,index)))yield return element;
    }

    private static string InspectionButtonLabel(Button button)
    {
        var accessible=AutomationProperties.GetName(button);
        if(!string.IsNullOrWhiteSpace(accessible))return accessible;
        return button.Content as string??(button.Content as TextBlock)?.Text??"";
    }

    private static Button? FindInspectionButton(DependencyObject? root,string label)=>
        InspectionTree(root).OfType<Button>().FirstOrDefault(button=>
            button.Visibility==Visibility.Visible&&InspectionButtonLabel(button)==label);

    private bool InspectionFocusIsInside(FrameworkElement? scope)
    {
        if(scope==null||_root.XamlRoot is not {} root)return false;
        for(var element=FocusManager.GetFocusedElement(root) as DependencyObject;element!=null;
            element=VisualTreeHelper.GetParent(element))
            if(ReferenceEquals(element,scope))return true;
        return false;
    }

    private static void InvokeInspectionButton(Button button)
    {
        var peer=FrameworkElementAutomationPeer.CreatePeerForElement(button);
        if(peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)invoke.Invoke();
        else throw new InvalidOperationException("Expected an invokable WinUI button.");
    }

    private static async Task<bool> WaitForInspection(Func<bool> ready)
    {
        var deadline=Environment.TickCount64+4000;
        while(!ready()&&Environment.TickCount64<deadline)await Task.Delay(35);
        return ready();
    }
}
