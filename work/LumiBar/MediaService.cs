using Windows.Media.Control;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace LumiBar;
internal record PlaybackCapabilities(bool Toggle,bool Previous,bool Next,bool Seek,bool Shuffle=false,bool Repeat=false);
internal readonly record struct MediaCommandTarget(GlobalSystemMediaTransportControlsSession Session,string TrackKey);
internal record Track(string Title,string Artist,string Album,string Source,bool Playing,double Position,double Duration,byte[]? Cover,Color Accent,string Key,PlaybackCapabilities? Controls=null,bool? ShuffleEnabled=null,string? RepeatMode=null,Color? SecondaryAccent=null,long PositionStamp=0,double PlaybackRate=1,PlaybackKind Kind=PlaybackKind.Unknown,BrowserMediaSite BrowserSite=BrowserMediaSite.Unknown,bool TimelineVerified=true)
{
    // Survives missing/recovered clocks, but never a player or recording change.
    internal DateTimeOffset SessionStart {get;init;}=DateTimeOffset.UtcNow;
    internal bool BeganWithoutClock {get;init;}
    internal double LivePosition=>Playing&&PositionStamp!=0&&Duration>0
        ?Math.Clamp(Position+System.Diagnostics.Stopwatch.GetElapsedTime(PositionStamp).TotalSeconds*PlaybackRate,0,Duration):Position;
}
internal sealed class MediaService : IDisposable
{
    private sealed record ArtworkImage(byte[] Bytes,byte[] Pixels,Color Primary,Color Secondary,bool CatalogVerified=false);
    private static readonly (Color Primary,Color Secondary) NeutralArtwork=ArtworkColors([]);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> _playerNames=new();
    internal string PlayerName(string? source)
    {
        if(string.IsNullOrWhiteSpace(source))return "播放器";
        if(_playerNames.TryGetValue(source,out var cached))return cached;
        var fallback=MediaLabels.Player(source,null);
        if(_playerNames.TryAdd(source,fallback))_=Task.Run(()=>
        {
            string? display=null;
            try{display=Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(source)?.DisplayInfo.DisplayName;}
            catch(Exception ex) when(ex is ArgumentException or System.Runtime.InteropServices.COMException or FileNotFoundException or InvalidOperationException or UnauthorizedAccessException){}
            if(_transportClosed)return;
            var name=MediaLabels.Player(source,display);
            if(name==fallback)return;
            _playerNames[source]=name;Changed?.Invoke();
        });
        return _playerNames[source];
    }
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private long _managerRetryAt;
    internal event Action? Changed;
    internal GlobalSystemMediaTransportControlsSession? Session;
    private readonly Dictionary<string,ArtworkImage> _artworkCache=[];
    private CancellationTokenSource? _artworkCts;private long _changeAt;
    private int _artworkAttempts;
    private bool _artworkNeedsRefresh;
    private long _retryArtworkAt,_artworkNotification,_coverEventVersion;
    private ArtworkImage? _previousTrackArtwork;
    private CancellationTokenSource? _catalogArtworkCts;
    private byte[]? _ambiguousArtworkPixels;
    private string? _catalogArtworkKey;
    private readonly SemaphoreSlim _transport=new(1,1);
    private readonly object _transportState=new();
    private CancellationTokenSource? _seekCts;
    private volatile bool _transportClosed;
    private int _transportUsers;
    private Track? _lastReported;
    private long _lastMetadataAt;
    private long? _browserTitleChangedAt;
    private readonly MediaTimelineIdentity _timelineIdentity=new();
    private MediaTimelineStatus? _lastTimelineStatus;
    private bool _awaitingBrowserTrack;
    internal bool IsTimelineSettling=>_timelineIdentity.ShouldRetrySoon(Environment.TickCount64)||
        _awaitingBrowserTrack&&MediaRules.WithinMediaMetadataGrace(Environment.TickCount64,_lastMetadataAt);
    private readonly BrowserOriginProbe _browserOrigin=new();
    private readonly BrowserOriginProbe _competingBrowser=new();
    private long _browserOriginRevision;
    private string _coverKey="";private ArtworkImage? _currentArtwork;
    public async Task<Track?> Read()
    {
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(3));
        if(_transportClosed)return null;
        try{return await ReadCore(budget.Token);}
        catch(Exception ex) when(SessionUnavailable(ex)||ex is OperationCanceledException)
        {
            ResetManager();
            _managerRetryAt=Environment.TickCount64+1000;
            if(!_transportClosed)App.Log("media session manager",ex);
            return null;
        }
    }

    private async Task<Track?> ReadCore(CancellationToken budget)
    {
        if(_manager==null)
        {
            if(Environment.TickCount64<_managerRetryAt)return null;
            var manager=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(budget);
            if(_transportClosed)return null;
            _manager=manager;
            if(_manager==null)return null;
            _manager.SessionsChanged+=OnChanged;_manager.CurrentSessionChanged+=OnChanged;
        }
        var managerInUse=_manager;
        var current=managerInUse.GetCurrentSession();
        var previous=Session;
        GlobalSystemMediaTransportControlsSessionPlaybackStatus? previousPlayback=null;
        var candidates=new List<(GlobalSystemMediaTransportControlsSession Session,bool Playing)>();
        foreach(var candidate in managerInUse.GetSessions())
        {
            if(candidate==null)continue;
            try
            {
                var state=candidate.GetPlaybackInfo();
                if(state!=null)
                {
                    candidates.Add((candidate,state.PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing));
                    if(candidate==previous)previousPlayback=state.PlaybackStatus;
                }
            }
            catch(Exception ex) when(SessionUnavailable(ex)){if(candidate==current&&IsDisconnected(ex))throw;}
        }
        var readAt=System.Diagnostics.Stopwatch.GetTimestamp();
        GlobalSystemMediaTransportControlsSessionMediaProperties? props=null;
        GlobalSystemMediaTransportControlsSessionPlaybackInfo? play=null;
        var reported=0d;
        var raw=-1d;
        var updated=default(DateTimeOffset);
        var artworkReadVersion=0L;
        GlobalSystemMediaTransportControlsSession? session=null;
        string source="";
        // Keep the web candidate available if the music session disappears during its metadata read.
        var preferPrevious=false;
        var verifiedChallengerKey="";
        while(candidates.Count>0&&!budget.IsCancellationRequested)
        {
            var index=preferPrevious?candidates.FindIndex(item=>item.Session==previous):-1;
            preferPrevious=false;
            if(index<0)index=MediaRules.Select(candidates.Select(item=>(item.Playing,item.Session==current,item.Session==previous)).ToArray());
            var candidate=candidates[index].Session;
            candidates.RemoveAt(index);
            try
            {
                using var probe=CancellationTokenSource.CreateLinkedTokenSource(budget);
                probe.CancelAfter(TimeSpan.FromMilliseconds(1250));
                var metadataVersion=Interlocked.Read(ref _artworkNotification);
                var initial=await candidate.TryGetMediaPropertiesAsync().AsTask(probe.Token);
                if(_transportClosed||!ReferenceEquals(_manager,managerInUse))return null;
                if(string.IsNullOrWhiteSpace(initial?.Title))continue;
                var playback=candidate.GetPlaybackInfo();
                if(playback?.Controls==null)continue;
                var candidateSource=candidate.SourceAppUserModelId??"";
                if(candidate!=previous&&_lastReported is {} prior&&
                    previousPlayback is (GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)&&
                    candidates.Any(item=>item.Session==previous)&&MediaRules.IsBrowser(candidateSource))
                {
                    var webKind=MediaRules.Classify(initial.PlaybackType?.ToString());
                    var webSite=BrowserMediaSites.FromMetadata(initial.Subtitle,initial.Artist,initial.AlbumTitle,initial.AlbumArtist);
                    var webKey=MediaRules.TrackKey(candidateSource,initial.Title,initial.Artist??"",initial.AlbumTitle??"",0);
                    if(webKind!=PlaybackKind.Video&&webSite is (BrowserMediaSite.Unknown or BrowserMediaSite.MusicServiceLabel))
                    {
                        var proof=_competingBrowser.Read(webKey,Interlocked.Read(ref _browserOriginRevision),candidateSource,initial.Title,
                            ()=>OnChanged(this,EventArgs.Empty),false,out _);
                        if(proof is BrowserMediaSite.Music or BrowserMediaSite.Video)webSite=proof;
                    }
                    if(MediaRules.PreserveMusic(prior.Source,prior.Kind,prior.BrowserSite,webKind,webSite,App.Instance.Prefs.StrictBrowserLyrics))
                    {
                        candidates.Add((candidate,playback.PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing));
                        preferPrevious=true;
                        continue;
                    }
                    if(webSite==BrowserMediaSite.Music)verifiedChallengerKey=webKey;
                }
                (reported,raw,updated)=(0,-1,default);
                try
                {
                    if(candidate.GetTimelineProperties() is {} timeline)
                    {
                        var start=timeline.StartTime;
                        (reported,raw,updated)=((timeline.EndTime-start).TotalSeconds,
                            (timeline.Position-start).TotalSeconds,timeline.LastUpdatedTime);
                    }
                }
                catch(Exception ex) when(SessionUnavailable(ex)&&!IsDisconnected(ex))
                {
                    // Metadata and transport controls remain usable if only the clock failed.
                    (reported,raw,updated)=(0,-1,default);
                }
                source=candidate.SourceAppUserModelId??"";
                artworkReadVersion=metadataVersion;
                props=initial;
                play=playback;
                session=candidate;
                break;
            }
            catch(Exception ex) when(SessionUnavailable(ex)||ex is OperationCanceledException)
            {if(candidate==current&&IsDisconnected(ex))throw;}
        }
        if(_transportClosed)return null;
        if(session==null&&_lastReported is {} lastKnown&&
            previousPlayback is GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing or
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused&&
            MediaRules.WithinMediaMetadataGrace(Environment.TickCount64,_lastMetadataAt))
        {
            // Briefly retain the last title while the same connected player omits it.
            return _lastReported=lastKnown with
            {
                Playing=previousPlayback==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                Position=lastKnown.LivePosition,PositionStamp=System.Diagnostics.Stopwatch.GetTimestamp()
            };
        }
        if(_lastReported is {} lastBrowser&&previous!=session&&
            BrowserMediaSites.AwaitBrowserTrack(lastBrowser.Source,source,
                play?.PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                Environment.TickCount64,_lastMetadataAt))
        {
            _awaitingBrowserTrack=true;
            // Wait only for the existing metadata grace period. Never advance
            // a disconnected clock or disregard a real playing challenger.
            return _lastReported=lastBrowser with{Playing=false,Position=lastBrowser.LivePosition,
                PositionStamp=System.Diagnostics.Stopwatch.GetTimestamp()};
        }
        SelectSession(session);
        if(session==null||props==null||play==null)
        {
            var artwork=_artworkCts;_artworkCts=null;artwork?.Cancel();
            ResetArtworkConfirmation();
            _coverKey="";_currentArtwork=null;_previousTrackArtwork=null;_lastReported=null;_artworkNeedsRefresh=false;
            _timelineIdentity.Reset();
            _lastTimelineStatus=null;
            return null;
        }
        _lastMetadataAt=Environment.TickCount64;
        var title=props.Title;
        var artist=props.Artist??"";
        var album=props.AlbumTitle??"";
        if(previous==session&&_lastReported is {} previousTrack&&previousTrack.Source==source&&previousTrack.Title==title&&
            MediaRules.CanRetainMediaFields(previousTrack.Duration,reported))
            (artist,album)=MediaRules.CompleteMetadata(artist,album,previousTrack.Artist,previousTrack.Album);
        var retained=previous==session&&_lastReported is {} last&&last.Source==source&&
            last.Title==title&&last.Artist==artist&&last.Album==album?last:null;
        var playing=play.PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        var rate=play.PlaybackRate is {} reportedRate&&double.IsFinite(reportedRate)?Math.Clamp(reportedRate,.1,4):1;
        var coverKey=MediaRules.TrackKey(source,title,artist,album,0);
        var kind=MediaRules.Classify(props.PlaybackType?.ToString());
        var site=BrowserMediaSite.Unknown;
        var browserSource=MediaRules.IsBrowser(source);
        if(browserSource)
        {
            site=BrowserMediaSites.FromMetadata(props.Subtitle,props.Artist,props.AlbumTitle,props.AlbumArtist);
            var video=kind==PlaybackKind.Video||site==BrowserMediaSite.Video;
            if(video)_browserOrigin.Reset();
            var readClock=App.Instance.Prefs.BrowserPlaybackFallback&&!video&&
                (reported<=0||raw<0||updated.Year<2000||DateTimeOffset.UtcNow-updated>TimeSpan.FromSeconds(5));
            if((site is BrowserMediaSite.Unknown or BrowserMediaSite.MusicServiceLabel)&&kind!=PlaybackKind.Video||readClock)
            {
                var observed=_browserOrigin.Read(coverKey,Interlocked.Read(ref _browserOriginRevision),source,title,
                    ()=>OnChanged(this,EventArgs.Empty),readClock,out var clock);
                if(observed is BrowserMediaSite.Music or BrowserMediaSite.Video||site==BrowserMediaSite.Unknown)site=observed;
                if(observed==BrowserMediaSite.Music&&clock is {} browser&&
                    (reported<=0||Math.Abs(reported-browser.Duration)<=1.05))
                {
                    if(reported<=0)reported=browser.Duration;
                    raw=Math.Min(browser.Position,reported);
                    updated=browser.Observed;
                    if(!_timelineIdentity.IsVerified)App.Trace("browser-clock","verified music slider supplied a missing media clock");
                }
            }
            if(coverKey==verifiedChallengerKey&&site!=BrowserMediaSite.Video)site=BrowserMediaSite.Music;
            if(site==BrowserMediaSite.Video)kind=PlaybackKind.Video;
            else if((site is BrowserMediaSite.Music or BrowserMediaSite.MusicServiceLabel)&&kind==PlaybackKind.Unknown)kind=PlaybackKind.Music;
        }
        var now=Environment.TickCount64;
        if(!browserSource||previous!=session||_lastReported?.Source!=source||kind==PlaybackKind.Video)
            _browserTitleChangedAt=null;
        else if(_lastReported.Title!=title)
            _browserTitleChangedAt=now;
        var recentBrowserSong=site==BrowserMediaSite.Music&&kind==PlaybackKind.Music&&
            _browserTitleChangedAt is {} changedAt&&now-changedAt<=2500;
        var identity=_timelineIdentity.Read(previous==session,retained!=null,new(reported,raw,updated,playing,rate),now,recentBrowserSong);
        var duration=identity.Duration;
        if(retained==null||_lastTimelineStatus!=identity.Status)
        {
            App.Trace("media-timeline",$"{identity.Status} reported={reported:F3}s accepted={duration:F3}s");
            _lastTimelineStatus=identity.Status;
        }
        var key=MediaRules.TrackKey(source,title,artist,album,duration);
        var artworkEvent=Interlocked.Read(ref _artworkNotification);
        if(coverKey!=_coverKey){
            var previousLoad=_artworkCts;_artworkCts=null;previousLoad?.Cancel();
            ResetArtworkConfirmation();
            var lastTrack=_lastReported;
            var sameSource=lastTrack?.Source==source;
            var albumKnown=!string.IsNullOrWhiteSpace(album);
            var sameAlbum=sameSource&&lastTrack!=null&&!string.IsNullOrWhiteSpace(artist)&&lastTrack.Artist==artist&&
                albumKnown&&StringComparer.OrdinalIgnoreCase.Equals(lastTrack.Album,album);
            var sameRecording=sameSource&&lastTrack!=null&&lastTrack.Title==title&&
                (lastTrack.Artist==artist||string.IsNullOrWhiteSpace(artist)||string.IsNullOrWhiteSpace(lastTrack.Artist))&&
                (!albumKnown||string.IsNullOrWhiteSpace(lastTrack.Album)||sameAlbum)&&
                MediaRules.CanRetainMediaFields(lastTrack.Duration,reported);
            var canReuse=sameAlbum||browserSource&&sameRecording;
            if(lastTrack!=null&&MediaRules.GuardPreviousArtwork(browserSource,canReuse,lastTrack.Album,album))
                _previousTrackArtwork=_currentArtwork??_previousTrackArtwork;
            else if(!sameRecording)
                _previousTrackArtwork=null;
            _coverKey=coverKey;_coverEventVersion=artworkEvent;_artworkAttempts=0;_retryArtworkAt=0;
            if(_artworkCache.TryGetValue(coverKey,out var cached)&&!cached.CatalogVerified&&MatchesPreviousArtwork(cached,browserSource))
            {
                _artworkCache.Remove(coverKey);
                cached=null;
            }
            _artworkNeedsRefresh=browserSource||cached==null;
            _currentArtwork=cached??(canReuse?_currentArtwork:null);
            App.Trace("media-latency",$"metadata read={System.Diagnostics.Stopwatch.GetElapsedTime(readAt).TotalMilliseconds:F1}ms event={(_changeAt==0?-1:System.Diagnostics.Stopwatch.GetElapsedTime(_changeAt).TotalMilliseconds):F1}ms");
        }
        if(_coverEventVersion!=artworkEvent)
        {
            _coverEventVersion=artworkEvent;
            if((browserSource&&!_artworkNeedsRefresh)||(_artworkNeedsRefresh&&_artworkAttempts>=4))
            {
                _artworkNeedsRefresh=true;_artworkAttempts=0;
                _retryArtworkAt=Environment.TickCount64+(browserSource?250:1200);
            }
        }
        if(_artworkNeedsRefresh&&_artworkCts==null&&Environment.TickCount64>=_retryArtworkAt)
        {
            var work=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            _artworkCts=work;
            _artworkAttempts=Math.Min(4,_artworkAttempts+1);
            _retryArtworkAt=Environment.TickCount64+(_artworkAttempts<4?1200:15000);
            _=LoadArtwork(coverKey,props,work,browserSource,artworkReadVersion);
        }
        if(_currentArtwork is {CatalogVerified:true}&&_catalogArtworkKey!=key)
        {
            _currentArtwork=null;
            _artworkNeedsRefresh=true;
        }
        if(_ambiguousArtworkPixels!=null&&_catalogArtworkKey!=key&&_currentArtwork==null&&_artworkAttempts>=2&&
            App.Instance.Prefs.AutoLyrics&&MediaRules.CanCheckSharedCover(identity)&&
            !string.IsNullOrWhiteSpace(artist)&&kind==PlaybackKind.Music&&site==BrowserMediaSite.Music)
        {
            _catalogArtworkCts?.Cancel();
            _catalogArtworkKey=key;
            var lookup=new CancellationTokenSource(TimeSpan.FromSeconds(11));
            _catalogArtworkCts=lookup;
            _=ConfirmSharedArtwork(coverKey,new(key,title,artist,album,source,duration,DateTimeOffset.UtcNow),lookup);
        }
        var position=(!identity.UseTimeline||updated.Year<2000)&&retained?.Key==key?
            retained.LivePosition:identity.UseTimeline?MediaRules.Position(raw,duration,playing,rate,updated,DateTimeOffset.Now):0;
        var controls=play.Controls;
        var artworkNow=_currentArtwork;
        return _lastReported=new(title,artist,album,source,playing,position,duration,artworkNow?.Bytes,artworkNow?.Primary??NeutralArtwork.Primary,key,new(controls.IsPlayPauseToggleEnabled,controls.IsPreviousEnabled,controls.IsNextEnabled,controls.IsPlaybackPositionEnabled,controls.IsShuffleEnabled,controls.IsRepeatEnabled),play.IsShuffleActive,play.AutoRepeatMode?.ToString(),artworkNow?.Secondary??NeutralArtwork.Secondary,System.Diagnostics.Stopwatch.GetTimestamp(),rate,kind,site,_timelineIdentity.IsVerified)
        {
            SessionStart=retained is {TimelineVerified:true,Duration:>0}&&!MediaTimelineIdentity.SameDuration(retained.Duration,duration)?DateTimeOffset.UtcNow:retained?.SessionStart??DateTimeOffset.UtcNow,
            BeganWithoutClock=retained==null?duration<=0:retained.BeganWithoutClock&&(!retained.TimelineVerified||retained.Duration<=0||MediaTimelineIdentity.SameDuration(retained.Duration,duration))
        };
    }
    private async Task LoadArtwork(string key,GlobalSystemMediaTransportControlsSessionMediaProperties properties,
        CancellationTokenSource work,bool browserSource,long artworkEvent)
    {
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        var token=work.Token;
        bool NewerMetadataArrived()=>browserSource&&artworkEvent!=Interlocked.Read(ref _artworkNotification);
        try{
            // The WinRT thumbnail getter can wait for the player to marshal its
            // stream reference. Keep that wait away from the WinUI dispatcher.
            var thumbnail=await Task.Run(()=>
            {
                var lookup=System.Diagnostics.Stopwatch.GetTimestamp();
                var value=properties.Thumbnail;
                var elapsed=System.Diagnostics.Stopwatch.GetElapsedTime(lookup).TotalMilliseconds;
                if(elapsed>=150)App.Trace("media-latency",$"thumbnail lookup {elapsed:F1}ms");
                return value;
            },token);
            token.ThrowIfCancellationRequested();
            if(thumbnail==null)return;
            using var stream=await thumbnail.OpenReadAsync().AsTask(token);
            if(stream.Size==0||stream.Size>8*1024*1024)return;
            using var reader=new DataReader(stream.GetInputStreamAt(0));
            if(await reader.LoadAsync((uint)stream.Size).AsTask(token)!=(uint)stream.Size)return;
            var bytes=new byte[(int)stream.Size];reader.ReadBytes(bytes);
            if(key!=_coverKey||!ReferenceEquals(_artworkCts,work))return;
            if(NewerMetadataArrived())return;
            if(_currentArtwork is {} currentCover&&currentCover.Bytes.AsSpan().SequenceEqual(bytes))
            {
                _artworkNeedsRefresh=false;
                return;
            }
            if(MediaRules.ArtworkMatchesPreviousAlbum(_previousTrackArtwork?.Bytes,bytes))
            {
                if(_currentArtwork?.CatalogVerified==true){_artworkNeedsRefresh=false;return;}
                if(browserSource)_ambiguousArtworkPixels=_previousTrackArtwork!.Pixels;
                App.Trace("media-artwork","ignored previous-track thumbnail");
                return;
            }
            var artwork=await DecodeArtwork(bytes);token.ThrowIfCancellationRequested();
            if(key!=_coverKey||!ReferenceEquals(_artworkCts,work)||NewerMetadataArrived())return;
            if(MatchesPreviousArtwork(artwork,browserSource))
            {
                if(_currentArtwork?.CatalogVerified==true){_artworkNeedsRefresh=false;return;}
                if(browserSource)_ambiguousArtworkPixels=artwork.Pixels;
                App.Trace("media-artwork","ignored previous-track image after decoding");
                return;
            }
            AcceptArtwork(key,artwork);
            _artworkNeedsRefresh=false;
            App.Trace("media-latency",$"artwork {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}ms");
            Changed?.Invoke();
        }catch(OperationCanceledException){}catch(Exception ex){App.Log("media artwork",ex);}
        finally
        {
            if(ReferenceEquals(_artworkCts,work))
            {
                _artworkCts=null;
                if(NewerMetadataArrived())
                {
                    _artworkNeedsRefresh=true;
                    _artworkAttempts=0;
                    _retryArtworkAt=Environment.TickCount64+250;
                }
            }
            work.Dispose();
        }
    }
    private bool MatchesPreviousArtwork(ArtworkImage artwork,bool browserSource)=>
        _previousTrackArtwork is {} previous&&
        (MediaRules.ArtworkMatchesPreviousAlbum(previous.Bytes,artwork.Bytes)||
            browserSource&&MediaRules.SameArtworkPixels(previous.Pixels,artwork.Pixels));

    private void AcceptArtwork(string key,ArtworkImage artwork)
    {
        if(!_artworkCache.ContainsKey(key)&&_artworkCache.Count>=8)_artworkCache.Remove(_artworkCache.Keys.First());
        _artworkCache[key]=artwork;
        _currentArtwork=artwork;
    }

    private void ResetArtworkConfirmation()
    {
        var lookup=_catalogArtworkCts;_catalogArtworkCts=null;lookup?.Cancel();
        _ambiguousArtworkPixels=null;_catalogArtworkKey=null;
    }

    private async Task ConfirmSharedArtwork(string key,LyricLibraryEntry track,CancellationTokenSource work)
    {
        var token=work.Token;
        try
        {
            if(await OnlineLyricCatalog.FindArtwork(track,token,requireDuration:true) is not {} bytes)return;
            var artwork=await DecodeArtwork(bytes);
            token.ThrowIfCancellationRequested();
            if(key!=_coverKey||_lastReported is not {Kind:PlaybackKind.Music,BrowserSite:BrowserMediaSite.Music} current||
                current.Key!=track.Key||!ReferenceEquals(_catalogArtworkCts,work)||_currentArtwork!=null||
                !App.Instance.Prefs.AutoLyrics||!MediaTimelineIdentity.SameDuration(current.Duration,track.Duration))return;
            // Use the strictly matched recording's image, never the stale browser
            // thumbnail. Keep it tied to this duration, outside the title-only cache.
            _currentArtwork=artwork with{CatalogVerified=true};
            App.Trace("media-artwork",MediaRules.SameArtworkPixels(_ambiguousArtworkPixels,artwork.Pixels)
                ?"catalog confirmed shared cover for current recording":"matched recording supplied its own cover");
            Changed?.Invoke();
        }
        catch(OperationCanceledException){}
        catch(Exception ex){App.Log("media artwork catalog",ex);}
        finally
        {
            if(ReferenceEquals(_catalogArtworkCts,work))_catalogArtworkCts=null;
            work.Dispose();
        }
    }
    private static bool SessionUnavailable(Exception ex)=>ex is System.Runtime.InteropServices.COMException or
        InvalidOperationException or ArgumentException or UnauthorizedAccessException;
    private static bool IsDisconnected(Exception ex)=>ex.HResult is
        unchecked((int)0x80010108) or unchecked((int)0x800706BA) or unchecked((int)0x800706BE) or unchecked((int)0x800401FD)
        or unchecked((int)0x80000013) or unchecked((int)0x80010007) or unchecked((int)0x80010012);

    public Task Toggle()=>SendControl(
        controls=>controls.IsPlayPauseToggleEnabled,(session,token)=>session.TryTogglePlayPauseAsync().AsTask(token),
        "播放器暂不支持播放 / 暂停控制。",allowMissing:true);
    public Task Next()=>SendControl(
        controls=>controls.IsNextEnabled,(session,token)=>session.TrySkipNextAsync().AsTask(token),
        "播放器暂不支持下一首。",allowMissing:true);
    public Task Previous()=>SendControl(
        controls=>controls.IsPreviousEnabled,(session,token)=>session.TrySkipPreviousAsync().AsTask(token),
        "播放器暂不支持上一首。",allowMissing:true);
    public Task SetShuffle(bool enabled)=>SendControl(
        controls=>controls.IsShuffleEnabled,(session,token)=>session.TryChangeShuffleActiveAsync(enabled).AsTask(token),
        "播放器暂不支持随机播放控制。");

    public Task SetRepeat(string mode)
    {
        if(mode is not ("None" or "Track" or "List"))throw new ArgumentException("循环模式有误。");
        var repeat=Enum.Parse<Windows.Media.MediaPlaybackAutoRepeatMode>(mode);
        return SendControl(controls=>controls.IsRepeatEnabled,
            (session,token)=>session.TryChangeAutoRepeatModeAsync(repeat).AsTask(token),"播放器暂不支持循环模式控制。");
    }

    private async Task SendControl(Func<GlobalSystemMediaTransportControlsSessionPlaybackControls,bool> supports,
        Func<GlobalSystemMediaTransportControlsSession,CancellationToken,Task<bool>> send,string unavailable,bool allowMissing=false)
    {
        var session=Session;
        if(session==null)
        {
            if(allowMissing)return;
            throw new InvalidOperationException("当前没有媒体会话。");
        }
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await EnterTransport(timeout.Token);
            try
            {
                if(session!=Session)throw new InvalidOperationException("播放器已经切换。");
                var controls=session.GetPlaybackInfo()?.Controls;
                if(controls==null||!supports(controls)||!await send(session,timeout.Token))
                    throw new InvalidOperationException(unavailable);
            }
            finally{LeaveTransport();}
        }
        catch(OperationCanceledException){throw new TimeoutException("播放器没有及时响应，请稍后再试。");}
        catch(Exception ex) when(IsTransportFailure(ex)){throw TransportError(session,ex);}
    }
    internal MediaCommandTarget? SeekTarget(string? key)=>
        Session is {} session&&!string.IsNullOrWhiteSpace(key)?new(session,key):null;
    internal async Task Seek(double seconds,MediaCommandTarget? request)
    {
        if(request is not {} expected||!double.IsFinite(seconds))throw new InvalidOperationException("当前没有可调整进度的歌曲。");
        var session=expected.Session;
        if(session!=Session||_lastReported?.Key!=expected.TrackKey)throw new InvalidOperationException("歌曲已经切换。");

        _seekCts?.Cancel();
        using var work=new CancellationTokenSource();
        _seekCts=work;
        var token=work.Token;
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            await EnterTransport(timeout.Token);
            GlobalSystemMediaTransportControlsSessionTimelineProperties timeline;
            TimeSpan target;
            DateTimeOffset issuedAt;
            try
            {
                var properties=await session.TryGetMediaPropertiesAsync().AsTask(timeout.Token);
                token.ThrowIfCancellationRequested();
                timeline=session.GetTimelineProperties();
                if(properties==null||timeline==null||session!=Session||_lastReported?.Key!=expected.TrackKey)
                    throw new InvalidOperationException("歌曲已经切换。");
                var source=session.SourceAppUserModelId;
                var reported=(timeline.EndTime-timeline.StartTime).TotalSeconds;
                if(_lastReported is not {} previous||previous.Key!=expected.TrackKey||previous.Source!=source||
                    previous.Title!=properties.Title||MediaRules.CompleteMetadata(properties.Artist??"",properties.AlbumTitle??"",
                        previous.Artist,previous.Album)!=(previous.Artist,previous.Album))
                    throw new InvalidOperationException("歌曲已经切换。");
                var duration=previous.Duration;
                if(duration<=0)throw new InvalidOperationException("播放器尚未提供歌曲时长。");
                if(reported>0&&!MediaTimelineIdentity.SameDuration(reported,duration))
                    throw new InvalidOperationException("播放器正在更新歌曲时长，请稍后调整进度。");
                target=timeline.StartTime+TimeSpan.FromSeconds(Math.Clamp(seconds,0,duration));
                issuedAt=DateTimeOffset.UtcNow;
                if(Math.Abs((timeline.Position-target).TotalSeconds)<=.25)return;
                if(session.GetPlaybackInfo()?.Controls?.IsPlaybackPositionEnabled!=true||
                    !await session.TryChangePlaybackPositionAsync(target.Ticks).AsTask(timeout.Token))
                    throw new InvalidOperationException("播放器暂不支持调整播放进度。");
            }
            finally{LeaveTransport();}
            // Some GSMTC providers acknowledge the request before publishing an updated timeline.
            var started=Environment.TickCount64;
            while(Environment.TickCount64-started<6500)
            {
                token.ThrowIfCancellationRequested();
                if(session!=Session||_lastReported?.Key!=expected.TrackKey)throw new InvalidOperationException("歌曲已经切换。");
                var actual=session.GetTimelineProperties();
                if(actual!=null&&actual.LastUpdatedTime>timeline.LastUpdatedTime)
                {
                    var playback=session.GetPlaybackInfo();
                    var playing=playback?.PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    if(MediaRules.SeekConfirmed((actual.Position-target).TotalSeconds,actual.LastUpdatedTime,issuedAt,playing,playback?.PlaybackRate))return;
                }
                await Task.Delay(100,token);
            }
            throw new TimeoutException("播放器尚未更新进度，请稍后再试。");
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested)
        {
            throw new TimeoutException("播放器没有及时接收定位，请稍后再试。");
        }
        catch(Exception ex) when(IsTransportFailure(ex)){throw TransportError(session,ex);}
        finally{if(ReferenceEquals(_seekCts,work))_seekCts=null;}
    }
    private static bool IsTransportFailure(Exception ex)=>SessionUnavailable(ex)&&
        (ex is not InvalidOperationException||IsDisconnected(ex));

    private InvalidOperationException TransportError(GlobalSystemMediaTransportControlsSession session,Exception ex)
    {
        if(ReferenceEquals(session,Session)&&IsDisconnected(ex))ResetManager();
        OnChanged(this,EventArgs.Empty);
        return new InvalidOperationException("播放器暂时没有响应，请稍后再试。",ex);
    }

    private void OnChanged(object sender,object args)
    {
        if(_transportClosed)return;
        _changeAt=System.Diagnostics.Stopwatch.GetTimestamp();Changed?.Invoke();
    }
    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender,MediaPropertiesChangedEventArgs args)
    {
        if(sender!=Session)return;
        Interlocked.Increment(ref _artworkNotification);
        Interlocked.Increment(ref _browserOriginRevision);
        OnChanged(sender,args);
    }
    private void SelectSession(GlobalSystemMediaTransportControlsSession? next)
    {
        _awaitingBrowserTrack=false;
        if(Session==next)return;
        _competingBrowser.Reset();
        if(next==null||Session==null||next.SourceAppUserModelId!=_lastReported?.Source)
            _browserOrigin.Reset();
        Interlocked.Increment(ref _browserOriginRevision);
        if(Session is {} previous)
        {
            ChangeSubscription(()=>previous.MediaPropertiesChanged-=OnMediaPropertiesChanged);
            ChangeSubscription(()=>previous.PlaybackInfoChanged-=OnChanged);
            ChangeSubscription(()=>previous.TimelinePropertiesChanged-=OnChanged);
        }
        Session=next;
        if(next!=null)
        {
            ChangeSubscription(()=>next.MediaPropertiesChanged+=OnMediaPropertiesChanged);
            ChangeSubscription(()=>next.PlaybackInfoChanged+=OnChanged);
            ChangeSubscription(()=>next.TimelinePropertiesChanged+=OnChanged);
        }
    }
    private static void ChangeSubscription(Action change)
    {
        try{change();}
        catch(Exception ex) when(SessionUnavailable(ex)||ex is OperationCanceledException){App.Log("media session event",ex);}
    }

    private void ResetManager()
    {
        var previous=_manager;
        _manager=null;
        SelectSession(null);
        if(previous==null)return;
        ChangeSubscription(()=>previous.SessionsChanged-=OnChanged);
        ChangeSubscription(()=>previous.CurrentSessionChanged-=OnChanged);
    }
    private async Task EnterTransport(CancellationToken token)
    {
        lock(_transportState)
        {
            ObjectDisposedException.ThrowIf(_transportClosed,this);
            _transportUsers++;
        }
        try{await _transport.WaitAsync(token);}
        catch{LeaveTransport(acquired:false);throw;}
    }
    private void LeaveTransport(bool acquired=true)
    {
        lock(_transportState)
        {
            if(acquired)_transport.Release();
            if(--_transportUsers==0&&_transportClosed)_transport.Dispose();
        }
    }
    public void Dispose()
    {
        lock(_transportState)
        {
            if(_transportClosed)return;
            _transportClosed=true;
            if(_transportUsers==0)_transport.Dispose();
        }
        _seekCts?.Cancel();
        _artworkCts?.Cancel();
        ResetArtworkConfirmation();
        ResetManager();
        Changed=null;
    }
    private static async Task<ArtworkImage> DecodeArtwork(byte[] bytes)
    {
        using var stream=new InMemoryRandomAccessStream();using(var writer=new DataWriter(stream)){writer.WriteBytes(bytes);await writer.StoreAsync();writer.DetachStream();}
        stream.Seek(0);var decoder=await BitmapDecoder.CreateAsync(stream);
        var pixels=(await decoder.GetPixelDataAsync(BitmapPixelFormat.Rgba8,BitmapAlphaMode.Straight,new BitmapTransform{ScaledWidth=32,ScaledHeight=32},ExifOrientationMode.IgnoreExifOrientation,ColorManagementMode.DoNotColorManage)).DetachPixelData();
        var colors=ArtworkColors(pixels);
        return new(bytes,pixels,colors.Primary,colors.Secondary);
    }

    private static (Color Primary,Color Secondary) ArtworkColors(ReadOnlySpan<byte> pixels)
    {
        var pair=CoverPalette.Extract(pixels);
        return (Color.FromArgb(255,pair.Primary.R,pair.Primary.G,pair.Primary.B),
            Color.FromArgb(255,pair.Secondary.R,pair.Secondary.G,pair.Secondary.B));
    }
}
