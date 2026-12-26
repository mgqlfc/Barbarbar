using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LumiBar;

internal sealed record LyricLibraryEntry(string Key,string Title,string Artist,string Album,string Player,double Duration,
    DateTimeOffset Updated,string? Source=null,LyricLine[]? Lines=null,bool Locked=false,bool Instrumental=false,bool Deleted=false,
    bool ManualSource=false,int AutomaticMatchRevision=0,bool ConfirmedBrowserMusic=false,long MatchEpoch=0,
    bool AutomaticMatchingRestored=false,bool TimelineVerified=false,LyricAdoption? Adoption=null,string[]? ExcludedLyrics=null,DateTimeOffset? CacheCutoff=null,DateTimeOffset? ContinuedFrom=null)
{
    internal DateTimeOffset LegacyCutoff=>CacheCutoff??(MatchEpoch>0?Updated:DateTimeOffset.MinValue);
    internal bool ExplicitlyManaged=>Instrumental||IsAdjusted(0);
    internal bool VisibleInLibrary=>!Deleted&&CanList;
    internal bool CanList=>ExplicitlyManaged||
        !MediaRules.BrowserLyricsBlocked(Player,PlaybackKind.Unknown,false,
            ConfirmedBrowserMusic?BrowserMediaSite.Music:BrowserMediaSites.FromMetadata(null,Artist,Album));
    internal bool HasLyrics=>Lines is {Length:>0};
    internal bool HasWords=>Lines?.Any(LyricMatchScore.HasWordTiming)==true;
    // A committed record is immutable. Filter counts and both badges share its classification.
    private sealed record TimingBadge(bool WordTimed);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LyricLibraryEntry,TimingBadge> Badges=new();
    internal bool DisplayAsWordTimed=>HasLyrics&&Badges.GetValue(this,static entry=>
        new TimingBadge(LyricMatchScore.HasWordCoverage(entry.Lines!))).WordTimed;
    internal bool HasTranslation=>Lines?.Any(line=>!string.IsNullOrWhiteSpace(line.Translation))==true;
    internal bool IsAdjusted(double offset)=>!Instrumental&&(Locked||ManualSource||offset!=0||
        !AutomaticMatchingRestored&&Source is ("手动编辑" or "本地 LRC 歌词" or "本地 TTML 歌词" or "本地文本歌词"));
}

internal sealed class LyricLibraryConflictException():InvalidOperationException("这首歌的歌词有新改动，请重新打开后再保存。");
internal sealed class LyricLibraryCorruptException(string message,Exception? inner=null):IOException(message,inner);

internal sealed class LyricLibraryStore(string folder)
{
    private static readonly JsonSerializerOptions Json=new(){NumberHandling=JsonNumberHandling.AllowNamedFloatingPointLiterals};
    private readonly object _gate=new();
    private readonly object[] _writers=Enumerable.Range(0,64).Select(_=>new object()).ToArray();
    private readonly Dictionary<string,LyricLibraryEntry> _entries=new(StringComparer.Ordinal);
    private bool _listed,_skippedCorrupt;

    internal static string FileToken(string key)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    internal static string CacheFile(string dataPath,string key,bool imported=false,string extension=".lrc")=>
        Path.Combine(dataPath,imported?"lyrics-imported":"lyrics",FileToken(key)+extension);
    private string FilePath(string key)=>Path.Combine(folder,FileToken(key)+".json");
    private object WriterFor(string key)=>_writers[StringComparer.Ordinal.GetHashCode(key)&(_writers.Length-1)];

    internal LyricLibraryEntry Observe(string key,string title,string artist,string album,string player,double duration,
        bool confirmedBrowserMusic=false,bool timelineVerified=false)
    {
        lock(WriterFor(key))
        {
            var existing=FindForWrite(key);
            if(existing!=null)
            {
                if(existing.Deleted)return existing;
                var confirmed=confirmedBrowserMusic||existing.ConfirmedBrowserMusic;
                var verified=timelineVerified||existing.TimelineVerified;
                if(existing.ConfirmedBrowserMusic==confirmed&&existing.TimelineVerified==verified)return existing;
                var updated=existing with{ConfirmedBrowserMusic=confirmed,TimelineVerified=verified};
                Write(updated);
                return updated;
            }
            var entry=new LyricLibraryEntry(key,title,artist,album,player,duration,DateTimeOffset.UtcNow,
                ConfirmedBrowserMusic:confirmedBrowserMusic,TimelineVerified:timelineVerified);
            try{Write(entry,createOnly:true);}
            catch(IOException) when(File.Exists(FilePath(key)))
            {
                return FindForWrite(key)??throw new IOException("歌词记录在初始化时改变，请重试。");
            }
            return entry;
        }
    }

