using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace LumiBar;

internal sealed partial class LyricLibraryWindow
{
    private bool _editorPlain,_editorSourceVisible,_editorSourceTimed,_settingEditorSource;
    private LyricLibraryEntry? _editorEntry;
    private Grid? _editorPane;
    private ListView? _draftLines;
    private InfoBar? _editorError;
    private IReadOnlyList<LyricLine>? _structuredDraft;
    private string? _structuredText;
    private readonly ObservableCollection<InlineLyricRow> _inlineRows=[];
    private static DataTemplate? _inlineEditorTemplate;
    private int _editorRow,_editorFocusRevision;
    private (InlineLyricRow Row,string Field)? _pendingEditorFocus;

    private Task BeginEditor(LyricLibraryEntry expected)
    {
        if(OperationInProgress||_editor!=null||_multiple)return Task.CompletedTask;
        var selected=Math.Max(0,_timeline.SelectedIndex);
        _editorEntry=expected;
        _editor=new TextBox{AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinWidth=0};
        SyncReadWarning();
        AutomationProperties.SetName(_editor,"歌词草稿");
        AttachTextEscape(_editor,CancelEditor);
        ScrollViewer.SetVerticalScrollBarVisibility(_editor,ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_editor,ScrollBarVisibility.Disabled);
        _editor.TextChanged+=(_,_)=>EditorSourceChanged();
        _draftLines=new ListView{ItemTemplate=InlineEditorTemplate(),SelectionMode=ListViewSelectionMode.None,
            ItemsSource=_inlineRows,Padding=new Thickness(0),Margin=new Thickness(-5,0,-5,0)};
        AutomationProperties.SetName(_draftLines,"歌词编辑行");
        StyleLibraryList(_draftLines,showSelectionIndicator:false);
        _draftLines.ContainerContentChanging+=PrepareEditorRow;
        ScrollViewer.SetHorizontalScrollMode(_draftLines,ScrollMode.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(_draftLines,ScrollBarVisibility.Disabled);
        _editorPane=new Grid{RowSpacing=8};
        _editorPane.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        _editorPane.RowDefinitions.Add(new(){Height=GridLength.Auto});
        _editorPane.Children.Add(_editor);
        _editorPane.Children.Add(_draftLines);
        _editorError=new InfoBar{Severity=InfoBarSeverity.Error,IsClosable=true};
        Grid.SetRow(_editorError,1);_editorPane.Children.Add(_editorError);
        try{LoadEditorDraft(expected);}
        catch(Exception ex){EndEditor();Fail("打开歌词编辑失败",ex);return Task.CompletedTask;}
        _readingStage.Children.Add(_editorPane);
        _timeSlot.Visibility=Visibility.Collapsed;
        _timelineEmpty.Visibility=_emptyAction.Visibility=_timeline.Visibility=Visibility.Collapsed;
        UpdateWordInspector();
        BuildEditorActions();
        Ui.Enter(_editorPane,Owner.Prefs.Animations&&Ui.SystemAnimationsEnabled,fromPreview:true);
        FocusEditorLine(selected);
        return Task.CompletedTask;
    }

    private void LoadEditorDraft(LyricLibraryEntry entry)
    {
        var lines=entry.Lines??[];
        _editorPlain=!HasTimedLines(lines);
        _editorTtml=ChooseTtml(lines);
        _editorSourceTimed=HasTimedLines(lines);
        _original=lines.Length==0?"":LyricDocument.Export(lines,_editorTtml);
        SetEditorSource(_original,lines);
        PopulateInlineRows(lines);
        SetEditorPresentation();
    }

    private void PopulateInlineRows(IReadOnlyList<LyricLine> lines)
    {
        _inlineRows.Clear();
        foreach(var line in lines)_inlineRows.Add(NewInlineRow(line));
        if(_inlineRows.Count==0)_inlineRows.Add(NewInlineRow(null));
    }

    private InlineLyricRow NewInlineRow(LyricLine? line)
    {
        var row=new InlineLyricRow(line);
        row.PropertyChanged+=(_,args)=>
        {
            if(_editorError!=null&&!OperationInProgress&&args.PropertyName is
                nameof(InlineLyricRow.Time) or nameof(InlineLyricRow.Text) or nameof(InlineLyricRow.Translation) or
                nameof(InlineLyricRow.Words) or nameof(InlineLyricRow.Removed))_editorError.IsOpen=false;
        };
        return row;
    }

    private void SetEditorSource(string text,IReadOnlyList<LyricLine> lines)
    {
        if(_editor is not {} editor)return;
        _structuredDraft=lines;
        _structuredText=LyricDocument.NormalizeNewlines(text);
        if(LyricDocument.NormalizeNewlines(editor.Text)==_structuredText)return;
        _settingEditorSource=true;
        try{editor.Text=text;}
        finally{_settingEditorSource=false;}
    }

    private bool EditorHasChanges()=>_editor is {} editor&&
        (LyricDocument.NormalizeNewlines(editor.Text)!=LyricDocument.NormalizeNewlines(_original??"")||
            !_editorSourceVisible&&_inlineRows.Any(row=>row.Changed)||
            _structuredDraft?.Select(line=>line with{LineId=null})
                .SequenceEqual((_editorEntry?.Lines??[]).Select(line=>line with{LineId=null}))==false);

    private async Task CancelEditor()
    {
        if(!await ConfirmDiscard()){RestoreEditorFocus(afterDialog:true);return;}
        EndEditor();
        RenderDetail();
        FlushPendingRefresh();
    }

    private void BuildEditorActions()
    {
        _follow.Visibility=Visibility.Collapsed;
        _actions.Children.Clear();
        _actions.Children.Add(ButtonFor("保存歌词",SaveEditor,"保存到歌词库（Ctrl+S）",glyph:"\uE74E",primary:true));
        _actions.Children.Add(ButtonFor("取消编辑",CancelEditor,glyph:"\uE711"));
        if(!_editorSourceVisible)_actions.Children.Add(ButtonFor("新增一行",AddEditorLine,glyph:"\uE710"));
        var label=_editorSourceVisible?"返回逐行视图":_editorTtml?"TTML 源码":_editorPlain?"文本源码":"LRC 源码";
        _actions.Children.Add(ButtonFor(label,ToggleEditorSource,"切换歌词编辑方式",glyph:"\uE943"));
        if(_editorSourceVisible&&!_editorTtml)
            _actions.Children.Add(ButtonFor("插入播放时间",CaptureTime,glyph:"\uE823"));
    }

    private Task AddEditorLine()
    {
        if(OperationInProgress||_editorSourceVisible||_editor==null)return Task.CompletedTask;
        if(_inlineRows.Count(row=>!row.Removed)>=LyricDocument.MaxLines)
        {
            ShowFeedback($"一首歌最多支持 {LyricDocument.MaxLines} 行歌词。");
            return Task.CompletedTask;
        }
        if(_inlineRows.LastOrDefault() is not {IsUnused:true,Removed:false})_inlineRows.Add(NewInlineRow(null));
        FocusEditorLine(_inlineRows.Count-1);
        return Task.CompletedTask;
    }

    private Task ToggleEditorSource()
    {
        if(_editor is not {} editor||OperationInProgress)return Task.CompletedTask;
        try
        {
            if(_editorSourceVisible)
            {
                var lines=string.IsNullOrWhiteSpace(editor.Text)?[]:ReadEditorLines(editor.Text);
                SetEditorSource(editor.Text,lines);
                PopulateInlineRows(lines);
                _editorPlain=!HasTimedLines(lines);
                _editorTtml=ChooseTtml(lines);
                _editorSourceTimed=HasTimedLines(lines);
            }
            else
            {
                var lines=ReadInlineRows(allowEmpty:_editorEntry?.HasLyrics!=true);
                var timed=HasTimedLines(lines);
                if(timed&&lines.Any(line=>!double.IsFinite(line.Seconds)))
                    throw new InvalidDataException("歌词同时含有定时和不定时的行，可继续逐行编辑，避免源码丢行。");
                _editorPlain=!timed;
                _editorTtml=ChooseTtml(lines);
                _editorSourceTimed=timed;
                SetEditorSource(lines.Count==0?"":LyricDocument.Export(lines,_editorTtml),lines);
            }
            _editorSourceVisible=!_editorSourceVisible;
            if(_editorError!=null)_editorError.IsOpen=false;
            SetEditorPresentation();
            BuildEditorActions();
            RestoreEditorFocus();
        }
        catch(Exception ex){ShowEditorError("无法切换编辑方式",ex);}
        return Task.CompletedTask;
    }

    private static bool HasTimedLines(IReadOnlyList<LyricLine>? lines)=>lines?.Any(line=>double.IsFinite(line.Seconds))==true;

    private static bool ChooseTtml(IReadOnlyList<LyricLine> lines)=>HasTimedLines(lines)&&
        lines.Any(line=>line.Words is {Count:>0}||!string.IsNullOrWhiteSpace(line.Translation)||
            line.VocalEnd!=null||line.ParagraphEnd!=null);

    private void EditorSourceChanged()
    {
        if(_settingEditorSource||!_editorSourceVisible||_editor is not {} editor)return;
        if(_editorError!=null)_editorError.IsOpen=false;
        var ttml=LooksLikeTtml(editor.Text);
        var timed=ttml||LooksLikeLrc(editor.Text);
        if(timed==_editorSourceTimed&&ttml==_editorTtml)return;
        _editorSourceTimed=timed;_editorTtml=ttml;_editorPlain=!timed;
        SetEditorPresentation();
        BuildEditorActions();
    }

    private void SetEditorPresentation()
    {
        if(_editor is not {} editor||_draftLines is not {} rows)return;
        editor.PlaceholderText=_editorTtml?"输入 TTML 歌词":_editorPlain?"输入歌词原文，每行一句":"粘贴 LRC 同步歌词";
        editor.FontFamily=_editorSourceTimed?new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"):Typography.Default;
        editor.Visibility=_editorSourceVisible?Visibility.Visible:Visibility.Collapsed;
        rows.Visibility=_editorSourceVisible?Visibility.Collapsed:Visibility.Visible;
    }

    private void RefreshCleanEditor(LyricLibraryEntry updated)
    {
        if(_editor==null||IsDirty||updated.Deleted||_editorEntry?.Key!=updated.Key||ReferenceEquals(_editorEntry,updated))return;
        _editorEntry=updated;
        try{LoadEditorDraft(updated);BuildEditorActions();}
        catch(Exception ex){ShowEditorError("无法更新草稿",ex);}
    }

    private void EndEditor()
    {
        if(_editorPane!=null)
        {
            _readingStage.Children.Remove(_editorPane);
            _timeSlot.Visibility=Visibility.Visible;
            _renderedKey=null;
        }
        if(_draftLines is {} rows)
        {
            rows.ContainerContentChanging-=PrepareEditorRow;
            rows.ItemsSource=null;
        }
        _editorPane=null;_editorError=null;_draftLines=null;_editor=null;_original=null;_editorEntry=null;
        SyncReadWarning();
        _structuredDraft=null;_structuredText=null;_editorSourceVisible=false;_editorRow=0;
        _pendingEditorFocus=null;
        _inlineRows.Clear();
        _timeline.Visibility=Visibility.Visible;
    }

    private void RestoreEditorFocus(bool afterDialog=false)
    {
        if(_editorSourceVisible&&_editor is {} source)
        {
            if(!afterDialog&&source.Focus(FocusState.Programmatic))return;
            source.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
            {
                if(IsOpen&&!OperationInProgress&&ReferenceEquals(_editor,source)&&_editorSourceVisible)
                    source.Focus(FocusState.Programmatic);
            });
        }
        else FocusEditorLine(_editorRow);
    }

