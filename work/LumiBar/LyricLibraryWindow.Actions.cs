using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace LumiBar;

internal sealed partial class LyricLibraryWindow
{
    private bool _dialogOpen;
    private TextBlock? _batchLabel;
    private Button? _finishBatch,_cancelBatch;

    private ContentDialog Dialog(string title,object content,string? primary=null,string close="取消")=>new()
    {
        XamlRoot=_root.XamlRoot,Title=title,Content=content,PrimaryButtonText=primary??"",
        CloseButtonText=close,DefaultButton=ContentDialogButton.Close
    };

    private bool OperationInProgress=>_busy||_dialogOpen;

    private void SetBusy(bool busy)
    {
        _busy=busy;
        SetInteractionEnabled();
        if(!busy)
        {
            if(_feedbackKind==FeedbackKind.Progress)DismissFeedback();
            FlushPendingRefresh();
        }
    }

    private async Task<ContentDialogResult> ShowDialog(ContentDialog dialog,Action<XamlRoot>? prepare=null)
    {
        if(_dialogOpen||!IsOpen)return ContentDialogResult.None;
        _dialogOpen=true;
        SetInteractionEnabled();
        try
        {
            // A direct open from the music flyout can locate a cached entry
            // before the library's first native layout has attached its root.
            if(!_root.IsLoaded)
            {
                var loaded=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                RoutedEventHandler onLoaded=(_,_)=>loaded.TrySetResult();
                _root.Loaded+=onLoaded;
                try
                {
                    if(!_root.IsLoaded)await loaded.Task.WaitAsync(TimeSpan.FromSeconds(3));
                }
                catch(TimeoutException){return ContentDialogResult.None;}
                finally{_root.Loaded-=onLoaded;}
            }
            if(_root.XamlRoot is not {} root||!IsOpen)return ContentDialogResult.None;
            dialog.XamlRoot=root;
            dialog.RequestedTheme=_root.RequestedTheme;
            prepare?.Invoke(root);
            ApplyLibraryFont(dialog);
            SizeChangedEventHandler resize=(_,_)=>prepare?.Invoke(root);
            if(prepare!=null)_root.SizeChanged+=resize;
            try{return await dialog.ShowAsync();}
            finally{if(prepare!=null)_root.SizeChanged-=resize;}
        }
        finally
        {
            _dialogOpen=false;
            SetInteractionEnabled();
            FlushPendingRefresh();
        }
    }

    private async Task<bool> ConfirmDiscard()
    {
        if(OperationInProgress)
        {
            if(_feedbackKind!=FeedbackKind.Progress)ShowFeedback("请先完成当前歌词操作。");
            return false;
        }
        if(!IsDirty)return true;
        try
        {
            var dialog=Dialog("放弃未保存的歌词？",Ui.Text("当前草稿还没有保存。",13),"放弃草稿","继续编辑");
            return await ShowDialog(dialog)==ContentDialogResult.Primary;
        }
        catch(Exception ex){Fail("无法打开草稿确认，草稿已保留",ex);return false;}
    }

