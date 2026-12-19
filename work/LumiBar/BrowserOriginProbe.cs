using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace LumiBar;

// The Windows media session does not include a tab URL. Only inspect browser chrome
// to tie the selected or a previously verified audible tab to the session. The clock reads
// only labelled playback sliders in a confirmed music tab, never browser history.
internal sealed class BrowserOriginProbe
{
    private sealed record Request(string Key,long Revision,nint Foreground,string Source,string Title,long Deadline,Evidence? Previous,bool Initial,bool Clock);
    private sealed record BrowserWindow(nint Handle,uint Pid,string Caption,bool Gecko);
    private sealed record Evidence(BrowserWindow Window,string Source,BrowserWindowEvidence Tabs,BrowserPlaybackClock? Clock,int[]? MusicTab,bool Invalidate)
    {
        internal BrowserMediaSite Site=>Tabs.Site;
    }
    private (Request Request,Task<Evidence?> Work)? _pending;
    private string? _key;
    private long _revision;
    private nint _window;
    private long _retryAt;
    internal void Reset()
    {
        _previous=null;_pending=null;_clock=null;_key=null;
        _site=BrowserMediaSite.Unknown;_retryAt=0;
    }
    private BrowserMediaSite _site;
    private bool _firstProbe;
    private Evidence? _previous;
    private Evidence? _clock;
    private int _workers;
    private const int ProbeBudgetMs=2400;
    private const int MaxWorkers=2;
    private const int RuntimeIdProperty=30000,OffscreenProperty=30022;
    private const int ControlTypeProperty=30003,NameProperty=30005,HasKeyboardFocusProperty=30008,
        AutomationIdProperty=30011,HelpTextProperty=30013,ItemStatusProperty=30026,ValueProperty=30045,
        IsSelectedProperty=30079,LegacyDescriptionProperty=30094,FullDescriptionProperty=30159;
    private const int ButtonControl=50000,EditControl=50004,TabItemControl=50019,DocumentControl=50030;