    internal LyricLibraryEntry? Find(string key)
    {
        lock(_gate)
            if(_entries.TryGetValue(key,out var existing))return existing;
        lock(WriterFor(key))
        {
            try{return FindForWrite(key);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return null;}
        }
    }
    // Caller holds the per-key writer. Only a missing file is safe to initialize.
    private LyricLibraryEntry? FindForWrite(string key)
    {
        lock(_gate)
            if(_entries.TryGetValue(key,out var cached))return cached;
        if(Load(FilePath(key)) is not {} entry)return null;
        if(entry.Key!=key)throw new LyricLibraryCorruptException("歌词记录的曲目标识不符。");
        lock(_gate)_entries.Add(key,entry);
        return entry;
    }
    internal LyricLibraryEntry[] List(bool includeDeleted=false)=>ReadSnapshot(includeDeleted).Entries;

    // A partial directory read is still useful for display, never for pruning.
    // Retry transient I/O on the next read. Parse a damaged file again only on
    // an explicit retry, so a single bad file cannot force repeated full scans.
    internal (LyricLibraryEntry[] Entries,bool Complete) ReadSnapshot(bool includeDeleted=false,bool retry=false)
    {
        lock(_gate)
        {
            if(_listed&&!(retry&&_skippedCorrupt))return (ListedEntries(includeDeleted),!_skippedCorrupt);
        }
        var corrupt=false;
        var loaded=new List<LyricLibraryEntry>();
        var complete=true;
        try
        {
            foreach(var path in Directory.EnumerateFiles(folder,"*.json"))
            {
                try
                {
                    if(Load(path) is not {} entry)continue;
                    var token=Path.GetFileNameWithoutExtension(path);
                    if(StringComparer.OrdinalIgnoreCase.Equals(token,FileToken(entry.Key)))loaded.Add(entry);
                    else if(token.Length==64&&token.All(Uri.IsHexDigit))corrupt=true;
                }
                // Keep original bytes intact so a damaged file can still be recovered.
                catch(LyricLibraryCorruptException){corrupt=true;}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){complete=false;}
            }
        }
        catch(DirectoryNotFoundException){}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){complete=false;}
        foreach(var entry in loaded)
            lock(WriterFor(entry.Key))
            {
                if(entry.Duration<=0&&!File.Exists(FilePath(entry.Key)))continue;
                lock(_gate)_entries.TryAdd(entry.Key,entry);
            }
        lock(_gate)
        {
            if(complete){_listed=true;_skippedCorrupt=corrupt;}
            return (ListedEntries(includeDeleted),complete&&!corrupt);
        }
    }

    private LyricLibraryEntry[] ListedEntries(bool includeDeleted)
    {
        var entries=_entries.Values.Where(entry=>includeDeleted?entry.CanList:entry.VisibleInLibrary);
        if(!_entries.Values.Any(item=>item.Duration<=0))return entries.ToArray();
        // A sharing violation may have delayed the archive. Hide exactly the
        // snapshot already carried forward, even after a restart.
        var continued=_entries.Values.Where(item=>item.ContinuedFrom!=null)
            .Select(item=>(item.Player,item.Title,item.Artist,item.Album,item.ContinuedFrom!.Value)).ToHashSet();
        return entries.Where(item=>item.Duration!=0||!continued.Contains((item.Player,item.Title,item.Artist,item.Album,item.Updated))).ToArray();
    }

    internal static LyricLibraryEntry[] PreviewRecordings(LyricLibraryEntry track,IEnumerable<LyricLibraryEntry> entries)=>
        entries.Where(entry=>entry.Player==track.Player&&
            (entry.HasLyrics||entry.Deleted||entry.ExplicitlyManaged||entry.MatchEpoch>0||entry.TimelineVerified)&&
            LyricMatchScore.SamePreviewMetadata(track,entry.Title,entry.Artist,entry.Album)).Take(2).ToArray();

    internal LyricLibraryEntry Replace(LyricLibraryEntry expected,LyricLibraryEntry replacement)
    {
        if(!StringComparer.Ordinal.Equals(expected.Key,replacement.Key))throw new ArgumentException("歌词曲目已改变。");
        lock(WriterFor(expected.Key))
        {
            if(!ReferenceEquals(FindForWrite(expected.Key),expected))throw new LyricLibraryConflictException();
            var committed=replacement with{Updated=DateTimeOffset.UtcNow};
            Write(committed);
            return committed;
        }
    }

    // Only promote a choice made during THIS continuous SMTC session. Never infer
    // equivalence from a title alone, or from a preview / provisional clock.
    internal bool PromoteChoice(LyricLibraryEntry verified,DateTimeOffset sessionStart,bool protectDestination,bool offsetOnly=false,Action<Exception>? archiveWarning=null)
    {
        if(protectDestination||!verified.TimelineVerified||!double.IsFinite(verified.Duration)||verified.Duration<=30||
            string.IsNullOrWhiteSpace(verified.Artist)||string.IsNullOrWhiteSpace(verified.Title))return false;
        var oldKey=MediaRules.TrackKey(verified.Player,verified.Title,verified.Artist,verified.Album,0);
        if(oldKey==verified.Key||verified.Key!=MediaRules.TrackKey(verified.Player,verified.Title,verified.Artist,verified.Album,verified.Duration))return false;
        int Bucket(string key)=>StringComparer.Ordinal.GetHashCode(key)&(_writers.Length-1);
        var a=Bucket(oldKey);var b=Bucket(verified.Key);
        lock(_writers[Math.Min(a,b)])
        lock(_writers[Math.Max(a,b)])
        {
            var choice=FindForWrite(oldKey);
            var destination=FindForWrite(verified.Key);
            if(destination is {Deleted:true})return false;
            if(choice is not {Duration:0,Deleted:false}||choice.Player!=verified.Player||choice.Title!=verified.Title||
                choice.Artist!=verified.Artist||choice.Album!=verified.Album)return choice==null&&offsetOnly&&destination?.ExplicitlyManaged!=true;
            var continued=destination?.ContinuedFrom==choice.Updated;
            if(!continued)
            {
                if(destination is {ExplicitlyManaged:true} or {MatchEpoch:>0})return false;
                if(choice.Updated<sessionStart)return offsetOnly;
                var explicitVersion=choice.ExplicitlyManaged&&(choice.HasLyrics||choice.Instrumental);
                if(!explicitVersion&&choice.ExcludedLyrics is not {Length:>0})return offsetOnly;
                if(choice.Lines?.Any(l=>double.IsFinite(l.Seconds)&&l.Seconds>verified.Duration+2)==true||
                    choice.Adoption is {} picked&&destination?.ExcludedLyrics?.Contains(picked.Key)==true)return false;
                var basis=explicitVersion?choice:destination??verified;
                var exclusions=(choice.ExcludedLyrics??[]).Union(destination?.ExcludedLyrics??[]).ToArray();
                var merged=basis with{Key=verified.Key,Duration=verified.Duration,TimelineVerified=true,
                    ConfirmedBrowserMusic=verified.ConfirmedBrowserMusic||destination?.ConfirmedBrowserMusic==true,
                    Updated=DateTimeOffset.UtcNow,ContinuedFrom=choice.Updated,MatchEpoch=choice.MatchEpoch,
                    ExcludedLyrics=exclusions.Length==0?null:exclusions};
                Write(merged,createOnly:destination==null);
            }
            // Destination is durable. A file viewer holding the provisional JSON
            // must not prevent offset handoff or turn the prior key into a deletion.
            try
            {
                var path=FilePath(oldKey);
                File.Move(path,path+"."+Guid.NewGuid().ToString("N")+".continued");
                lock(_gate)_entries.Remove(oldKey);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){archiveWarning?.Invoke(ex);}
            return !continued||offsetOnly;
        }
    }

    internal bool TryArchiveStalePlaceholder(LyricLibraryEntry expected,IReadOnlySet<string> protectedKeys,Func<bool> canArchive)
    {
        lock(WriterFor(expected.Key))
        {
            if(!ReferenceEquals(FindForWrite(expected.Key),expected))return false;
            LyricLibraryEntry[] snapshot;
            lock(_gate)snapshot=_entries.Values.ToArray();
            if(!LyricLibraryDisplay.IsStalePlaceholder(expected,snapshot,protectedKeys))return false;
            // Disk reads and the caller's cache/current-track check can be slow.
            // Run those outside the in-memory gate, then revalidate the latest
            // evidence before the existing atomic commit.
            var onDisk=Load(FilePath(expected.Key));
            if(onDisk==null||onDisk.HasLyrics||(onDisk with{Lines=expected.Lines})!=expected||!canArchive())return false;
            lock(_gate)
            {
                if(!LyricLibraryDisplay.IsStalePlaceholder(expected,_entries.Values,protectedKeys)||
                    !_entries.TryGetValue(expected.Key,out var latest)||!ReferenceEquals(latest,expected))return false;
                Write(expected with{Deleted=true,MatchEpoch=expected.MatchEpoch+1,Updated=DateTimeOffset.UtcNow});
                return true;
            }
        }
    }

    internal LyricLibraryEntry Delete(LyricLibraryEntry expected,Action removeCaches)=>Reset(expected,removeCaches,deleted:true);

    internal LyricLibraryEntry ClearForRescan(LyricLibraryEntry expected,Action removeCaches)=>
        Reset(expected,removeCaches,deleted:false);

    internal LyricLibraryEntry Recover(LyricLibraryEntry expected)=>
        Replace(expected,expected with{Deleted=false,MatchEpoch=expected.MatchEpoch+1});

    internal LyricLibraryEntry RestoreAutomaticMatching(LyricLibraryEntry expected)=>
        Replace(expected,expected with{Locked=false,ManualSource=false,Instrumental=false,AutomaticMatchingRestored=true,
            AutomaticMatchRevision=0,MatchEpoch=expected.MatchEpoch+1});

    private LyricLibraryEntry Reset(LyricLibraryEntry expected,Action removeCaches,bool deleted)
    {
        lock(WriterFor(expected.Key))
        {
            var saved=Replace(expected,expected with{Lines=null,Source=null,Adoption=null,Instrumental=false,Locked=false,
                CacheCutoff=DateTimeOffset.UtcNow,Deleted=deleted,ManualSource=false,AutomaticMatchRevision=0,MatchEpoch=expected.MatchEpoch+1,
                AutomaticMatchingRestored=false});
            // Keep same-recording writes out until its old caches have been removed.
            removeCaches();
            return saved;
        }
    }

    internal static void RemoveCaches(Action<Exception>? onError,params string[] paths)
    {
        foreach(var path in paths)
        {
            try{File.Delete(path);}
            catch(DirectoryNotFoundException){}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){onError?.Invoke(ex);}
        }
    }

    private static LyricLibraryEntry? Load(string path)
    {
        try
        {
            using var stream=File.OpenRead(path);
            if(stream.Length>4*1024*1024)throw new LyricLibraryCorruptException("歌词记录超过读取上限。");
            var entry=JsonSerializer.Deserialize<LyricLibraryEntry>(stream,Json);
            if(entry==null||string.IsNullOrWhiteSpace(entry.Key)||entry.Key.Length>256||entry.Title==null||
                entry.Artist==null||entry.Album==null||entry.Player==null||entry.Lines?.Length>2000||
                entry.Lines?.Any(line=>line?.Text==null||line.Words?.Any(word=>word?.Text==null)==true)==true)
                throw new LyricLibraryCorruptException("歌词记录格式有误。");
            return entry;
        }
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
        catch(JsonException ex){throw new LyricLibraryCorruptException("歌词记录格式有误。",ex);}
    }

    private void Write(LyricLibraryEntry entry,bool createOnly=false)
    {
        var text=JsonSerializer.Serialize(entry,Json);
        if(Encoding.UTF8.GetByteCount(text)>4*1024*1024)throw new InvalidDataException("歌词内容过大，无法保存。");
        AtomicStore.Write(FilePath(entry.Key),text,createOnly:createOnly);
        lock(_gate)_entries[entry.Key]=entry;
    }
}
