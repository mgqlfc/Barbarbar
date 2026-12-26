using System.Net.Http;
using System.Text.Json;

namespace LumiBar;

internal sealed class LyricsService
{
    private readonly Dictionary<string,PendingLyricSave> _unsaved=new();
    internal PendingLyricSave? Pending(string? key)=>key==null?null:_unsaved.GetValueOrDefault(key);
    internal void Forget(PendingLyricSave pending)
    {
        if(ReferenceEquals(Pending(pending.Proposed.Key),pending))_unsaved.Remove(pending.Proposed.Key);
    }
    private void RememberFailure(LyricLibraryEntry? expected,LyricLibraryEntry proposed,Exception error)
    {
        App.Log("lyrics save",error);
        if(_unsaved.Count>=4&&!_unsaved.ContainsKey(proposed.Key))_unsaved.Remove(_unsaved.MinBy(pair=>pair.Value.CreatedAt).Key);
        _unsaved[proposed.Key]=new(expected,proposed);
    }

    private readonly LyricSourceAttempts _attempts=new();
    private (string Key,long Epoch,LyricSourceBatch Batch,DateTimeOffset Until)? _noMatch;

    internal LyricLibraryStore Library {get;}=new(Path.Combine(Preferences.DataPath,"lyric-library"));
    internal LibraryArtworkCache Artwork {get;}=new();
    private byte[]? _rememberedCover;
    private string? _rememberedCoverKey;
    private bool _savingCover;

    internal async Task RememberArtwork(Track track)
    {
        if(_savingCover||!track.TimelineVerified||track.Duration<=0||track.Cover is not {Length:>0} bytes||
            track.Kind==PlaybackKind.Video||MediaRules.BrowserLyricsBlocked(track.Source,track.Kind,
                App.Instance.Prefs.StrictBrowserLyrics,track.BrowserSite))return;
        var entry=new LyricLibraryEntry(track.Key,track.Title,track.Artist,track.Album,track.Source,track.Duration,DateTimeOffset.UtcNow);
        var key=LibraryArtworkCache.Key(entry);
        if(_rememberedCoverKey==key&&ReferenceEquals(_rememberedCover,bytes))return;
        _savingCover=true;
        try
        {
            await Task.Run(()=>Artwork.RememberAsync(entry,bytes));
            _rememberedCoverKey=key;_rememberedCover=bytes;
        }
        catch(Exception ex){App.Log("lyric artwork cache",ex);}
        finally{_savingCover=false;}
    }
    private static string CacheFile(string key,bool imported=false,string extension=".lrc")=>
        LyricLibraryStore.CacheFile(Preferences.DataPath,key,imported,extension);

    internal LyricLibraryEntry[] StalePlaceholderSnapshot(IReadOnlySet<string> protectedKeys,string? activeKey)=>
        new LyricLibraryCleanup(Library,Preferences.DataPath).GetSnapshot(protectedKeys,activeKey);

    internal LyricLibraryCleanupResult ClearStalePlaceholders(IReadOnlyList<LyricLibraryEntry> snapshot,
        IReadOnlySet<string> protectedKeys,Func<string?> activeKey,CancellationToken cancellationToken=default)=>
        new LyricLibraryCleanup(Library,Preferences.DataPath).Apply(snapshot,protectedKeys,activeKey,cancellationToken,
            error=>App.Log("lyric library duplicate cleanup",error));

    internal LyricLibraryEntry Observe(Track track)=>Library.Observe(track.Key,track.Title,track.Artist,track.Album,track.Source,track.Duration,
        confirmedBrowserMusic:MediaRules.IsBrowser(track.Source)&&!MediaRules.BrowserLyricsBlocked(track.Source,track.Kind,false,track.BrowserSite),
        timelineVerified:track.TimelineVerified&&double.IsFinite(track.Duration)&&track.Duration>0);