    internal BrowserMediaSite Read(string key,long revision,string source,string title,Action ready,
        bool readClock,out BrowserPlaybackClock? clock)
    {
        if(_previous!=null&&_previous.Source!=source)_previous=null;
        if(_key!=key||_revision!=revision)
        {
            _key=key;
            _revision=revision;
            _site=BrowserMediaSite.Unknown;
            _retryAt=0;
            _firstProbe=true;
            _clock=null;
        }
        var foreground=Native.GetForegroundWindow();
        var foregroundBrowser=IsBrowserWindow(foreground);
        if(_window!=foreground){_window=foreground;if(foregroundBrowser)_retryAt=0;}
        var now=Environment.TickCount64;
        if(_pending is {} overdue&&now>=overdue.Request.Deadline&&!overdue.Work.IsCompleted)
        {
            // A synchronous automation call can still be unwinding. Its
            // worker stays counted, but a late result cannot become current.
            _pending=null;
            _firstProbe=false;
            _clock=null;
        }
        if(_pending is {} pending&&pending.Work.IsCompleted)
        {
            _pending=null;
            if(pending.Request.Key==key&&pending.Request.Revision==revision)
            {
                _firstProbe=false;
                if(pending.Work.IsCompletedSuccessfully&&pending.Work.Result is {} result&&IsCurrent(result))
                {
                    _site=result.Site;
                    _clock=result.Clock.HasValue?result:null;
                    if(result.Site==BrowserMediaSite.Music)_previous=result;
                    else if(_previous?.Window.Handle==result.Window.Handle)_previous=null;
                }
            }
        }
        if((_site==BrowserMediaSite.Unknown||readClock&&foregroundBrowser)&&_pending==null&&now>=_retryAt&&Volatile.Read(ref _workers)<MaxWorkers)
        {
            _retryAt=now+1800;
            var request=new Request(key,revision,foreground,source,title,now+ProbeBudgetMs,_previous,_firstProbe,readClock);
            Interlocked.Increment(ref _workers);
            var worker=Task.Run(()=>
            {
                try{return Inspect(request);}
                finally{Interlocked.Decrement(ref _workers);}
            });
            _pending=(request,worker);
            _=worker.ContinueWith(completed=>
            {
                if(completed.IsFaulted)App.Log("browser media origin",completed.Exception!);
                if(request.Initial||completed.IsCompletedSuccessfully&&completed.Result!=null)ready();
            },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }
        clock=readClock&&_clock is {Clock:{} reading} sample&&sample.Window.Handle==foreground&&
            IsCurrent(sample)&&DateTimeOffset.UtcNow-reading.Observed<=TimeSpan.FromSeconds(2.4)?reading:null;
        return _site==BrowserMediaSite.Unknown&&_firstProbe&&_pending!=null?BrowserMediaSite.Checking:_site;
    }

    private static bool IsCurrent(Evidence evidence)=>
        Native.IsWindowVisible(evidence.Window.Handle)&&
        GetWindowThreadProcessId(evidence.Window.Handle,out var pid)!=0&&pid==evidence.Window.Pid&&
        evidence.Window.Caption==Caption(evidence.Window.Handle);

    private static Evidence? Inspect(Request request)
    {
        // A media session belongs to a browser, not necessarily its foreground
        // window. Inspect other windows of that browser before attributing audio.
        var windows=new List<BrowserWindow>();
        var processMatches=new Dictionary<uint,bool>();
        var scanComplete=true;
        EnumWindows((candidate,_)=>
        {
            if(Environment.TickCount64>=request.Deadline){scanComplete=false;return false;}
            if(!Native.IsWindowVisible(candidate)||GetWindowThreadProcessId(candidate,out var pid)==0)return true;
            var caption=Caption(candidate);
            if(string.IsNullOrWhiteSpace(caption))return true;
            var windowClass=BrowserWindowClass(candidate);
            if(candidate!=request.Foreground&&windowClass is not ("MozillaWindowClass" or "Chrome_WidgetWin_1")&&
                !BrowserMediaSites.CaptionMatches(request.Title,caption))return true;
            if(!processMatches.TryGetValue(pid,out var matching))
            {
                matching=MatchesProcess(request.Source,pid);
                processMatches[pid]=matching;
            }
            if(!matching)return true;
            if(windows.Count==12){scanComplete=false;return false;}
            windows.Add(new(candidate,pid,caption,windowClass=="MozillaWindowClass"));
            return true;
        },0);

        var evidence=new List<Evidence>(windows.Count);
        foreach(var window in windows.OrderByDescending(item=>BrowserMediaSites.CaptionMatches(request.Title,item.Caption))
            .ThenByDescending(item=>item.Handle==request.Foreground))
        {
            if(Environment.TickCount64>=request.Deadline){scanComplete=false;break;}
            if(InspectWindow(request,window) is {} result&&IsCurrent(result))evidence.Add(result);
            else scanComplete=false;
        }
        var match=BrowserMediaSites.PickWindow(evidence.Select(item=>item.Tabs).ToArray(),scanComplete);
        if(App.FrontendBackend&&Environment.GetEnvironmentVariable("LUMIBAR_TRACE_BROWSER_ORIGIN")=="1")
        {
            var signals=string.Join(";",evidence.Select(item=>
                $"{item.Site},title={item.Tabs.TitleMatches},tabs={item.Tabs.Tabs},audible={item.Tabs.AudibleTabs},"+
                $"selectedAudible={item.Tabs.SelectedAudible},knownTab={item.MusicTab!=null},reused={item.Tabs.VerifiedAudio},complete={item.Tabs.Complete}"));
            App.Trace("browser-origin-probe",$"windows={windows.Count} scanComplete={scanComplete} match={match} [{signals}]");
        }
        if(match>=0)return evidence[match];
        // A committed non-music navigation on the known tab revokes its proof
        // even when there is no match to return for the current track.
        if(evidence.FirstOrDefault(item=>item.Invalidate) is {} invalid)
            return invalid with{Tabs=invalid.Tabs with{Site=BrowserMediaSite.Unknown},Clock=null,MusicTab=null};
        return null;
    }

    private static bool MatchesProcess(string source,uint pid)
    {
        try
        {
            using var process=Process.GetProcessById((int)pid);
            return BrowserApplicationIds.MatchesWindow(source,process.ProcessName,()=>process.MainModule?.FileName);
        }
        catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception){return false;}
    }

    private static bool IsBrowserWindow(nint window)=>
        BrowserWindowClass(window) is "Chrome_WidgetWin_1" or "MozillaWindowClass";

    private static string BrowserWindowClass(nint window)
    {
        var name=new StringBuilder(80);
        return Native.GetClassName(window,name,name.Capacity)!=0?name.ToString():"";
    }