    private async Task CandidateDialog(LyricLibraryEntry track,bool temporary=false,bool reloadPlayback=true)
    {
        if(OperationInProgress||_editor!=null)return;
        SetBusy(true);
        var import=false;
        var restoreRequested=false;
        var openedSession=Owner.Track?.SessionStart;
        var openedOffset=Owner.OffsetRevision(track.Key);
        try
        {
            var allowWordTiming=Owner.Prefs.AutoWordLyrics;
            var originalSearch=false;
            var root=new Grid{RowSpacing=6};
            for(var row=0;row<3;row++)root.RowDefinitions.Add(new(){Height=GridLength.Auto});
            root.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
            var title=new TextBox{Header="歌名",Text=track.Title,MinWidth=0};
            var artist=new TextBox{Header="歌手",Text=track.Artist,MinWidth=0};
            var fields=new Grid{ColumnSpacing=8};
            fields.ColumnDefinitions.Add(new(){Width=new GridLength(3,GridUnitType.Star)});
            fields.ColumnDefinitions.Add(new(){Width=new GridLength(2,GridUnitType.Star)});
            fields.Children.Add(title);Grid.SetColumn(artist,1);fields.Children.Add(artist);
            var reload=new Button{Content="本地版本"};
            var online=new Button{Content="刷新来源"};
            var canRestore=!temporary&&!track.Deleted&&track.IsAdjusted(0);
            var autoMatch=new Button{Content=canRestore?"恢复自动匹配":"自动匹配"};
            var automaticHelp=new Border{Background=new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0,0,0,0)),
                Child=autoMatch};
            ConfigureButton(reload,"查看已缓存或导入的歌词");
            ConfigureButton(online,"重新查找在线歌词");
            ConfigureButton(autoMatch);
            var searchButtons=new Grid{ColumnSpacing=6};
            foreach(var button in new[]{online,autoMatch,reload})
            {
                button.HorizontalAlignment=HorizontalAlignment.Stretch;
                button.Padding=new Thickness(6,5,6,5);
                button.MinWidth=0;
                FrameworkElement action=ReferenceEquals(button,autoMatch)?automaticHelp:button;
                Grid.SetColumn(action,searchButtons.ColumnDefinitions.Count);
                searchButtons.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
                searchButtons.Children.Add(action);
            }
            var status=Ui.Text("",12,.88);
            status.MaxLines=2;status.TextTrimming=TextTrimming.CharacterEllipsis;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(status,Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
            // Put the indicator in the six-DIP row gap. Finishing a refresh
            // must not move the score or change the height of the preview.
            var loading=new ProgressBar{Visibility=Visibility.Collapsed,IsTabStop=false,
                Height=3,VerticalAlignment=VerticalAlignment.Bottom,
                RenderTransform=new Microsoft.UI.Xaml.Media.TranslateTransform{Y=4.5}};
            var progress=new Grid();progress.Children.Add(status);progress.Children.Add(loading);
            var list=new ListView{SelectionMode=ListViewSelectionMode.Single,ItemTemplate=CandidateTemplate()};
            StyleLibraryList(list);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(list,"歌词候选版本");
            var explanation=Ui.Text("",12,.9);
            explanation.Margin=new Thickness(6,3,6,5);
            explanation.Tag="lyric-candidate-score";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(explanation,"LyricCandidateScore");
            var preview=new ListView{SelectionMode=ListViewSelectionMode.None,ItemTemplate=LineTemplate()};
            StyleLibraryList(preview);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(preview,"完整歌词预览");
            var results=new Grid{RowSpacing=6};
            var guidance=Ui.Stack(8);
            guidance.VerticalAlignment=VerticalAlignment.Center;
            guidance.HorizontalAlignment=HorizontalAlignment.Center;
            guidance.Visibility=Visibility.Collapsed;
            guidance.Tag="candidate-empty-guidance";
            var guidanceText=Ui.Text("按 Enter 搜索当前条件",13,.86);
            guidanceText.TextAlignment=TextAlignment.Center;
            var guidanceIcon=EmptyGlyph("\uE721");
            var pending=Ui.Stack(15);
            pending.Tag="candidate-loading";pending.Visibility=Visibility.Collapsed;
            pending.Margin=new Thickness(12,8,12,6);
            pending.VerticalAlignment=VerticalAlignment.Top;
            pending.IsHitTestVisible=false;
            pending.Children.Add(Ui.PlaceholderRow(124,148,true));
            var secondRow=Ui.PlaceholderRow(146,104,true);
            pending.Children.Add(secondRow);
            var example=Ui.PlaceholderLines(146,120,176);
            example.Margin=new Thickness(15,23,0,0);
            pending.Children.Add(example);
            guidance.Children.Add(guidanceIcon);
            guidance.Children.Add(guidanceText);
            results.RowDefinitions.Add(new(){Height=GridLength.Auto});
            results.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
            var previewBody=new Grid();
            previewBody.RowDefinitions.Add(new(){Height=GridLength.Auto});
            previewBody.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
            var scoreBar=new Grid{ColumnSpacing=6};
            scoreBar.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            scoreBar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            explanation.TextWrapping=TextWrapping.Wrap;explanation.MaxLines=2;
            explanation.TextTrimming=TextTrimming.CharacterEllipsis;
            var flag=new Button{MinWidth=0,Padding=new Thickness(9,4,9,4),FontSize=12,Visibility=Visibility.Collapsed};
            ConfigureButton(flag);
            Grid.SetColumn(flag,1);scoreBar.Children.Add(explanation);scoreBar.Children.Add(flag);
            previewBody.Children.Add(scoreBar);
            Grid.SetRow(preview,1);
            previewBody.Children.Add(preview);
            var previewSurface=Ui.SoftPanel(previewBody,5);
            Grid.SetRow(previewSurface,1);
            results.Children.Add(list);results.Children.Add(previewSurface);
            results.Visibility=Visibility.Collapsed;
            root.Children.Add(fields);
            Grid.SetRow(searchButtons,1);root.Children.Add(searchButtons);
            Grid.SetRow(progress,2);root.Children.Add(progress);
            Grid.SetRow(results,3);root.Children.Add(results);
            Grid.SetRow(guidance,3);root.Children.Add(guidance);
            Grid.SetRow(pending,3);root.Children.Add(pending);
            var dialog=Dialog("选择歌词来源",root,"选用并锁定");
            dialog.DefaultButton=ContentDialogButton.None;
            dialog.Resources["ContentDialogMaxWidth"]=564d;
            dialog.Resources["ContentDialogPadding"]=new Thickness(20,12,20,12);
            dialog.Resources["ContentDialogTitleMargin"]=new Thickness(0,0,0,8);
            dialog.Resources["ContentDialogTopOverlay"]=Ui.Brush(Microsoft.UI.Colors.Transparent);
            dialog.Resources["ContentDialogSeparatorThickness"]=new Thickness(0);
            if(!AccessibilityMode.HighContrast)
            {
                dialog.Resources["ButtonBackgroundPointerOver"]=Ui.AccentBrush(42);
                dialog.Resources["ButtonBackgroundPressed"]=Ui.AccentBrush(64);
            }
            dialog.SecondaryButtonText="导入文件";
            var scoreGuide=allowWordTiming
                ?"综合评分满分 100。歌曲匹配 60 分，逐行同步 20 分，逐字覆盖 19 分，译文覆盖 1 分。\n时间轴过短或整句只有一个时间点时会扣分。同分时按未取整的分数排序。"
                :"已关闭自动补逐字歌词。歌曲、逐行和译文按 60∶20∶1 折算成百分制，同分时按未取整的分数排序。";
            ToolTipService.SetToolTip(status,scoreGuide);
            dialog.IsPrimaryButtonEnabled=false;
            LyricCandidate[] candidates=[];
            var scoreReference=track;
            LyricCandidate? autoChosen=null;
            CancellationTokenSource? activeSearch=null;
            var resultsCurrent=false;
            var bindingResults=false;
            var resultHeight=480d;
            var savingFlag=false;
            dialog.Closing+=(_,args)=>
            {
                if(savingFlag){args.Cancel=true;return;}
                // A late result during the dismissal animation cannot override Cancel or Import.
                Cancel();
            };
            void UpdateCandidateHeight()
            {
                var showingResults=results.Visibility==Visibility.Visible;
                root.Height=resultHeight;
                guidance.Visibility=showingResults?Visibility.Collapsed:Visibility.Visible;
                var waiting=!showingResults&&activeSearch!=null;
                pending.Visibility=waiting&&!AccessibilityMode.HighContrast?Visibility.Visible:Visibility.Collapsed;
                secondRow.Visibility=resultHeight>=290?Visibility.Visible:Visibility.Collapsed;
                example.Visibility=resultHeight>=370?Visibility.Visible:Visibility.Collapsed;
                if(pending.Visibility==Visibility.Visible)guidance.Visibility=Visibility.Collapsed;
                guidanceIcon.Visibility=waiting?Visibility.Collapsed:Visibility.Visible;
            }
            void Cancel()
            {
                var active=activeSearch;
                activeSearch=null;
                active?.Cancel();
            }
            bool CanAutoApply()=>!temporary&&!track.Deleted&&!track.Instrumental&&
                !track.IsAdjusted(TrackLyricTiming.Get(Owner.Prefs.LyricsOffsets,track.Key));
            void SetSearchIdle()
            {
                loading.IsIndeterminate=false;loading.Visibility=Visibility.Collapsed;
                UpdateCandidateHeight();
                reload.IsEnabled=online.IsEnabled=true;
                autoMatch.IsEnabled=canRestore||CanAutoApply();
                var help=canRestore?"保留当前歌词，解除锁定和手动选择。":
                    temporary?"先保存这首歌，再自动匹配。":
                    autoMatch.IsEnabled?"按原曲信息自动匹配。有现用歌词时，只选评分更高、时间轴一致的版本。":
                    TrackLyricTiming.Get(Owner.Prefs.LyricsOffsets,track.Key)!=0?"先将歌词偏移归零，或手动选版本。":
                    track.Instrumental?"先取消纯音乐标记，或手动选版本。":"先恢复已删除的歌曲。";
                ToolTipService.SetToolTip(autoMatch,help);
                ToolTipService.SetToolTip(automaticHelp,help);
            }
            void BindResults(LyricLibraryEntry reference,LyricCandidate[] found)
            {
                var recommended=originalSearch&&CanAutoApply()
                    ?LyricMatchScore.SelectBest(track,found.Where(item=>item.OriginalLines!=null).ToArray(),allowWordTiming)
                    :null;
                list.ItemsSource=found.Select(candidate=>
                {
                    var rating=LyricMatchScore.DisplayRating(track,reference,candidate,allowWordTiming);
                    var synced=candidate.Lines.Any(line=>double.IsFinite(line.Seconds));
                    var timing=LyricMatchScore.HasWordCoverage(candidate.Lines)?"逐字":synced?"逐行":"纯文本";
                    var translated=candidate.Lines.Any(LyricMatchScore.ValidTranslation);
                    var current=LyricLocalVersions.IsCurrent(track,candidate);
                    var label=track.Excludes(candidate)?"已标错":current?"现用版":ReferenceEquals(candidate,recommended)?"推荐":rating?.Notice!=null?"待核对":"综合分";
                    return new CandidateRow(track.Excludes(candidate)?"—":rating?.Points.ToString()??"—",label,candidate.Title,
                        string.Join(" · ",new[]{candidate.Source,candidate.Artist}.Where(value=>!string.IsNullOrWhiteSpace(value))),timing,translated);
                }).ToArray();
            }
            static bool SamePreview(LyricLine[] first,LyricLine[] next)
            {
                // Freshly decoded word timing arrays need not be reference-equal.
                // Only the data shown by the preview can change its scroll position.
                static (double,string,string?,string?) Row(LyricLine line)=>
                    (line.Seconds,line.Text,line.Translation,line.TranslationSource);
                return ReferenceEquals(first,next)||first.Length==next.Length&&first.Select(Row).SequenceEqual(next.Select(Row));
            }
            async Task Search(bool remote,bool autoApply=false)
            {
                if(savingFlag||activeSearch!=null)return;
                // QueryChanged clears both result panes. Only retain matching, visible
                // choices when the same query fails, never an invisible selection.
                var retain=resultsCurrent&&results.Visibility==Visibility.Visible&&candidates.Length>0;
                var restoreChoices=autoApply&&retain;
                flag.IsEnabled=false;
                Cancel();
                using var request=new CancellationTokenSource();
                activeSearch=request;
                var terms=new LyricSearchTerms(title.Text.Trim(),artist.Text.Trim());
                LyricSourceBatch? report=null;
                ToolTipService.SetToolTip(status,scoreGuide);
                resultsCurrent=false;
                dialog.IsPrimaryButtonEnabled=false;
                loading.IsIndeterminate=Ui.MotionEnabled;
                loading.Visibility=loading.IsIndeterminate?Visibility.Visible:Visibility.Collapsed;
                UpdateCandidateHeight();
                if(pending.Visibility==Visibility.Visible)Ui.PulsePreview(pending);
                var restoreFocus=canRestore?Ui.SuspendButtons(online,reload):Ui.SuspendButtons(online,reload,autoMatch);
                status.Text=autoApply?"正在按原曲信息自动匹配…":remote?"正在查询在线歌词…":"正在读取本地版本…";
                guidanceText.Text=AccessibilityMode.HighContrast?"找到版本后可在这里预览歌词。":"";
                try
                {
                    if(autoApply)
                    {
                        if(!CanAutoApply())
                        {
                            status.Text="这首歌已有受保护的歌词或同步设置，可以手动选择版本。";
                            return;
                        }
                        var (best,message)=await LyricsService.MatchOnline(track,Owner.Prefs.AutoWordLyrics,request.Token,keepExisting:true);
                        if(activeSearch!=request||request.IsCancellationRequested)return;
                        if(best==null){status.Text=message;guidanceText.Text="可刷新来源后手动选择版本。";return;}
                        autoChosen=best;
                        dialog.Hide();
                        return;
                    }
                    var reference=terms.Reference(track);
                    var search=App.FrontendBackend?_candidateSearchInspection:null;
                    var (found,partial)=await Task.Run(()=>search!=null
                        ?search(track,terms,remote,request.Token)
                        :Service.SearchCandidates(track,terms,remote,request.Token,exactRecording:remote,allowWordTiming:allowWordTiming,report:batch=>report=batch),request.Token);
                    if(activeSearch!=request||request.IsCancellationRequested)return;
                    // A failed online search can still contain the current song and local
                    // copies. Do not replace a useful online list with that fallback.
                    if(partial&&retain&&(found.Length==0||remote&&
                        !found.Any(item=>item.OriginalLines!=null)&&candidates.Any(item=>item.OriginalLines!=null)))
                    {
                        status.Text="部分来源暂不可用，保留上次结果。可点「刷新来源」重试。";
                        restoreChoices=true;
                        return;
                    }
                    // Read the selection after the await. The user can keep browsing while we refresh.
                    var previous=retain&&list.SelectedIndex>=0&&list.SelectedIndex<candidates.Length?candidates[list.SelectedIndex]:null;
                    var selection=-1;
                    if(previous!=null)
                    {
                        var key=LyricDecisions.Key(previous);
                        var wasCurrent=LyricLocalVersions.IsCurrent(track,previous);
                        selection=Array.FindIndex(found,item=>LyricLocalVersions.IsCurrent(track,item)==wasCurrent&&LyricDecisions.Key(item)==key);
                    }
                    originalSearch=remote&&terms.IsOriginalQuery(track);
                    scoreReference=reference;
                    candidates=found;
                    resultsCurrent=true;
                    var failed=report?.FailedNames??[];
                    var summary=found.Length==0?(remote?"没找到版本":"本地没有可用版本"):
                        remote?$"找到 {found.Length} 个版本":$"找到 {found.Length} 个本地版本";
                    if(!terms.IsOriginalQuery(track))summary+=" · 按搜索词评分，自动匹配仍用原曲信息";
                    if(partial)summary+=failed.Length switch
                    {
                        0=>" · 部分来源暂不可用",
                        1=>$" · {failed[0]}暂不可用",
                        _=>$" · {failed[0]}等 {failed.Length} 个来源暂不可用"
                    };
                    else if(found.Length==0)summary+=remote?"，请修改歌名或歌手再搜。":"，可刷新来源。";
                    status.Text=summary;
                    if(report!=null)
                    {
                        var sources=report.Items.GroupBy(item=>item.Source).Select(group=>$"{group.Key} {group.Count()}");
                        var details=report.Items.Length>0?"在线候选（排序前）\n"+string.Join(" · ",sources):"在线来源没有返回候选";
                        if(failed.Length>0)details+="\n暂不可用 · "+string.Join("、",failed);
                        ToolTipService.SetToolTip(status,details+"\n"+scoreGuide);
                    }
                    bindingResults=true;
                    try
                    {
                        BindResults(reference,found);
                        results.Visibility=found.Length>0?Visibility.Visible:Visibility.Collapsed;
                        if(found.Length>0)list.SelectedIndex=Math.Max(0,selection);
                    }
                    finally{bindingResults=false;}
                    guidanceText.Text=partial?"点「刷新来源」重试，或导入本地歌词。":
                        !terms.IsOriginalQuery(track)?"评分按搜索内容计算，自动匹配仍用原曲信息。":
                        remote?"可以修改歌名或歌手，再重新搜索。":"这里只列出本地版本。点「刷新来源」查找在线歌词。";
                    UpdateCandidateHeight();
                    if(found.Length>0)
                    {
                        if(selection>0)list.ScrollIntoView(list.Items[selection]);
                        UpdatePreview(refreshRows:selection<0||previous==null||!SamePreview(previous.Lines,found[selection].Lines));
                        Ui.RevealContent(results,!retain);
                    }
                    else {explanation.Text="选择一个版本查看匹配依据。";preview.ItemsSource=null;}
                }
                catch(OperationCanceledException) when(request.IsCancellationRequested){}
                catch(Exception ex)
                {
                    if(activeSearch==request)
                    {
                        var reason=remote?"在线歌词暂时无法查询":"读取本地版本失败";
                        if(retain&&results.Visibility==Visibility.Visible)
                        {
                            status.Text=reason+"，保留上次结果。";
                            restoreChoices=true;
                        }
                        else
                        {
                            status.Text=reason+"，可以重试。";
                            guidanceText.Text=remote?"点「刷新来源」重试，或导入本地歌词。":"点「本地版本」重试，或改用在线来源。";
                            results.Visibility=Visibility.Collapsed;
                        }
                    }
                    App.Log("lyric library candidates",ex);
                }
                finally
                {
                    if(activeSearch==request)
                    {
                        activeSearch=null;
                        SetSearchIdle();
                        if(restoreChoices&&autoChosen==null&&results.Visibility==Visibility.Visible)
                        {resultsCurrent=true;UpdatePreview(refreshRows:false);}
                        if(autoChosen==null&&!restoreRequested)restoreFocus();
                    }
                }
            }
            void QueryChanged()
            {
                Cancel();
                SetSearchIdle();
                resultsCurrent=false;
                dialog.IsPrimaryButtonEnabled=false;
                candidates=[];
                list.ItemsSource=null;
                preview.ItemsSource=null;
                results.Visibility=Visibility.Collapsed;
                UpdateCandidateHeight();
                guidanceText.Text="按 Enter 或点「刷新来源」查看新结果。";
                status.Text="搜索条件已更新。";
                ToolTipService.SetToolTip(status,scoreGuide);
            }
            title.TextChanged+=(_,_)=>QueryChanged();
            artist.TextChanged+=(_,_)=>QueryChanged();
            AttachTextShortcut(title,Windows.System.VirtualKey.Enter,"刷新来源",()=>Search(true));
            AttachTextShortcut(artist,Windows.System.VirtualKey.Enter,"刷新来源",()=>Search(true));
            reload.Click+=async(_,_)=>await Search(false);
            online.Click+=async(_,_)=>await Search(true);
            autoMatch.Click+=async(_,_)=>
            {
                if(savingFlag||restoreRequested)return;
                if(!canRestore){await Search(true,autoApply:true);return;}
                restoreRequested=true;
                Cancel();
                dialog.Hide();
            };
            void UpdatePreview(bool refreshRows=true)
            {
                if(bindingResults)return;
                var index=list.SelectedIndex;
                var selected=results.Visibility==Visibility.Visible&&index>=0&&index<candidates.Length;
                flag.Visibility=selected&&!temporary?Visibility.Visible:Visibility.Collapsed;
                flag.IsEnabled=selected&&resultsCurrent&&!savingFlag;
                dialog.IsPrimaryButtonEnabled=selected&&resultsCurrent&&!savingFlag&&!track.Excludes(candidates[index])&&!LyricLocalVersions.IsCurrent(track,candidates[index]);
                if(!selected)
                {
                    explanation.Text="选择一个版本查看匹配依据。";preview.ItemsSource=null;
                    return;
                }
                var candidate=candidates[index];
                var score=LyricLocalVersions.IsCurrent(track,candidate)?null:LyricMatchScore.Compare(scoreReference,candidate);
                var excluded=track.Excludes(candidate);
                flag.Content=excluded?"撤销标错":"标错";
                ToolTipService.SetToolTip(flag,excluded?"允许自动匹配这个版本":"仅这首歌跳过此版本，保留现用歌词");
                var current=LyricLocalVersions.IsCurrent(track,candidate);
                var rating=LyricMatchScore.DisplayRating(track,scoreReference,candidate,allowWordTiming);
                var label=current?"现用版 · 置顶":"候选版本";
                var summary=excluded?"已标错 · 自动匹配会跳过":
                    rating is {} value?$"综合评分 {value.Points}/100 · {label}"+(value.Notice==null?"":" · "+value.Notice):
                    "现用版 · 采用时的歌曲匹配度未记录";
                explanation.Text=summary+"\n"+(excluded?"撤销标错后恢复评分":rating?.Breakdown??"排序依据 · 手动或本地版本保留原记录");
                var evidence=current?track.Adoption?.Reason:score!.Reason;
                ToolTipService.SetToolTip(explanation,scoreGuide+"\n"+(evidence??"未记录歌曲匹配依据")+
                    (track.Adoption is {} receipt?$"\n现用版采用时的歌曲匹配度 · {receipt.Source} · {receipt.Percent}/100 · {receipt.At.ToLocalTime():yyyy-MM-dd}":""));
                if(!refreshRows)return;
                var rows=candidate.Lines.Select(line=>new LineRow(Clock(line.Seconds),line.Text,line.Translation,line.TranslationSource)).ToArray();
                preview.ItemsSource=rows;
                if(rows.Length>0)preview.ScrollIntoView(rows[0],ScrollIntoViewAlignment.Leading);
            }
            flag.Click+=async(_,_)=>
            {
                var index=list.SelectedIndex;
                if(savingFlag||temporary||!resultsCurrent||index<0||index>=candidates.Length)return;
                var candidate=candidates[index];
                var exclude=!track.Excludes(candidate);
                var restoreFlagFocus=flag.FocusState==FocusState.Keyboard;
                savingFlag=true;root.IsHitTestVisible=false;
                title.IsEnabled=artist.IsEnabled=reload.IsEnabled=online.IsEnabled=autoMatch.IsEnabled=false;
                list.IsEnabled=flag.IsEnabled=dialog.IsPrimaryButtonEnabled=dialog.IsSecondaryButtonEnabled=false;
                try
                {
                    track=await Task.Run(()=>Service.Library.Replace(track,track.SetExcluded(LyricDecisions.Key(candidate),exclude)));
                    _pendingRefresh=true;
                    scoreReference=scoreReference with{ExcludedLyrics=track.ExcludedLyrics};
                    // Rebuild previews from original source lines, never from a now excluded donor.
                    var raw=candidates.Where(c=>c.OriginalLines!=null).Select(c=>c with{Lines=c.OriginalLines!}).ToArray();
                    candidates=candidates.Select(c=>c.OriginalLines==null?c:c with{
                        Lines=LyricTranslation.Fill(scoreReference,c with{Lines=c.OriginalLines},raw)}).ToArray();
                    var selected=candidates[index];
                    candidates=LyricLocalVersions.Rank(track,scoreReference,candidates,true,allowWordTiming);
                    BindResults(scoreReference,candidates);
                    list.SelectedIndex=Array.FindIndex(candidates,c=>LyricDecisions.Key(c)==LyricDecisions.Key(selected));
                    if(list.SelectedItem is {} active)list.ScrollIntoView(active,ScrollIntoViewAlignment.Leading);
                    status.Text=exclude?"已标错，自动匹配会跳过此版本。现用歌词保留。":"已撤销标错，自动匹配可选此版本。";
                }
                catch(LyricLibraryConflictException)
                {
                    _pendingRefresh=true;resultsCurrent=false;
                    status.Text="歌曲信息有更新，请重新打开选词。";
                }
                catch(Exception ex){App.Log("lyric decision",ex);status.Text="未能保存，请重试。";}
                finally
                {
                    savingFlag=false;root.IsHitTestVisible=true;
                    title.IsEnabled=artist.IsEnabled=list.IsEnabled=dialog.IsSecondaryButtonEnabled=true;
                    SetSearchIdle();UpdatePreview();
                    if(restoreFlagFocus&&flag.IsEnabled&&flag.Visibility==Visibility.Visible)flag.Focus(FocusState.Keyboard);
                }
            };
            list.SelectionChanged+=(_,_)=>UpdatePreview();
            SetSearchIdle();
            dialog.Opened+=async(_,_)=>await Search(true);
            dialog.Closed+=(_,_)=>Cancel();
            var dialogResult=await ShowDialog(dialog,xamlRoot=>
            {
                var width=xamlRoot.Size.Width;
                root.Width=width>0?Math.Clamp(width-70,230,512):512;
                var height=xamlRoot.Size.Height;
                // Each source uses about 55 DIP. Leave room for the pinned score and
                // bilingual preview in short windows; a single source still sizes to content.
                resultHeight=height>0?Math.Clamp(height-146,240,480):480;
                list.MaxHeight=Math.Clamp(resultHeight-264,55,168);
                UpdateCandidateHeight();
            });
            import=dialogResult==ContentDialogResult.Secondary;
            if(autoChosen is {} matched)
            {
                if(!CanAutoApply()||openedOffset!=Owner.OffsetRevision(track.Key)){ShowFeedback("同步偏移已改变，保留现用歌词。");return;}
                await Commit(track,track with{Lines=matched.Lines,Adoption=LyricAdoption.Capture(track,matched),Source=LyricsService.LyricStatus(matched),
                    AutomaticMatchRevision=LyricMatchScore.AutomaticMatchRevision},$"已自动匹配：{matched.Source}",reloadPlayback);
                return;
            }
            if(!restoreRequested&&dialogResult==ContentDialogResult.Primary)
            {
                var index=list.SelectedIndex;
                if(index<0||index>=candidates.Length)return;
                var chosen=candidates[index];
                if(track.Excludes(chosen)||LyricLocalVersions.IsCurrent(track,chosen))return;
                var expected=await ResolveExplicitTrack(track,temporary,openedSession);
                await CommitExplicitChoice(expected,expected with{Lines=chosen.Lines,Adoption=LyricAdoption.Capture(scoreReference,chosen),Source=LyricsService.LyricStatus(chosen),
                    ManualSource=true,Locked=true,Instrumental=false,AutomaticMatchingRestored=false},"已选用并锁定歌词",reloadPlayback);
            }
        }
        catch(LyricLibraryConflictException){RefreshAfterConflict("切换歌词");}
        catch(Exception ex){Fail("切换歌词失败",ex);}
        finally{SetBusy(false);}
        if(restoreRequested)await RestoreAutomatic(track);
        else if(import)await Import(track,temporary,reloadPlayback,openedSession);
    }

    private Task<LyricLibraryEntry> ResolveExplicitTrack(LyricLibraryEntry track,bool temporary,DateTimeOffset? openedSession)
    {
        if(temporary&&track.Duration<=0&&(Owner.Track==null||Owner.Track.SessionStart!=openedSession))
            throw new InvalidOperationException("歌曲已切换，请重新选择歌词。");
        if(!temporary)return Task.FromResult(track);
        return Task.Run(()=>
        {
            if(Service.Library.Find(track.Key) is {} saved)
            {
                if(!ReferenceEquals(track,saved))throw new LyricLibraryConflictException();
                return saved;
            }
            var entry=Service.Library.Observe(track.Key,track.Title,track.Artist,track.Album,track.Player,track.Duration,
                track.ConfirmedBrowserMusic);
            if(entry.Deleted||entry.HasLyrics||entry.ExplicitlyManaged)throw new LyricLibraryConflictException();
            return entry;
        });
    }

    private Task Import(LyricLibraryEntry track)=>Import(track,temporary:false);

    private async Task Import(LyricLibraryEntry track,bool temporary,bool reloadPlayback=true,DateTimeOffset? openedSession=null)
    {
        openedSession??=Owner.Track?.SessionStart;
        if(OperationInProgress||_editor!=null)return;
        SetBusy(true);
        try
        {
            var picker=new FileOpenPicker();
            picker.FileTypeFilter.Add(".lrc");picker.FileTypeFilter.Add(".ttml");picker.FileTypeFilter.Add(".txt");
            WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file=await picker.PickSingleFileAsync();if(file==null)return;
            if((await file.GetBasicPropertiesAsync()).Size>1024*1024)throw new InvalidDataException("文件超过 1 MB。");
            var content=await FileIO.ReadTextAsync(file);
            var ttml=file.FileType.Equals(".ttml",StringComparison.OrdinalIgnoreCase);
            var plain=file.FileType.Equals(".txt",StringComparison.OrdinalIgnoreCase);
            var lines=plain?LyricDocument.ParsePlain(content):LyricDocument.Parse(content,ttml);
            var expected=await ResolveExplicitTrack(track,temporary,openedSession);
            await CommitExplicitChoice(expected,expected with{Lines=lines.ToArray(),Adoption=null,Source=ttml?"本地 TTML 歌词":plain?"本地文本歌词":"本地 LRC 歌词",
                ManualSource=true,Instrumental=false,Locked=true,AutomaticMatchingRestored=false},"歌词已导入",reloadPlayback);
        }
        catch(LyricLibraryConflictException){RefreshAfterConflict("导入歌词");}
        catch(Exception ex){Fail("导入歌词失败",ex);}
        finally{SetBusy(false);}
    }

    private Task Copy(LyricLibraryEntry expected)
    {
        try
        {
            var data=new DataPackage();data.SetText(string.Join(Environment.NewLine,expected.Lines!.Select(line=>
                string.IsNullOrWhiteSpace(line.Translation)?line.Text:line.Text+Environment.NewLine+line.Translation)));
            Clipboard.SetContent(data);ShowFeedback("歌词已复制");
        }
        catch(Exception ex){Fail("复制失败",ex);}
        return Task.CompletedTask;
    }

    private async Task Export(LyricLibraryEntry expected)
    {
        if(OperationInProgress||_editor!=null)return;
        SetBusy(true);
        try
        {
            var picker=new FileSavePicker{SuggestedFileName=SafeFileName(expected.Title)};
            if(expected.Lines!.Any(line=>double.IsFinite(line.Seconds)))
            {
                picker.FileTypeChoices.Add("逐行同步歌词",new[]{".lrc"});
                picker.FileTypeChoices.Add(expected.HasWords||expected.HasTranslation?"逐字歌词与译文 TTML":"同步歌词 TTML",new[]{".ttml"});
            }
            else picker.FileTypeChoices.Add("歌词文本",new[]{".txt"});
            WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file=await picker.PickSaveFileAsync();if(file==null)return;
            var text=LyricDocument.Export(expected.Lines!,file.FileType.Equals(".ttml",StringComparison.OrdinalIgnoreCase));
            await FileIO.WriteTextAsync(file,text);ShowFeedback("歌词已导出");
        }
        catch(Exception ex){Fail("导出歌词失败",ex);}
        finally{SetBusy(false);}
    }

    private static string SafeFileName(string title)
    {
        var invalid=Path.GetInvalidFileNameChars();
        var name=new string(title.Where(c=>!invalid.Contains(c)).Take(100).ToArray()).Trim(' ','.');
        return name.Length==0?"歌词":name;
    }

    private async Task Change(LyricLibraryEntry expected,LyricLibraryEntry replacement,string success,bool keepSelection=false)
    {
        if(OperationInProgress||_editor!=null)return;
        SetBusy(true);
        try{await Commit(expected,replacement,success,keepSelection:keepSelection);}
        catch(LyricLibraryConflictException){RefreshAfterConflict("修改歌词");}
        catch(Exception ex){Fail("修改歌词失败",ex);}
        finally{SetBusy(false);}
    }

    private Task ToggleInstrumental(LyricLibraryEntry entry,bool keepSelection=false)=>
        Change(entry,entry with{Instrumental=!entry.Instrumental},
            entry.Instrumental?$"《{entry.Title}》已取消纯音乐标记":$"《{entry.Title}》已标记为纯音乐",keepSelection);

    private async Task Commit(LyricLibraryEntry expected,LyricLibraryEntry replacement,string success,bool reloadPlayback=true,bool keepSelection=false)
    {
        LyricLibraryEntry entry;
        while(true)
        {
            try{entry=await Task.Run(()=>Service.Library.Replace(expected,replacement));break;}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {
                App.Log("lyric library save",ex);
                if(await ShowDialog(Dialog("未能保存",Ui.Text($"《{expected.Title}》的改动未保存，请检查存储空间和文件权限。",13),
                    "重试保存","取消"))!=ContentDialogResult.Primary)return;
            }
        }
        var selectedKey=entry.Key;
        if(entry.Duration==0&&entry.ExplicitlyManaged&&Owner.Track is {} playing&&
           entry.Key==MediaRules.TrackKey(playing.Source,playing.Title,playing.Artist,playing.Album,0)&&
           await Owner.ResumeManualChoice(playing))selectedKey=playing.Key;
        await AfterChange(selectedKey,success,reloadPlayback,keepSelection:keepSelection);
    }

    private async Task CommitExplicitChoice(LyricLibraryEntry expected,LyricLibraryEntry replacement,string success,bool reloadPlayback=true)
    {
        try{await Commit(expected,replacement,success,reloadPlayback);}
        catch(LyricLibraryConflictException)
        {
            var latest=await Task.Run(()=>Service.Library.Find(expected.Key));
            if(latest is not {Deleted:false})throw;
            if(await ShowDialog(Dialog("歌词已更新",Ui.Text("操作期间这首歌的歌词有更新。是否仍选用你刚才选择的版本？",13),"选用此版本","保留新版本"))!=ContentDialogResult.Primary)
            {RefreshAfterConflict("切换歌词");return;}
            // Only the explicitly chosen lyric fields change; preserve the latest recording metadata.
            if(replacement.Adoption is {} picked&&latest.ExcludedLyrics?.Contains(picked.Key)==true)
            {RefreshAfterConflict("此版本已标错，请先撤销标错");return;}
            await Commit(latest,latest with{Lines=replacement.Lines,Adoption=replacement.Adoption,Source=replacement.Source,ManualSource=true,Locked=true,
                Instrumental=false,AutomaticMatchingRestored=false},success,reloadPlayback);
        }
    }

    private async Task AfterChange(string? key,string feedback,bool reloadPlayback=true,bool keepSelection=false,
        FeedbackKind kind=FeedbackKind.Notice)
    {
        await RefreshEntries(keepSelection?null:key,force:true,keepSelection:keepSelection);
        if(reloadPlayback)ReloadLyricsIfCurrent(key);
        ShowFeedback(feedback,kind);
    }

    private void ReloadLyricsIfCurrent(string? key)
    {
        if(!Owner.Exiting&&Owner.Track is {} track&&(key==null||track.Key==key))_=Owner.LoadLyrics();
    }

    private async Task ClearForRescan(LyricLibraryEntry expected)
    {
        if(OperationInProgress||_editor!=null||expected.Deleted)return;
        LyricLibraryEntry? cleared=null;
        SetBusy(true);
        try
        {
            var explanation=Ui.Text("移除这首歌的歌词和缓存，保留曲目及同步偏移，随后打开版本搜索。",13);
            if(await ShowDialog(Dialog("清空歌词并重搜",explanation,"清空并搜索"))!=ContentDialogResult.Primary)return;
            cleared=await Task.Run(()=>Service.Clear(expected,forRescan:true));
            await RefreshEntries(expected.Key,force:true);
            ShowFeedback("歌词已清空。");
        }
        catch(LyricLibraryConflictException){RefreshAfterConflict("清空歌词");}
        catch(Exception ex){Fail("清空歌词失败",ex);}
        finally{SetBusy(false);}
        if(cleared==null||cleared.Deleted)return;
        await CandidateDialog(cleared,reloadPlayback:false);
        ReloadLyricsIfCurrent(cleared.Key);
    }

    private async Task RestoreDeleted(LyricLibraryEntry expected,bool chooseSource,bool keepSelection=false)
    {
        if(OperationInProgress||_editor!=null||!expected.Deleted)return;
        LyricLibraryEntry? restored=null;
        SetBusy(true);
        try
        {
            var explanation=Ui.Text("让这首歌回到歌词库。先前删除的歌词不会恢复，恢复后可重新选择版本。",13);
            if(await ShowDialog(Dialog("恢复歌词记录",explanation,"恢复记录"))!=ContentDialogResult.Primary)return;
            restored=await Task.Run(()=>Service.Library.Recover(expected));
            if(!keepSelection)ResetFilters(apply:false);
            await RefreshEntries(keepSelection?null:restored.Key,force:true,keepSelection:keepSelection);
            ShowFeedback($"已恢复《{restored.Title}》的歌词记录");
        }
        catch(LyricLibraryConflictException){RefreshAfterConflict("恢复歌词记录");}
        catch(Exception ex){Fail("恢复歌词记录失败",ex);}
        finally{SetBusy(false);}
        if(restored==null)return;
        if(chooseSource)await CandidateDialog(restored,reloadPlayback:false);
        ReloadLyricsIfCurrent(restored.Key);
    }

    private async Task RestoreAutomatic(LyricLibraryEntry expected)
    {
        if(OperationInProgress||_editor!=null||expected.Deleted)return;
        SetBusy(true);
        try
        {
            var hasOffset=TrackLyricTiming.Get(Owner.Prefs.LyricsOffsets,expected.Key)!=0;
            var message="解除歌词锁定和手动选择标记。当前歌词会保留，找到更高分的同一录音才会替换。";
            if(expected.Instrumental)message+="\n同时取消纯音乐标记。";
            if(hasOffset)message+="\n同步偏移仍保留，归零后可自动更新。";
            if(await ShowDialog(Dialog("恢复自动匹配",Ui.Text(message,13),"恢复自动匹配"))!=ContentDialogResult.Primary)return;
            var restored=await Task.Run(()=>Service.Library.RestoreAutomaticMatching(expected));
            await AfterChange(restored.Key,hasOffset?"歌词已解锁。同步偏移归零后可自动更新。":"已恢复自动匹配");
        }
        catch(LyricLibraryConflictException){RefreshAfterConflict("恢复自动匹配");}
        catch(Exception ex){Fail("恢复自动匹配失败",ex);}
        finally{SetBusy(false);}
    }

    private static string BatchNames(IReadOnlyList<LyricLibraryEntry> entries)
    {
        var names=string.Join("、",entries.Take(3).Select(entry=>entry.Title));
        return entries.Count>3?$"{names} 等 {entries.Count} 首":names;
    }

    private async Task Delete(IReadOnlyList<LyricLibraryEntry> entries,bool keepSelection=false)
    {
        if(OperationInProgress||_editor!=null)return;
        entries=entries.Where(entry=>!entry.Deleted).ToArray();
        if(entries.Count==0){ShowFeedback("没有可删除的歌词记录。");return;}
        SetBusy(true);
        using var cancellation=new CancellationTokenSource();
        try
        {
            var content=Ui.Text($"将《{BatchNames(entries)}》移入「已删除」，并清除 {Brand.Name} 保存的歌词、缓存和同步偏移。播放器里的歌曲会保留。",13);
            var confirmation=Dialog(entries.Count==1?"删除此曲信息？":"删除所选歌曲信息？",content,"删除");
            if(await ShowDialog(confirmation)!=ContentDialogResult.Primary)return;
            if(entries.Count>1){_batch=cancellation;ShowBatchStop(true);}
            var succeeded=new List<LyricLibraryEntry>();
            foreach(var entry in entries)
            {
                if(cancellation.IsCancellationRequested)break;
                if(entries.Count>1)ShowFeedback($"正在删除 {succeeded.Count+1}/{entries.Count} · {entry.Title}",FeedbackKind.Progress);
                try
                {
                    await Task.Run(()=>Service.Clear(entry));
                    succeeded.Add(entry);_checked.Remove(entry.Key);
                }
                catch(Exception ex){App.Log("lyric library delete",ex);}
            }
            foreach(var entry in succeeded)Owner.Prefs.LyricsOffsets.Remove(entry.Key);
            var saveFailed=succeeded.Count>0&&!Owner.PersistSettings();
            var failed=entries.Count-succeeded.Count;
            var feedback=succeeded.Count==0?$"删除《{BatchNames(entries)}》失败，请重试。":
                $"已删除《{BatchNames(succeeded)}》的歌词记录";
            if(saveFailed){feedback+=" · 同步偏移未保存，请在设置中重试";}
            if(failed>0&&succeeded.Count>0)feedback+=$" · {failed} 首需要重试";
            if(cancellation.IsCancellationRequested)feedback+=" · 已停止";
            await AfterChange(null,feedback,reloadPlayback:Owner.Track is {} track&&succeeded.Any(entry=>entry.Key==track.Key),
                keepSelection:keepSelection,kind:succeeded.Count==0?FeedbackKind.Error:failed>0||saveFailed?FeedbackKind.Warning:FeedbackKind.Notice);
        }
        catch(Exception ex){Fail("删除歌词记录失败",ex);}
        finally{_batch=null;ShowBatchStop(false);SetBusy(false);}
    }

    private void BuildBatchBar()
    {
        _batchBar.Children.Clear();
        _batchLabel=null;_finishBatch=null;_cancelBatch=null;
        if(!_multiple){_batchBar.Children.Add(ButtonFor("多选",()=>SetMultiple(true)));return;}
        var choices=new Button{Content="批量操作"};
        ConfigureButton(choices,"对已勾选歌曲应用批量操作");
        var menu=new MenuFlyout();
        void Add(string title,Func<Task> action)
        {
            var item=new MenuFlyoutItem{Text=title,FontFamily=Typography.Default};
            item.Click+=async(_,_)=>await RunAction(title,action);
            menu.Items.Add(item);
        }
        Add("全选筛选结果",()=>{foreach(var item in _shown)_checked.Add(item.Key);ApplyFilter();return Task.CompletedTask;});
        Add("清空勾选",()=>{_checked.Clear();ApplyFilter();return Task.CompletedTask;});
        var commonCount=menu.Items.Count;
        Add("恢复勾选记录…",RestoreChecked);
        var restore=menu.Items.Last();
        Add("重新匹配歌词…",BatchMatch);
        Add("导出勾选歌词…",BatchExport);
        Add("标记为纯音乐",()=>BatchInstrumental(true));
        Add("撤销纯音乐标记",()=>BatchInstrumental(false));
        Add("删除勾选歌词…",()=>Delete(CheckedEntries()));
        menu.Opening+=(_,_) =>
        {
            var selected=CheckedEntries();
            var deletedOnly=_filterMode==9&&selected.All(item=>item.Deleted);
            restore.Visibility=_filterMode==9||selected.Any(item=>item.Deleted)?Visibility.Visible:Visibility.Collapsed;
            restore.IsEnabled=selected.Any(item=>item.Deleted);
            foreach(var item in menu.Items.Skip(commonCount+1))item.Visibility=deletedOnly?Visibility.Collapsed:Visibility.Visible;
            foreach(var item in menu.Items.Skip(commonCount).OfType<MenuFlyoutItem>())item.IsEnabled=selected.Length>0;
            restore.IsEnabled=selected.Any(item=>item.Deleted);
        };
        choices.Flyout=menu;
        var options=new Grid{ColumnSpacing=5};
        options.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        options.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        options.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        options.Children.Add(choices);
        _finishBatch=ButtonFor("完成",()=>SetMultiple(false));
        Grid.SetColumn(_finishBatch,1);options.Children.Add(_finishBatch);
        _cancelBatch=ButtonFor("停止",()=>{_batch?.Cancel();return Task.CompletedTask;});
        _cancelBatch.Visibility=Visibility.Collapsed;
        Grid.SetColumn(_cancelBatch,1);options.Children.Add(_cancelBatch);
        _batchLabel=Ui.Text("",11,.8);
        _batchLabel.HorizontalAlignment=HorizontalAlignment.Right;
        _batchLabel.VerticalAlignment=VerticalAlignment.Center;
        Grid.SetColumn(_batchLabel,2);options.Children.Add(_batchLabel);
        _batchBar.Children.Add(options);
        UpdateBatchLabel();
    }

    private void ShowBatchStop(bool processing)
    {
        if(_finishBatch!=null)_finishBatch.Visibility=processing?Visibility.Collapsed:Visibility.Visible;
        if(_cancelBatch!=null)_cancelBatch.Visibility=processing?Visibility.Visible:Visibility.Collapsed;
    }

    private void UpdateBatchLabel(){if(_batchLabel!=null)_batchLabel.Text=$"已选 {_checked.Count}";}
    private LyricLibraryEntry[] CheckedEntries()=>_memory.Where(item=>_checked.Contains(item.Key)).ToArray();

    private async Task RestoreChecked()
    {
        if(OperationInProgress||_editor!=null)return;
        var entries=CheckedEntries().Where(item=>item.Deleted).ToArray();
        if(entries.Length==0)return;
        SetBusy(true);
        try
        {
            var explanation=Ui.Text($"将《{BatchNames(entries)}》恢复到曲库，之后可以重新选择歌词版本。",13);
            if(await ShowDialog(Dialog("恢复勾选记录？",explanation,"恢复记录"))!=ContentDialogResult.Primary)return;
            await RunBatch(entries,(entry,_) =>
            {
                Service.Library.Recover(entry);
                return Task.FromResult(BatchOutcome.Saved);
            },"已恢复");
        }
        catch(Exception ex){Fail("恢复歌词记录失败",ex);}
        finally{SetBusy(false);}
    }

    private async Task SetMultiple(bool enabled)
    {
        if(!await ConfirmDiscard())return;
        if(!enabled){ExitMultiple();return;}
        EndEditor();_multiple=true;_checked.Clear();
        _ignoreSelection=true;
        try{_songs.SelectionMode=ListViewSelectionMode.Multiple;}
        finally{_ignoreSelection=false;}
        BuildBatchBar();ApplyFilter();RenderDetail();
        FlushPendingRefresh();
    }

    private async Task BatchExport()
    {
        if(OperationInProgress||_editor!=null)return;
        var selected=CheckedEntries();
        var entries=selected.Where(entry=>entry.HasLyrics).ToArray();
        if(entries.Length==0){ShowFeedback("所选歌曲没有可导出的歌词。");return;}
        SetBusy(true);
        using var cancellation=new CancellationTokenSource();
        try
        {
            var picker=new FolderPicker{SuggestedStartLocation=PickerLocationId.DocumentsLibrary};
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
            var folder=await picker.PickSingleFolderAsync();
            if(folder==null)return;
            _batch=cancellation;
            ShowBatchStop(true);
            var saved=0;
            var failed=0;
            foreach(var entry in entries)
            {
                if(cancellation.IsCancellationRequested)break;
                ShowFeedback($"正在导出 {saved+failed+1} / {entries.Length}",FeedbackKind.Progress);
                StorageFile? file=null;
                try
                {
                    var synced=entry.Lines!.Any(line=>double.IsFinite(line.Seconds));
                    var ttml=synced&&(entry.HasWords||entry.HasTranslation);
                    var extension=ttml?".ttml":synced?".lrc":".txt";
                    var content=LyricDocument.Export(entry.Lines!,ttml);
                    var name=SafeFileName(string.IsNullOrWhiteSpace(entry.Artist)?entry.Title:$"{entry.Title} - {entry.Artist}");
                    file=await folder.CreateFileAsync(name+extension,CreationCollisionOption.GenerateUniqueName);
                    await FileIO.WriteTextAsync(file,content);
                    saved++;
                }
                catch(Exception ex)
                {
                    failed++;
                    App.Log("lyric library batch export",ex);
                    if(file!=null)
                        try{await file.DeleteAsync();}catch(Exception cleanup){App.Log("lyric library batch export cleanup",cleanup);}
                }
            }
            var report=$"已导出 {saved} 首";
            if(failed>0)report+=$" · {failed} 首导出失败";
            if(selected.Length>entries.Length)report+=$" · {selected.Length-entries.Length} 首无歌词";
            if(cancellation.IsCancellationRequested)report+=" · 已停止";
            ShowFeedback(report,failed==0?FeedbackKind.Notice:saved==0?FeedbackKind.Error:FeedbackKind.Warning);
        }
        catch(Exception ex){Fail("批量导出失败",ex);}
        finally
        {
            _batch=null;
            ShowBatchStop(false);
            SetBusy(false);
        }
    }

    private async Task BatchInstrumental(bool value)
    {
        if(OperationInProgress||_editor!=null)return;
        var entries=CheckedEntries().Where(item=>!item.Deleted&&item.Instrumental!=value).ToArray();
        if(entries.Length==0){ShowFeedback(value?"所选歌曲已是纯音乐，或没有勾选可更改的歌曲。":"所选歌曲中没有纯音乐标记。");return;}
        SetBusy(true);
        try
        {
            var title=value?"标记为纯音乐":"撤销纯音乐标记";
            var description=value?"保留原歌词，播放时隐藏歌词并暂停自动匹配。":"恢复原来的歌词显示和匹配设定。";
            if(await ShowDialog(Dialog(title,Ui.Text($"{description}\n{BatchNames(entries)}",13),title))!=ContentDialogResult.Primary)return;
            await RunBatch(entries,(entry,_)=>
            {
                Service.Library.Replace(entry,entry with{Instrumental=value});
                return Task.FromResult(BatchOutcome.Saved);
            });
        }
        catch(Exception ex){Fail("批量修改纯音乐标记失败",ex);}
        finally{SetBusy(false);}
    }

    private async Task BatchMatch()
    {
        if(OperationInProgress||_editor!=null)return;
        var checkedEntries=CheckedEntries().Where(item=>!item.Deleted&&!item.Instrumental).ToArray();
        if(checkedEntries.Length==0){ShowFeedback("请先勾选可重新匹配的歌曲。");return;}
        SetBusy(true);
        try
        {
            var content=Ui.Stack(8);var include=new CheckBox{Content="纳入已锁定或调过同步的歌曲"};
            var online=new CheckBox{Content="向在线歌词来源查询歌曲信息",IsChecked=true};
            var unlock=new CheckBox{Content="替换成功后解除歌词锁定",IsEnabled=false};
            var count=Ui.Text("",13);
            bool Protected(LyricLibraryEntry entry)=>entry.IsAdjusted(TrackLyricTiming.Get(Owner.Prefs.LyricsOffsets,entry.Key));
            LyricLibraryEntry[] Selected()=>checkedEntries.Where(entry=>include.IsChecked==true||!Protected(entry)).ToArray();
            var dialog=Dialog("批量匹配歌词",content,"开始匹配");
            void Update()
            {
                var found=Selected().Length;
                count.Text=$"将检查 {found} 首歌。找到同一录音的同步歌词后才替换。";
                dialog.IsPrimaryButtonEnabled=found>0;
                unlock.IsEnabled=include.IsChecked==true&&checkedEntries.Any(entry=>entry.Locked);
                if(!unlock.IsEnabled)unlock.IsChecked=false;
            }
            include.Checked+=(_,_)=>Update();include.Unchecked+=(_,_)=>Update();
            content.Children.Add(count);content.Children.Add(include);content.Children.Add(unlock);content.Children.Add(online);Update();
            if(await ShowDialog(dialog)!=ContentDialogResult.Primary)return;
            var useOnline=online.IsChecked==true;
            var releaseLock=unlock.IsChecked==true;
            var allowWords=Owner.Prefs.AutoWordLyrics;
            // Snapshot the opt-in and protected songs on the dispatcher. Only the
            // per-track revision is read again on the batch worker.
            var selected=Selected();
            var revisions=selected.ToDictionary(item=>item.Key,item=>Owner.OffsetRevision(item.Key));
            await RunBatch(selected,async(entry,token)=>
            {
                var (items,partialFailure)=await Service.SearchCandidates(entry,"",useOnline,token,exactRecording:true,allowWordTiming:allowWords);
                var best=LyricMatchScore.SelectBest(entry,items,allowWords);
                token.ThrowIfCancellationRequested();
                if(best==null)
                {
                    if(partialFailure)return BatchOutcome.Retry;
                    return entry.HasLyrics?BatchOutcome.Retained:BatchOutcome.NotFound;
                }
                if(Owner.OffsetRevision(entry.Key)!=revisions[entry.Key])
                    return BatchOutcome.Retained;
                best=LyricsService.ApplyWordPreference(best,allowWords);
                Service.Library.Replace(entry,entry with{Lines=best.Lines,Adoption=LyricAdoption.Capture(entry,best),Source=LyricsService.LyricStatus(best),ManualSource=false,
                    Locked=entry.Locked&&!releaseLock,AutomaticMatchRevision=LyricMatchScore.AutomaticMatchRevision});
                return BatchOutcome.Saved;
            });
        }
        catch(Exception ex){Fail("批量匹配歌词失败",ex);}
        finally{SetBusy(false);}
    }

    private enum BatchOutcome{Saved,Retained,NotFound,Retry}

    private async Task RunBatch(IReadOnlyList<LyricLibraryEntry> entries,Func<LyricLibraryEntry,CancellationToken,Task<BatchOutcome>> apply,
        string savedLabel="已保存")
    {
        if(entries.Count==0)return;
        using var cancellation=new CancellationTokenSource();_batch=cancellation;
        ShowBatchStop(true);
        var processed=0;var saved=0;var retained=0;var notFound=0;var reloadPlayback=false;
        try
        {
            foreach(var entry in entries)
            {
                if(cancellation.IsCancellationRequested)break;
                ShowFeedback($"已处理 {processed} / {entries.Count} · {savedLabel} {saved}",FeedbackKind.Progress);
                try
                {
                    var outcome=await Task.Run(()=>apply(entry,cancellation.Token),cancellation.Token);
                    if(outcome!=BatchOutcome.Retry)_checked.Remove(entry.Key);
                    switch(outcome)
                    {
                        case BatchOutcome.Saved:saved++;reloadPlayback|=Owner.Track?.Key==entry.Key;break;
                        case BatchOutcome.Retained:retained++;break;
                        case BatchOutcome.NotFound:notFound++;break;
                    }
                }
                catch(OperationCanceledException) when(cancellation.IsCancellationRequested){break;}
                catch(Exception ex){App.Log("lyric library batch",ex);}
                processed++;
            }
            var retry=processed-saved-retained-notFound;
            var pending=entries.Count-processed;
            var summary=new List<string>{$"{savedLabel} {saved} 首"};
            if(retained>0)summary.Add($"保留现有歌词 {retained} 首");
            if(notFound>0)summary.Add($"未找到匹配 {notFound} 首");
            if(retry>0)summary.Add($"{retry} 首仍勾选，可重试");
            if(pending>0)summary.Add($"{pending} 首尚未处理");
            await AfterChange(null,string.Join(" · ",summary),reloadPlayback:reloadPlayback,keepSelection:true,
                kind:retry>0?FeedbackKind.Warning:FeedbackKind.Notice);
        }
        finally
        {
            ShowBatchStop(false);
            _batch=null;
        }
    }
}