    private void FocusEditorLine(int index,string field="Original",bool expandWords=false)
    {
        if(_draftLines is not {} rows||_editorSourceVisible||_inlineRows.Count==0)return;
        _editorRow=Math.Clamp(index,0,_inlineRows.Count-1);
        var item=_inlineRows[_editorRow];
        var revision=++_editorFocusRevision;
        if(expandWords)item.DetailsExpanded=true;
        _pendingEditorFocus=(item,field);
        rows.ScrollIntoView(item);
        if(TryFocusInlineEditor(rows))return;
        rows.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
        {
            if(revision==_editorFocusRevision&&_pendingEditorFocus!=null&&!TryFocusInlineEditor(rows)&&
                ReferenceEquals(_draftLines,rows)&&!_editorSourceVisible)
                rows.Focus(FocusState.Programmatic);
        });
    }

    private bool TryFocusInlineEditor(ListView rows)
    {
        if(!IsOpen||OperationInProgress||!ReferenceEquals(_draftLines,rows)||_editorSourceVisible||
            _pendingEditorFocus is not {} target||
            rows.ContainerFromItem(target.Row) is not ListViewItem {ContentTemplateRoot:FrameworkElement root}||
            root.FindName(target.Row.Removed?"Remove":target.Field) is not Control control||
            !control.Focus(FocusState.Programmatic))return false;
        _pendingEditorFocus=null;
        return true;
    }

    private async Task SaveEditor()
    {
        if(_editor is not {} editor||_editorEntry is not {} expected||OperationInProgress)return;
        IReadOnlyList<LyricLine> lines;
        try{lines=LyricDocument.EnsureLineIds(_editorSourceVisible?ReadEditorLines(editor.Text):ReadInlineRows());}
        catch(Exception ex)
        {
            ShowEditorError("保存歌词失败",ex);
            if(ex is System.Xml.XmlException xml&&_editorSourceVisible)
            {
                var text=LyricDocument.NormalizeNewlines(editor.Text);
                var prefix=text.Split('\n').Take(Math.Max(0,xml.LineNumber-1)).Sum(line=>line.Length+1);
                var inputPrefix=editor.Text.Contains("\r\n",StringComparison.Ordinal)?prefix+Math.Max(0,xml.LineNumber-1):prefix;
                editor.Select(Math.Clamp(inputPrefix+Math.Max(0,xml.LinePosition-1),0,editor.Text.Length),0);
                editor.Focus(FocusState.Programmatic);
            }
            return;
        }
        SetBusy(true);editor.IsReadOnly=true;
        if(_draftLines!=null)_draftLines.IsEnabled=false;
        try
        {
            ShowFeedback("正在保存歌词…",FeedbackKind.Progress);
            var edited=lines.ToArray();
            Task<LyricLibraryEntry> SaveAgainst(LyricLibraryEntry basis)=>Task.Run(()=>
                Service.Library.Replace(basis,basis with{Lines=edited,Adoption=null,Source="手动编辑",Instrumental=false,Locked=true,
                    ManualSource=true,AutomaticMatchingRestored=false}));
            LyricLibraryEntry committed;
            try{committed=await SaveAgainst(expected);}
            catch(LyricLibraryConflictException)
            {
                RefreshAfterConflict("保存歌词");
                var latest=await Task.Run(()=>Service.Library.Find(expected.Key));
                if(latest?.Deleted==true)throw new InvalidDataException("这首歌曲已从歌词库移除。草稿仍保留，可以复制后重新导入。");
                if(latest is not {Deleted:false})throw;
                var warning=Ui.Text("这首歌曲在编辑期间更新了歌词。你可以保留草稿，或用这份草稿替换最新版本。",13);
                if(await ShowDialog(Dialog("歌词版本已更新",warning,"保存草稿并替换","继续编辑"))!=ContentDialogResult.Primary)
                {
                    ShowFeedback("继续编辑，草稿已保留。");
                    return;
                }
                try{committed=await SaveAgainst(latest);}
                catch(LyricLibraryConflictException)
                {
                    RefreshAfterConflict("保存歌词");
                    throw new InvalidDataException("确认期间歌词又有更新。草稿仍在，再点保存时可核对最新版本。");
                }
            }
            var editedLine=!_editorSourceVisible&&_editorRow>=0&&_editorRow<_inlineRows.Count
                ?_inlineRows[_editorRow].LineId:null;
            EndEditor();
            await AfterChange(committed.Key,"歌词已保存");
            if(editedLine!=null&&_entry?.Key==committed.Key&&
                _timeline.Items.OfType<LineRow>().FirstOrDefault(row=>row.LineId==editedLine) is {} selected)
                _timeline.SelectedItem=selected;
        }
        catch(Exception ex){ClearFeedback();ShowEditorError("保存歌词失败",ex);}
        finally
        {
            editor.IsReadOnly=false;
            if(_draftLines!=null)_draftLines.IsEnabled=true;
            SetBusy(false);
            if(ReferenceEquals(_editor,editor)&&IsOpen)RestoreEditorFocus();
        }
    }

    private List<LyricLine> ReadInlineRows(bool allowEmpty=false)
    {
        var lines=new List<LyricLine>(_inlineRows.Count);
        long bytes=0;
        for(var index=0;index<_inlineRows.Count;index++)
        {
            var row=_inlineRows[index];
            if(row.Removed||row.IsUnused)continue;
            var hasTime=!string.IsNullOrWhiteSpace(row.Time);
            double seconds=0;
            if(hasTime&&(!LyricDocument.TryReadEditorTime(row.Time,out seconds)||
                !double.IsFinite(seconds)||seconds is <0 or >86400))
            {
                FocusEditorLine(index,"Timestamp");
                throw new InvalidDataException($"第 {index+1} 行请填入 0 到 86400 秒之间的时间。");
            }
            if(!hasTime&&row.HasWordSegments)
            {
                FocusEditorLine(index,"Timestamp");
                throw new InvalidDataException($"第 {index+1} 行有逐字时间，请保留入唱时间或先清空逐字片段。");
            }
            bytes+=Encoding.UTF8.GetByteCount(row.Text)+Encoding.UTF8.GetByteCount(row.Translation)+Encoding.UTF8.GetByteCount(row.Words);
            if(bytes>1024*1024)throw new InvalidDataException("歌词文件超过 1 MB。");
            try
            {
                if(row.Previous is {} previous&&!row.OriginalOrTimeChanged)
                {
                    var translation=string.IsNullOrWhiteSpace(row.Translation)?null:row.Translation;
                    var saved=!row.TranslationChanged||translation==previous.Translation?previous:
                        previous with{Translation=translation,TranslationSource=null};
                    lines.Add(saved with{LineId=row.LineId});
                }
                else
                {
                    var line=LyricDocument.EditedLine(seconds,row.Text,row.Translation,row.Words,row.Previous) with{LineId=row.LineId};
                    lines.Add(hasTime?line:line with{Seconds=double.PositiveInfinity,Words=null,VocalEnd=null,ParagraphEnd=null});
                }
            }
            catch(InvalidDataException ex)
            {
                var words=ex.Message.Contains("逐字",StringComparison.Ordinal);
                FocusEditorLine(index,words?"Words":"Original",expandWords:words);
                throw new InvalidDataException($"第 {index+1} 行 · {ex.Message}",ex);
            }
        }
        if(lines.Count==0&&!allowEmpty)
            throw new InvalidDataException("请保留一行歌词。要移除整首歌词，请取消编辑后选择「清空歌词并重搜」。");
        return lines.OrderBy(line=>line.Seconds).ToList();
    }

    private void ShowEditorError(string action,Exception error)
    {
        if(_editorError is not {} feedback){Fail(action,error);return;}
        App.Log("lyric editor",error);
        feedback.Message=error is InvalidOperationException or InvalidDataException or System.Xml.XmlException
            ?$"{action} · {error.Message}":$"{action}，草稿仍在，可以重试。";
        feedback.IsOpen=true;
    }

    private static bool LooksLikeTtml(string text)
    {
        var opening=text.AsSpan().TrimStart();
        return opening.StartsWith("<tt",StringComparison.OrdinalIgnoreCase)||opening.StartsWith("<?xml",StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeLrc(string text)
    {
        var remaining=text.AsSpan();
        while(!remaining.IsEmpty)
        {
            var end=remaining.IndexOfAny('\r','\n');
            var line=(end<0?remaining:remaining[..end]).TrimStart();
            if(line.Length>1&&line[0]=='['&&char.IsAsciiDigit(line[1]))return true;
            if(end<0)return false;
            remaining=remaining[(end+1)..];
        }
        return false;
    }

    private List<LyricLine> ReadEditorLines(string text)
    {
        if(Encoding.UTF8.GetByteCount(text)>1024*1024)throw new InvalidDataException("歌词文件超过 1 MB。");
        var normalized=LyricDocument.NormalizeNewlines(text);
        if(_structuredDraft is {Count:>0} draft&&normalized==_structuredText)return draft.ToList();
        if(_editorEntry?.Lines is {Length:>0} original&&normalized==LyricDocument.NormalizeNewlines(_original??""))return original.ToList();
        var looksLikeTtml=LooksLikeTtml(normalized);
        var looksLikeLrc=!looksLikeTtml&&LooksLikeLrc(text);
        if(!looksLikeLrc&&!looksLikeTtml&&_editorPlain)
        {
            var plain=LyricDocument.ParsePlain(text,_structuredDraft??_editorEntry?.Lines);
            LyricDocument.RecoverUnambiguousLineIds(plain,_structuredDraft??_editorEntry?.Lines??[]);
            return plain;
        }
        var lines=LyricDocument.Parse(text,looksLikeTtml||_editorTtml&&!looksLikeLrc);
        if(_structuredDraft==null)return lines;
        LyricDocument.RecoverUnambiguousLineIds(lines,_structuredDraft);
        static (double Time,string? Translation) Anchor(LyricLine line)=>(Math.Round(LyricDocument.EditableStart(line),6),line.Translation);
        var previousSources=_structuredDraft.Where(line=>line.TranslationSource!=null&&!string.IsNullOrWhiteSpace(line.Translation))
            .GroupBy(Anchor).Where(group=>group.Count()==1).ToDictionary(group=>group.Key,group=>group.Single().TranslationSource);
        for(var index=0;index<lines.Count;index++)
        {
            var line=lines[index];
            if(line.TranslationSource==null&&previousSources.TryGetValue(Anchor(line),out var source))
                lines[index]=line with{TranslationSource=source};
        }
        return lines;
    }

    private Task CaptureTime()
    {
        if(OperationInProgress||_editorTtml||_editor==null)return Task.CompletedTask;
        if(Owner.Track is not {} track||track.Key!=_editorEntry?.Key||track.Duration<=0)
        {ShowFeedback("播放正在编辑的歌曲后，可以填入播放时间。");return Task.CompletedTask;}
        var position=Math.Clamp(track.LivePosition+Owner.CurrentLyricsOffset,0,86400);
        var stamp=TimeSpan.FromMilliseconds(Math.Round(position*1000));
        var marker=FormattableString.Invariant($"[{(int)stamp.TotalMinutes:00}:{stamp.Seconds:00}.{stamp.Milliseconds:000}]");
        var index=_editor.SelectionStart;
        _editor.SelectedText=marker;_editor.Select(index+marker.Length,0);
        _editor.Focus(FocusState.Programmatic);
        return Task.CompletedTask;
    }

    private void PrepareEditorRow(ListViewBase list,ContainerContentChangingEventArgs args)
    {
        if(args.InRecycleQueue)return;
        if(args.ItemContainer?.ContentTemplateRoot is not FrameworkElement row)
        {
            if(args.Phase==0)args.RegisterUpdateCallback(PrepareEditorRow);
            return;
        }
        if(list is ListView rows&&_pendingEditorFocus is {} target&&ReferenceEquals(args.Item,target.Row))
            row.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>TryFocusInlineEditor(rows));
        if(Equals(row.Tag,"inline-editor-attached"))return;
        row.Tag="inline-editor-attached";
        foreach(var name in new[]{"Timestamp","Original","Translation","Words"})
        {
            if(row.FindName(name) is not TextBox input)continue;
            input.FontFamily=name is "Timestamp" or "Words"?new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"):Typography.Default;
            AttachTextEscape(input,CancelEditor);
            input.GotFocus+=(_,_)=>
            {
                if(input.DataContext is InlineLyricRow draft)_editorRow=Math.Max(0,_inlineRows.IndexOf(draft));
            };
        }
        if(row.FindName("Capture") is Button capture)
            capture.Click+=(_,_)=>
            {
                if(OperationInProgress||capture.DataContext is not InlineLyricRow {Removed:false} draft||!_inlineRows.Contains(draft))return;
                if(Owner.Track is not {} track||track.Key!=_editorEntry?.Key||track.Duration<=0)
                {ShowFeedback("播放正在编辑的歌曲后，可以填入播放时间。");return;}
                draft.Time=Math.Clamp(track.LivePosition+Owner.CurrentLyricsOffset,0,86400).ToString("0.###",CultureInfo.CurrentCulture);
            };
        if(row.FindName("ClearWordTimes") is Button clear)
            clear.Click+=(_,_)=>
            {
                if(OperationInProgress||clear.DataContext is not InlineLyricRow {Removed:false} draft)return;
                var index=_inlineRows.IndexOf(draft);
                if(index<0)return;
                draft.Words="";
                FocusEditorLine(index);
            };
    }

    private static DataTemplate InlineEditorTemplate()=>_inlineEditorTemplate??=LoadLibraryTemplate<DataTemplate>(nameof(InlineEditorTemplate),"""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <Grid Margin="1,2" Padding="5,4" ColumnSpacing="7" RowSpacing="4">
                <Grid.ColumnDefinitions><ColumnDefinition Width="80"/><ColumnDefinition Width="*"/><ColumnDefinition Width="34"/></Grid.ColumnDefinitions>
                <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
                <TextBox x:Name="Timestamp" Text="{Binding Time, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"
                    AutomationProperties.Name="入唱时间（秒）" PlaceholderText="秒" FontSize="12" MinWidth="0"
                    IsEnabled="{Binding InputsEnabled}" VerticalAlignment="Top"/>
                <TextBox Grid.Column="1" x:Name="Original" Text="{Binding Text, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"
                    AutomationProperties.Name="原文" PlaceholderText="原文" FontSize="14" MinWidth="0" MaxHeight="108" TextWrapping="Wrap"
                    IsEnabled="{Binding InputsEnabled}" AcceptsReturn="True"/>
                <TextBox Grid.Row="1" Grid.Column="1" x:Name="Translation" Text="{Binding Translation, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"
                    AutomationProperties.Name="译文" PlaceholderText="译文" FontSize="12" MinWidth="0" MaxHeight="92" TextWrapping="Wrap"
                    IsEnabled="{Binding InputsEnabled}" AcceptsReturn="True"/>
                <ToggleButton Grid.Column="2" x:Name="Remove" IsChecked="{Binding Removed, Mode=TwoWay}"
                    AutomationProperties.Name="{Binding RemoveLabel}" ToolTipService.ToolTip="{Binding RemoveLabel}"
                    Background="Transparent" BorderThickness="0" Padding="0" Width="34" MinWidth="0" Height="34" MinHeight="0" VerticalAlignment="Top">
                    <FontIcon Glyph="{Binding RemoveGlyph}" FontFamily="Segoe Fluent Icons" FontSize="14"/>
                </ToggleButton>
                <Button Grid.Row="1" x:Name="Capture" AutomationProperties.Name="用当前播放时间" ToolTipService.ToolTip="用当前播放时间"
                    Background="Transparent" BorderThickness="0" Padding="0" Width="32" MinWidth="0" Height="30" MinHeight="0"
                    HorizontalAlignment="Left" VerticalAlignment="Top" IsEnabled="{Binding InputsEnabled}">
                    <FontIcon Glyph="&#xE823;" FontFamily="Segoe Fluent Icons" FontSize="14"/>
                </Button>
                <ToggleButton Grid.Row="1" Grid.Column="2" IsChecked="{Binding DetailsExpanded, Mode=TwoWay}"
                    AutomationProperties.Name="编辑逐字时间" ToolTipService.ToolTip="编辑逐字时间"
                    Background="Transparent" BorderThickness="0" Padding="0" Width="34" MinWidth="0" Height="32" MinHeight="0"
                    IsEnabled="{Binding InputsEnabled}" VerticalAlignment="Top">
                    <FontIcon Glyph="&#xE8D2;" FontFamily="Segoe Fluent Icons" FontSize="14"/>
                </ToggleButton>
                <StackPanel Grid.Row="2" Grid.Column="1" Spacing="4" Visibility="{Binding DetailsVisibility}">
                    <Grid ColumnSpacing="8">
                        <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                        <TextBlock Text="逐字时间" FontSize="12" VerticalAlignment="Center"/>
                        <Button Grid.Column="1" x:Name="ClearWordTimes" Content="清空片段"
                            Visibility="{Binding WordClearVisibility}" AutomationProperties.Name="清空这行的逐字片段"
                            FontSize="11" MinHeight="0" Padding="8,4"/>
                    </Grid>
                    <TextBox x:Name="Words" Text="{Binding Words, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"
                        AutomationProperties.Name="逐字时间" PlaceholderText="开始秒 | 结束秒 | 文字"
                        FontSize="12" MinWidth="0" MinHeight="56" TextWrapping="Wrap" AcceptsReturn="True"/>
                    <TextBlock Text="原文修改后请同步核对逐字片段，或清空片段。时间相对该行起点。" FontSize="11" TextWrapping="Wrap"
                        Foreground="{ThemeResource TextFillColorSecondaryBrush}"/>
                </StackPanel>
            </Grid>
        </DataTemplate>
        """);

    private sealed class InlineLyricRow:INotifyPropertyChanged
    {
        private readonly string _initialTime,_initialText,_initialTranslation,_initialWords;
        private string _time,_text,_translation,_words;
        private bool _removed,_detailsExpanded;

        internal InlineLyricRow(LyricLine? line)
        {
            Previous=line;
            LineId=line?.LineId??Guid.NewGuid().ToString("N");
            _time=_initialTime=line!=null&&double.IsFinite(line.Seconds)
                ?LyricDocument.EditableStart(line).ToString("0.#########",CultureInfo.CurrentCulture):"";
            _text=_initialText=LyricDocument.NormalizeNewlines(line?.Text??"");
            _translation=_initialTranslation=LyricDocument.NormalizeNewlines(line?.Translation??"");
            _words=_initialWords=line==null?"":LyricDocument.EditableWords(line);
        }

        internal LyricLine? Previous {get;}
        internal string LineId {get;}
        internal bool Changed=>Previous==null?!Removed&&!IsUnused:Removed||OriginalOrTimeChanged||TranslationChanged;
        internal bool OriginalOrTimeChanged=>Time!=_initialTime||Text!=_initialText||Words!=_initialWords;
        internal bool TranslationChanged=>Translation!=_initialTranslation;
        internal bool IsUnused=>Previous==null&&string.IsNullOrWhiteSpace(Time)&&string.IsNullOrWhiteSpace(Text)&&
            string.IsNullOrWhiteSpace(Translation)&&string.IsNullOrWhiteSpace(Words);
        public string Time {get=>_time;set=>SetText(ref _time,value,nameof(Time));}
        public string Text {get=>_text;set=>SetText(ref _text,value,nameof(Text));}
        public string Translation {get=>_translation;set=>SetText(ref _translation,value,nameof(Translation));}
        public string Words
        {
            get=>_words;
            set
            {
                if(!SetText(ref _words,value,nameof(Words)))return;
                Notify(nameof(WordClearVisibility));
            }
        }
        internal bool HasWordSegments=>!string.IsNullOrWhiteSpace(Words);
        public Visibility WordClearVisibility=>HasWordSegments?Visibility.Visible:Visibility.Collapsed;
        public bool Removed
        {
            get=>_removed;
            set
            {
                if(value==_removed)return;
                _removed=value;
                Notify(nameof(Removed));Notify(nameof(InputsEnabled));Notify(nameof(RemoveLabel));Notify(nameof(RemoveGlyph));
                Notify(nameof(DetailsVisibility));
            }
        }
        public bool InputsEnabled=>!Removed;
        public string RemoveLabel=>Removed?"撤销删除该行":"删除该行";
        public string RemoveGlyph=>Removed?"\uE7A7":"\uE74D";
        public bool DetailsExpanded
        {
            get=>_detailsExpanded;
            set
            {
                if(value==_detailsExpanded)return;
                _detailsExpanded=value;
                Notify(nameof(DetailsExpanded));Notify(nameof(DetailsVisibility));
            }
        }
        public Visibility DetailsVisibility=>DetailsExpanded&&!Removed?Visibility.Visible:Visibility.Collapsed;
        public event PropertyChangedEventHandler? PropertyChanged;

        private bool SetText(ref string current,string? value,string name)
        {
            var normalized=LyricDocument.NormalizeNewlines(value??"");
            if(current==normalized)return false;
            current=normalized;
            Notify(name);
            return true;
        }

        private void Notify(string name)=>PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(name));
    }
}