    private static Evidence? InspectWindow(Request request,BrowserWindow window)
    {
        var owned=new HashSet<object>(ReferenceEqualityComparer.Instance);
        BrowserAutomationClient.IElement? Own(BrowserAutomationClient.IElement? element)
        {if(element!=null)owned.Add(element);return element;}
        try
        {
            var titleMatches=BrowserMediaSites.CaptionMatches(request.Title,window.Caption);
            var previousMusic=request.Previous is {} previous&&previous.Site==BrowserMediaSite.Music&&
                previous.Source==request.Source&&previous.Window==window;
            using var automation=new BrowserAutomationClient();
            if(Own(automation.Root(window.Handle)) is not {} root)return null;
            var walker=automation.Walker;
            var pending=new Queue<(BrowserAutomationClient.IElement Element,int Depth,int Tab)>();
            pending.Enqueue((root,0,-1));
            var visited=0;
            var tabs=new List<(bool Selected,bool Audible,BrowserAutomationClient.IElement Element)>();
            var truncated=false;
            var site=BrowserMediaSite.Unknown;
            var addressEditing=false;
            var addressPresent=false;
            BrowserAutomationClient.IElement? document=null;
            var documents=0;
            BrowserAutomationClient.IElement? visibleDocument=null;
            var visibleCount=0;
            while(pending.TryDequeue(out var node)&&visited++<300)
            {
                if(Environment.TickCount64>=request.Deadline)return null;
                var element=node.Element;
                var type=element.GetCurrentPropertyValue(ControlTypeProperty);
                if(type is DocumentControl)
                {
                    document=element;documents++;
                    if(window.Gecko&&element.GetCurrentPropertyValue(OffscreenProperty) is false)
                    {
                        visibleDocument=element;
                        visibleCount++;
                    }
                    continue;
                }
                if(node.Depth>14){truncated=true;continue;}
                var tab=node.Tab;
                if(type is TabItemControl)
                {
                    var selected=element.GetCurrentPropertyValue(IsSelectedProperty) is true;
                    var name=element.GetCurrentPropertyValue(NameProperty) as string;
                    if(selected&&name!=null)titleMatches|=BrowserMediaSites.CaptionMatches(request.Title,name);
                    var audible=BrowserMediaSites.AudioTabLabel(name)||
                        BrowserMediaSites.AudioTabLabel(element.GetCurrentPropertyValue(ItemStatusProperty) as string)||
                        BrowserMediaSites.AudioTabLabel(element.GetCurrentPropertyValue(HelpTextProperty) as string)||
                        BrowserMediaSites.AudioTabLabel(element.GetCurrentPropertyValue(FullDescriptionProperty) as string)||
                        BrowserMediaSites.AudioTabLabel(element.GetCurrentPropertyValue(LegacyDescriptionProperty) as string);
                    tab=tabs.Count;
                    tabs.Add((selected,audible,element));
                }
                else if(type is ButtonControl&&tab>=0&&!tabs[tab].Audible&&
                    BrowserMediaSites.AudioTabButton(element.GetCurrentPropertyValue(NameProperty) as string))
                    tabs[tab]=(tabs[tab].Selected,true,tabs[tab].Element);
                if(type is EditControl&&
                    IsAddressBar(element.GetCurrentPropertyValue(AutomationIdProperty) as string,
                        element.GetCurrentPropertyValue(NameProperty) as string))
                {
                    if(element.GetCurrentPropertyValue(HasKeyboardFocusProperty) is false)
                    {
                        var address=element.GetCurrentPropertyValue(ValueProperty) as string;
                        addressPresent|=!string.IsNullOrWhiteSpace(address);
                        var observed=BrowserMediaSites.FromAddress(address);
                        if(observed!=BrowserMediaSite.Unknown)site=observed;
                    }
                    else addressEditing=true;
                }
                for(var child=Own(walker.GetFirstChildElement(element));child!=null;child=Own(walker.GetNextSiblingElement(child)))
                {
                    if(Environment.TickCount64>=request.Deadline)return null;
                    if(pending.Count>=300){truncated=true;break;}
                    pending.Enqueue((child,node.Depth+1,tab));
                }
            }
            var foreground=window.Handle==request.Foreground&&window.Handle==Native.GetForegroundWindow();
            var complete=!truncated&&visited<=300&&tabs.Count>0;
            // Do not descend into documents during the chrome walk. If Gecko exposes
            // several documents, accept only the single visible one.
            var singleSelectedTab=tabs.Count(tab=>tab.Selected)==1;
            var onlyVisible=window.Gecko&&BrowserMediaSites.UseVisibleDocument(documents,visibleCount);
            if(onlyVisible)document=visibleDocument;
            var uniqueDocument=documents==1||onlyVisible;
            if(window.Gecko&&site==BrowserMediaSite.Unknown&&!addressEditing&&complete&&singleSelectedTab&&
                uniqueDocument&&document!=null)
                site=BrowserMediaSites.FromGeckoDocument(document.GetCurrentPropertyValue(ValueProperty) as string);
            var clock=request.Clock&&foreground&&titleMatches&&complete&&site==BrowserMediaSite.Music&&
                uniqueDocument&&document!=null&&singleSelectedTab&&
                !tabs.Any(tab=>!tab.Selected&&tab.Audible)?ReadClock(document):null;
            var audibleCount=tabs.Count(tab=>tab.Audible);
            var selectedAudible=tabs.Any(tab=>tab.Selected&&tab.Audible);
            var prior=request.Previous;
            var sameWindow=prior!=null&&prior.Source==request.Source&&prior.Window.Handle==window.Handle&&
                prior.Window.Pid==window.Pid;
            var audibleId=audibleCount==1?TabId(tabs.First(t=>t.Audible).Element):null;
            var hiddenGecko=window.Gecko&&site==BrowserMediaSite.Unknown&&
                BrowserMediaSites.MinimizedGeckoPage(window.Gecko,IsIconic(window.Handle),addressEditing,
                    addressPresent,documents,visibleCount);
            var selectedId=singleSelectedTab?(selectedAudible?audibleId:TabId(tabs.First(t=>t.Selected).Element)):null;
            var invalidate=complete&&sameWindow&&prior?.MusicTab is {} known&&selectedId!=null&&
                known.AsSpan().SequenceEqual(selectedId)&&site!=BrowserMediaSite.Music&&
                !addressEditing&&!hiddenGecko&&(addressPresent||window.Gecko&&uniqueDocument);
            var verified=BrowserMediaSites.SameAudibleTab(prior?.MusicTab,audibleId,sameWindow,
                selectedAudible,hiddenGecko,audibleCount,complete&&singleSelectedTab);
            if(verified)
            {
                // A different tab owns the foreground address, title and slider.
                site=BrowserMediaSite.Music;titleMatches=false;clock=null;
            }
            int[]? musicTab=null;
            if(site==BrowserMediaSite.Music&&singleSelectedTab&&complete)
            {
                if(verified||selectedAudible)musicTab=audibleId;
                else if(audibleCount==0&&titleMatches)musicTab=selectedId;
            }
            return new(window,request.Source,new(site,titleMatches,foreground,previousMusic,tabs.Count,
                audibleCount,selectedAudible,complete,verified),clock,musicTab,invalidate);

            static int[]? TabId(BrowserAutomationClient.IElement tab)
            {
                try{return tab.GetCurrentPropertyValue(RuntimeIdProperty) as int[];}
                catch(COMException){return null;}
            }

            BrowserPlaybackClock? ReadClock(BrowserAutomationClient.IElement content)
            {
                BrowserPlaybackClock? sample=null;
                var controls=new Queue<BrowserAutomationClient.IElement>();
                controls.Enqueue(content);
                var inspected=0;
                while(controls.TryDequeue(out var element)&&inspected++<90)
                {
                    if(Environment.TickCount64>=request.Deadline)return null;
                    var type=element.GetCurrentPropertyValue(ControlTypeProperty);
                    if(!ReferenceEquals(content,element)&&type is DocumentControl)continue;
                    if(type is 50015&&element.GetCurrentPropertyValue(NameProperty) is string label&&
                        label.Trim().ToLowerInvariant() is "playback position" or "playback progress" or "time slider" or
                            "seek slider" or "播放进度" or "播放進度" or "播放位置")
                    {
                        var captured=DateTimeOffset.UtcNow;
                        var value=BrowserPlaybackClock.ReadLabel(element.GetCurrentPropertyValue(ValueProperty) as string,captured)
                            ??BrowserPlaybackClock.ReadLabel(element.GetCurrentPropertyValue(FullDescriptionProperty) as string,captured);
                        if(value is {} position)
                        {
                            if(sample.HasValue)return null;
                            sample=position;
                        }
                    }
                    for(var child=Own(walker.GetFirstChildElement(element));child!=null;child=Own(walker.GetNextSiblingElement(child)))
                    {
                        if(Environment.TickCount64>=request.Deadline||controls.Count>=90)return null;
                        controls.Enqueue(child);
                    }
                }
                return controls.Count==0?sample:null;
            }
        }
        catch(Exception ex) when(ex is COMException or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception){}
        finally
        {
            foreach(var item in owned)if(Marshal.IsComObject(item))Marshal.ReleaseComObject(item);
        }
        return null;
    }

    private static bool IsAddressBar(string? id,string? name)=>
        id is "addressEditBox" or "urlbar-input" or "address-and-search-bar"||
        name is "Address and search bar" or "Search or enter address" or "Search with Google or enter address" or
            "地址和搜索栏" or "地址栏和搜索栏" or "地址及搜尋列" or "地址栏" or "输入地址或搜索" or "搜索或输入地址";

    private static string Caption(nint hwnd)
    {
        var text=new StringBuilder(512);
        _=GetWindowText(hwnd,text,text.Capacity);
        return text.ToString();
    }

    [DllImport("user32.dll")]private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")]private static extern bool EnumWindows(Native.EnumProc callback,nint data);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetWindowText(nint hwnd,StringBuilder text,int count);
}