    internal Task<(LyricCandidate[] Items,bool PartialFailure)> SearchCandidates(LyricLibraryEntry track,string keywords,bool online,CancellationToken ct,bool exactRecording=false,bool allowWordTiming=true)=>
        SearchCandidates(track,new LyricSearchTerms(null,null,keywords),online,ct,exactRecording,includeCurrent:false,allowWordTiming:allowWordTiming);

    internal async Task<(LyricCandidate[] Items,bool PartialFailure)> SearchCandidates(
        LyricLibraryEntry track,LyricSearchTerms terms,bool online,CancellationToken ct,bool exactRecording=false,bool includeCurrent=true,bool allowWordTiming=true,
        Action<LyricSourceBatch>? report=null)
    {
        var local=await Task.Run(()=>Candidates(track,terms,includeCurrent,allowWordTiming),ct);
        if(!online)return(local,false);
        try
        {
            var reference=terms.Reference(track);
            var search=SearchCatalog();
            var exact=exactRecording?SearchExact(reference,ct):Task.FromResult<(LyricCandidate? Candidate,bool Failed)>((null,false));
            await Task.WhenAll(search,exact);
            var remote=await search;
            var (recording,exactFailed)=await exact;
            var candidates=LyricMatchScore.BestVersions(reference,
                recording==null?remote.Items:remote.Items.Prepend(recording),allowWordTiming);
            var donors=terms.IsOriginalQuery(track)&&track.HasLyrics&&LyricTranslation.Eligible(track)
                ?candidates.Append(new LyricCandidate(track.Title,track.Artist,track.Album,track.Duration,
                    OnlineLyricCatalog.SourceName(track.Source!)??track.Source!,track.Lines!,SavedKey:track.Adoption?.Key)).ToArray()
                :candidates;
            var withTranslation=candidates.Select(item=>item with{OriginalLines=item.Lines,Lines=LyricTranslation.Fill(reference,item,donors)});
            var ordered=LyricLocalVersions.Rank(track,reference,local.Concat(withTranslation),includeCurrent,allowWordTiming);
            return(ordered,remote.PartialFailure||exactFailed);

            async Task<(LyricCandidate[] Items,bool PartialFailure)> SearchCatalog()
            {
                try{return await OnlineLyricCatalog.Search(track,terms,ct,report:report);}
                catch(HttpRequestException) when(exactRecording){return([],true);}
            }
        }
        catch(HttpRequestException) when(local.Length>0){return(local,true);}
    }

    private static async Task<(LyricCandidate? Candidate,bool Failed)> SearchExact(LyricLibraryEntry track,CancellationToken token)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(9));
        try{return((await OnlineLyricCatalog.FindLrclib(track,budget.Token)).Candidate,false);}
        catch(Exception ex) when(!token.IsCancellationRequested&&ex is (HttpRequestException or JsonException or InvalidDataException or OperationCanceledException))
        {return(null,true);}
    }

    internal async Task<LyricLibraryEntry?> UpgradeOnlineLyrics(string key,bool allowWordTiming,CancellationToken ct,bool preserveTiming=false)
    {
        var entry=Library.Find(key);
        if(entry==null||!LyricTranslation.Eligible(entry))return null;
        var offsetRevision=App.Instance.OffsetRevision(key);
        bool ProtectTiming()=>preserveTiming||App.Instance.OffsetRevision(key)!=offsetRevision||App.Instance.OffsetFor(key)!=0;
        var proposed=entry;
        var catalog=new List<LyricCandidate>();
        try
        {
            for(var pass=0;pass<2;pass++)
            {
                var needed=LyricSourceSearch.Needed(proposed,allowWordTiming,ProtectTiming());
                var plan=_attempts.Plan(entry,needed,DateTimeOffset.UtcNow,
                    LyricSourceSearch.WantsWords(proposed,allowWordTiming,ProtectTiming()));
                if(plan.Sources==0)break;
                if(plan.Delay>TimeSpan.Zero)await Task.Delay(plan.Delay,ct);
                ct.ThrowIfCancellationRequested();
                if(!ReferenceEquals(Library.Find(key),entry))return null;
                var requested=plan.Sources&LyricSourceSearch.Needed(proposed,allowWordTiming,ProtectTiming());
                if(requested==0)break;
                var batch=await OnlineLyricCatalog.Query(entry,default,requested,ct,retryAlias:plan.Alias);
                ct.ThrowIfCancellationRequested();
                if(!ReferenceEquals(Library.Find(key),entry))return null;
                _attempts.Record(entry,batch,DateTimeOffset.UtcNow,allowWordTiming&&!ProtectTiming());
                catalog.AddRange(batch.Items);
                proposed=LyricSourceSearch.Enrich(entry,catalog.ToArray(),batch.PartialFailure,allowWordTiming,ProtectTiming());
                if(!batch.PartialFailure)break;
            }
            // A change during the retry delay also protects the original timeline.
            if(ProtectTiming()&&catalog.Count>0)
                proposed=LyricSourceSearch.Enrich(entry,catalog.ToArray(),true,allowWordTiming,preserveTiming:true);
            var changed=!ReferenceEquals(proposed.Lines,entry.Lines)&&!proposed.Lines!.SequenceEqual(entry.Lines!);
            if(!changed&&proposed.AutomaticMatchRevision==entry.AutomaticMatchRevision)return null;
            ct.ThrowIfCancellationRequested();
            try
            {
                var committed=Library.Replace(entry,proposed);
                return changed?committed:null;
            }
            catch(Exception ex) when(changed&&!ct.IsCancellationRequested&&ex is (IOException or UnauthorizedAccessException or InvalidDataException))
            {
                RememberFailure(entry,proposed,ex);
                return proposed;
            }
        }
        catch(Exception ex) when(!ct.IsCancellationRequested&&ex is
            (HttpRequestException or InvalidOperationException or OperationCanceledException or JsonException or InvalidDataException or IOException or UnauthorizedAccessException))
        {
            App.Trace("lyrics","optional lyric enrichment unavailable");
            return null;
        }
    }

    internal static LyricCandidate ApplyWordPreference(LyricCandidate item,bool allowWordTiming)=>
        LyricSourceSearch.ApplyWordPreference(item,allowWordTiming);

    internal static string LyricStatus(LyricCandidate item)=>LyricSourceSearch.Status(item);

    public async Task<(List<LyricLine> lines,string status)> Get(Track track,CancellationToken ct,bool allowOnline=true,bool browserBlocked=false,bool allowWordTiming=true,
        Action<List<LyricLine>,string>? onPreview=null)
    {
        browserBlocked|=MediaRules.BrowserLyricsBlocked(track.Source,track.Kind,false,track.BrowserSite);
        var video=track.Kind==PlaybackKind.Video||track.BrowserSite==BrowserMediaSite.Video;
        LyricLibraryEntry? entry=null;
        Exception? observationFailure=null;
        try
        {
            entry=Library.Find(track.Key);
            if(!video&&!string.IsNullOrWhiteSpace(track.Artist)&&
                MediaRules.CanObserveLyrics(track.Duration,track.Kind,browserBlocked,track.TimelineVerified)&&
                (entry==null||entry is {HasLyrics:false,Deleted:false,TimelineVerified:false,ExplicitlyManaged:false,MatchEpoch:0}||
                    MediaRules.IsBrowser(track.Source)&&!entry.ConfirmedBrowserMusic))
                entry=Observe(track);
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException){observationFailure=ex;App.Log("lyrics library",ex);}
        if(video||browserBlocked)
        {
            if(entry is {ExplicitlyManaged:true,Deleted:false,HasLyrics:true,Instrumental:false})
                return(entry.Lines!.ToList(),entry.Source??"本地歌词");
            return([],video?"当前是视频，提供播放控制":track.BrowserSite==BrowserMediaSite.Checking?
                "正在确认发声标签页的音乐网站…":"暂时无法确认音乐网站，切回播放音乐的标签页后会重试");
        }
        if(Pending(track.Key) is {} pending)
        {
            if(pending.CanResume(entry))
            {
                if(track.TimelineVerified)return(pending.Proposed.Lines!.ToList(),pending.Proposed.Source!);
            }
            else if(entry!=null)Forget(pending);
        }
        if(entry is {Deleted:true})return([],"暂无歌词，可导入 LRC 或 TTML");
        if(entry is {Instrumental:true})return([],"纯音乐，静静听一会儿");
        if(entry is {HasLyrics:true})return(entry.Lines!.ToList(),entry.Source??"本地歌词");
        if(entry?.ExplicitlyManaged==true)return([],"已锁定歌词，可手动选择来源");
        var legacyCutoff=entry?.LegacyCutoff.UtcDateTime??DateTime.MinValue;
        void Preview(LyricCandidate candidate)
        {
            if(ct.IsCancellationRequested||!ReferenceEquals(Library.Find(track.Key),entry))return;
            onPreview?.Invoke(candidate.Lines.ToList(),LyricStatus(candidate));
        }
        var result=await Resolve(track,ct,allowOnline,allowWordTiming,legacyCutoff,entry?.ExcludedLyrics,
            entry?.MatchEpoch??0,onPreview!=null&&track.TimelineVerified?Preview:null);
        ct.ThrowIfCancellationRequested();
        var response=(result.lines,result.status);
        // A recovered clock can drive the current view and a verified online
        // match. It alone does not establish a durable recording identity.
        if(result.lines.Count==0||!track.TimelineVerified)return response;
        LyricLibraryEntry WithLyrics(LyricLibraryEntry basis)=>basis with
        {
            Lines=result.lines.ToArray(),Source=result.status,Adoption=result.adoption,
            AutomaticMatchRevision=result.matched?LyricMatchScore.AutomaticMatchRevision:basis.AutomaticMatchRevision
        };
        if(entry==null)
        {
            if(observationFailure!=null&&track.Duration>0&&!string.IsNullOrWhiteSpace(track.Artist))
                RememberFailure(null,WithLyrics(new(track.Key,track.Title,track.Artist,track.Album,track.Source,
                    track.Duration,DateTimeOffset.UtcNow,ConfirmedBrowserMusic:MediaRules.IsBrowser(track.Source),TimelineVerified:true)),observationFailure);
            return response;
        }
        try
        {
            var latest=LyricMatchCommit.Save(Library,entry,result.lines.ToArray(),result.status,result.matched,ct,result.adoption);
            if(latest is {Deleted:true})return([],"暂无歌词，可导入 LRC 或 TTML");
            if(latest is {Instrumental:true})return([],"纯音乐，静静听一会儿");
            if(latest is {HasLyrics:true})return(latest.Lines!.ToList(),latest.Source??"本地歌词");
            if(latest?.ExplicitlyManaged==true)return([],"已锁定歌词，可手动选择来源");
            if(latest!=null&&latest.MatchEpoch!=entry.MatchEpoch)return([],"歌词已清空，可重新匹配或手动导入");
        }
        catch(LyricLibraryConflictException ex){App.Log("lyrics library",ex);}
        catch(Exception ex) when(!ct.IsCancellationRequested&&ex is (IOException or InvalidDataException or UnauthorizedAccessException))
        {RememberFailure(entry,WithLyrics(entry),ex);}
        return response;
    }

    private async Task<(List<LyricLine> lines,string status,bool matched,LyricAdoption? adoption)> Resolve(Track track,CancellationToken ct,
        bool allowOnline,bool allowWordTiming,DateTime legacyCutoff,string[]? excluded,long epoch,Action<LyricCandidate>? preview)
    {
        var file=CacheFile(track.Key);
        var imported=CacheFile(track.Key,true);
        var ttml=CacheFile(track.Key,true,".ttml");
        var imports=new List<(string Path,bool Ttml,string Source)>
        {
            (ttml,true,"本地 TTML 歌词"),(imported,false,"本地 LRC 歌词")
        };
        DateTime Stamp(string path)
        {
            try{return File.GetLastWriteTimeUtc(path);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return DateTime.MinValue;}
        }
        foreach(var entry in imports.OrderByDescending(item=>Stamp(item.Path)).Append((Path:file,Ttml:false,Source:"LRCLIB 歌词 · 缓存")))
        {
            try
            {
                if(!File.Exists(entry.Path)||Stamp(entry.Path)<legacyCutoff||new FileInfo(entry.Path).Length>1024*1024)continue;
                var parsed=LyricDocument.Parse(await File.ReadAllTextAsync(entry.Path,ct),entry.Ttml);
                if(parsed.Count>0&&(excluded==null||!excluded.Contains(LyricDecisions.Key(new(track.Title,track.Artist,track.Album,track.Duration,entry.Source,parsed.ToArray())))))
                    return(parsed,entry.Source,false,null);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
            {App.Log("local lyrics",ex);}
        }
        var metadata=new LyricLibraryEntry(track.Key,track.Title,track.Artist,track.Album,track.Source,track.Duration,DateTimeOffset.UtcNow,MatchEpoch:epoch,ExcludedLyrics:excluded);
        if(track.Duration<=0||!double.IsFinite(track.Duration))
        {
            // Display exact recording text as a preview until the player has a reliable
            // timeline. This path is read-only and never creates a guessed recording.
            if(legacyCutoff!=DateTime.MinValue||string.IsNullOrWhiteSpace(track.Title)||
                string.IsNullOrWhiteSpace(track.Artist)||string.IsNullOrWhiteSpace(track.Album))
                return([],allowOnline?AwaitingDuration:"自动匹配已关闭，可手动导入 LRC / TTML",false,null);
            var exact=await Task.Run(()=>LyricLibraryStore.PreviewRecordings(metadata,Library.List(includeDeleted:true)),ct);
            ct.ThrowIfCancellationRequested();
            if(exact is [{Deleted:false,Instrumental:false,HasLyrics:true} cached]&&ReferenceEquals(Library.Find(cached.Key),cached))
                return(LyricMatchScore.WithoutTiming(cached.Lines!),"文本预览 · "+(cached.Source??"本地歌词"),false,null);
            if(exact is [{Instrumental:true,Deleted:false}])return([],"纯音乐，静静听一会儿",false,null);
            if(exact is [{Deleted:true}])return([],"暂无歌词，可导入 LRC 或 TTML",false,null);
            if(exact.Length!=0||!allowOnline)
                return([],allowOnline?AwaitingDuration:"自动匹配已关闭，可手动导入 LRC / TTML",false,null);
            try
            {
                var (candidates,_)=await OnlineLyricCatalog.Search(metadata,default(LyricSearchTerms),ct);
                if(LyricMatchScore.PickTextPreview(metadata,candidates) is {} textPreview)
                    return(LyricMatchScore.WithoutTiming(textPreview.Lines),"文本预览 · "+textPreview.Source,false,null);
            }
            catch(Exception ex) when(!ct.IsCancellationRequested&&ex is
                (HttpRequestException or OperationCanceledException or JsonException or InvalidDataException))
            {App.Trace("lyrics","text preview source unavailable");}
            return([],AwaitingDuration,false,null);
        }
        if(!allowOnline)return([],"自动匹配已关闭，可手动导入 LRC / TTML",false,null);
        var revision=App.Instance.OffsetRevision(track.Key);
        var protect=App.Instance.OffsetFor(track.Key)!=0;
        LyricCandidate? first=null;
        void Show(LyricCandidate candidate)
        {
            first=candidate;
            preview?.Invoke(candidate);
        }
        var previous=_noMatch is {} pending&&pending.Key==track.Key&&pending.Epoch==epoch&&
            pending.Until>DateTimeOffset.UtcNow?pending.Batch:null;
        _noMatch=null;
        var batch=await OnlineLyricCatalog.Query(metadata,default,previous?.Failed??LyricSource.All,ct,
            preview==null?null:Show,retryAlias:previous?.Alias,allowWordTiming:allowWordTiming);
        ct.ThrowIfCancellationRequested();
        if(previous!=null)
            batch=batch with{Requested=LyricSource.All,Items=previous.Items.Concat(batch.Items).ToArray(),
                Instrumental=previous.Instrumental||batch.Instrumental,Mismatch=previous.Mismatch||batch.Mismatch};
        var (winner,status)=SelectOnline(metadata,allowWordTiming,batch,keepExisting:false);
        var preserve=first!=null&&(protect||App.Instance.OffsetRevision(track.Key)!=revision||App.Instance.OffsetFor(track.Key)!=0);
        if(first!=null&&preserve)
        {
            winner=first with{Lines=LyricTranslation.Fill(metadata,first,batch.Items,preserveLineBoundaries:true)};
            status=LyricStatus(winner);
        }
        if(winner!=null)
        {
            if(previous!=null)_attempts.Record(metadata,previous,DateTimeOffset.UtcNow,allowWordTiming&&!preserve);
            _attempts.Record(metadata,batch,DateTimeOffset.UtcNow,allowWordTiming&&!preserve);
        }
        else if(previous==null&&status==SourcesTemporarilyUnavailable)
            _noMatch=(track.Key,epoch,batch,DateTimeOffset.UtcNow+TimeSpan.FromSeconds(15));
        return(winner?.Lines.ToList()??[],status,winner!=null,winner==null?null:LyricAdoption.Capture(metadata,winner));
    }

    internal const string AwaitingDuration="暂未确认歌曲时长，恢复后会自动匹配歌词";
    internal const string LoadFailure="歌词暂时无法加载";
    internal const string SourcesTemporarilyUnavailable="部分歌词来源暂未响应，可重试或导入 LRC / TTML";

    internal static async Task<(LyricCandidate? Winner,string Status)> MatchOnline(
        LyricLibraryEntry metadata,bool allowWordTiming,CancellationToken ct,bool keepExisting=false)
    {
        var batch=await OnlineLyricCatalog.Query(metadata,default,LyricSource.All,ct);
        return SelectOnline(metadata,allowWordTiming,batch,keepExisting);
    }

    private static (LyricCandidate? Winner,string Status) SelectOnline(LyricLibraryEntry metadata,
        bool allowWordTiming,LyricSourceBatch batch,bool keepExisting)
    {
        var distinct=LyricMatchScore.BestVersions(metadata,batch.Items,allowWordTiming);
        var cached=keepExisting&&metadata.Lines is {Length:>0} previous
            ?new LyricCandidate(metadata.Title,metadata.Artist,metadata.Album,metadata.Duration,
                OnlineLyricCatalog.SourceName(metadata.Source??"")??"LRCLIB",previous,SavedKey:metadata.Adoption?.Key)
            :null;
        var donors=cached==null?distinct:distinct.Append(cached).ToArray();
        var enriched=distinct.Select(item=>item with{Lines=LyricTranslation.Fill(metadata,item,donors)});
        if(batch.Instrumental)enriched=enriched.Where(item=>LyricMatchScore.Compare(metadata,item).Percent>=95);
        var winner=keepExisting
            ?LyricMatchScore.SelectBest(metadata,enriched.ToArray(),allowWordTiming)
            :LyricMatchScore.PickAutomatic(metadata,enriched,allowWordTiming);
        if(winner!=null)
        {
            winner=ApplyWordPreference(winner,allowWordTiming);
            if(allowWordTiming&&winner.Lines.Any(LyricMatchScore.HasWordTiming))
                winner=winner with{Lines=LyricTranslation.FillWordTiming(metadata,winner,donors)};
            return(winner,LyricStatus(winner));
        }
        var status=keepExisting&&metadata.HasLyrics&&distinct.Any(item=>LyricMatchScore.Compare(metadata,item).Automatic)
            ?"没有找到综合评分更高的歌词，继续使用当前版本":
            batch.Instrumental?"纯音乐，静静听一会儿":
            batch.PartialFailure?SourcesTemporarilyUnavailable:
            batch.Mismatch?"歌词版本不匹配，可导入正确的 LRC / TTML":
            "暂时没有匹配的歌词，可导入 LRC / TTML";
        return(null,status);
    }
    internal Task<LyricLibraryEntry> Import(Track track,string text,bool ttml)=>Task.Run(()=>
    {
        List<LyricLine> lines;
        try{lines=LyricDocument.Parse(text,ttml);}
        catch(Exception ex) when(ex is InvalidDataException or System.Xml.XmlException){throw new InvalidOperationException(ex.Message,ex);}
        var source=ttml?"本地 TTML 歌词":"本地 LRC 歌词";
        var entry=Observe(track);
        LyricLibraryEntry Store(LyricLibraryEntry current)=>
            Library.Replace(current,current with{Lines=lines.ToArray(),Adoption=null,Source=source,Locked=true,Instrumental=false,
                Deleted=false,ManualSource=true,AutomaticMatchingRestored=false});
        try{return Store(entry);}
        catch(InvalidOperationException)
        {
            var latest=Library.Find(track.Key);
            if(latest==null||latest.Locked&&!ReferenceEquals(latest,entry))throw;
            return Store(latest);
        }
    });

    internal LyricCandidate[] Candidates(LyricLibraryEntry track,LyricSearchTerms search,bool includeCurrent=true,bool allowWordTiming=true)
    {
        var candidates=new List<LyricCandidate>();
        foreach(var (path,ttml,source) in new[]
        {
            (CacheFile(track.Key,true,".ttml"),true,"本地 TTML 歌词"),
            (CacheFile(track.Key,true),false,"本地 LRC 歌词"),
            (CacheFile(track.Key),false,"LRCLIB 歌词 · 缓存")
        })
        {
            try
            {
                if(!File.Exists(path)||File.GetLastWriteTimeUtc(path)<track.LegacyCutoff.UtcDateTime||
                    new FileInfo(path).Length>1024*1024)continue;
                var lines=LyricDocument.Parse(File.ReadAllText(path),ttml);
                candidates.Add(new(track.Title,track.Artist,track.Album,track.Duration,source,lines.ToArray()));
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException){App.Log("lyrics candidate",ex);}
        }
        var reference=search.Reference(track);
        var terms=search.Query.Split((char[]?)null,StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        foreach(var entry in Library.List())
        {
            if(entry.Key==track.Key||!entry.HasLyrics||entry.Instrumental)continue;
            if(terms.Length>0&&!terms.All(word=>($"{entry.Title} {entry.Artist} {entry.Album}").Contains(word,StringComparison.CurrentCultureIgnoreCase)))continue;
            var candidate=new LyricCandidate(entry.Title,entry.Artist,entry.Album,entry.Duration,entry.Source??"本地歌词",entry.Lines!,SavedKey:entry.Adoption?.Key);
            if(terms.Length==0&&LyricMatchScore.Compare(reference,candidate).Percent<65)continue;
            candidates.Add(candidate);
        }
        return LyricLocalVersions.Rank(track,reference,candidates,includeCurrent,allowWordTiming);
    }

    internal LyricLibraryEntry Clear(LyricLibraryEntry entry,bool forRescan=false)
    {
        void RemoveCaches()=>LyricLibraryStore.RemoveCaches(ex=>App.Log("lyric cache cleanup",ex),
            CacheFile(entry.Key,true,".ttml"),CacheFile(entry.Key,true),CacheFile(entry.Key));

        return forRescan?Library.ClearForRescan(entry,RemoveCaches):Library.Delete(entry,RemoveCaches);
    }
}
