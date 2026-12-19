using System.Net.Http;
using System.Text.Json;

namespace LumiBar;

[Flags]
internal enum LyricSource
{
    None=0,Exact=1,Lrclib=2,Amll=4,Netease=8,Qq=16,Kugou=32,Kuwo=64,Migu=128,Soda=256,Megalobiz=512,
    Words=Amll|Netease|Kugou|Soda,
    Translation=Words|Qq|Kuwo|Migu,
    Catalog=Translation|Lrclib|Megalobiz,
    All=Catalog|Exact
}

internal sealed record LyricSourceBatch(LyricCandidate[] Items,LyricSource Requested,LyricSource Failed,
    bool Instrumental=false,bool Mismatch=false,string? Alias=null)
{
    internal bool PartialFailure=>Failed!=LyricSource.None;
    internal string[] FailedNames=>new (LyricSource Mask,string Name)[]
    {
        (LyricSource.Netease,OnlineLyricCatalog.NeteaseName),(LyricSource.Kugou,OnlineLyricCatalog.KugouName),
        (LyricSource.Qq,OnlineLyricCatalog.QqName),(LyricSource.Kuwo,OnlineLyricCatalog.KuwoName),
        (LyricSource.Lrclib|LyricSource.Exact,"LRCLIB"),(LyricSource.Amll,"AMLL"),
        (LyricSource.Migu,OnlineLyricCatalog.MiguName),(LyricSource.Soda,OnlineLyricCatalog.SodaName),
        (LyricSource.Megalobiz,OnlineLyricCatalog.MegalobizName)
    }.Where(item=>(Failed&item.Mask)!=0).Select(item=>item.Name).ToArray();
}

internal static class LyricSourceSearch
{
    private static readonly LyricSource[] Order=[LyricSource.Exact,LyricSource.Lrclib,LyricSource.Amll,
        LyricSource.Netease,LyricSource.Qq,LyricSource.Kugou,LyricSource.Kuwo,LyricSource.Migu,LyricSource.Soda,LyricSource.Megalobiz];

    internal static bool WantsWords(LyricLibraryEntry entry,bool allowWordTiming,bool preserveTiming)=>
        allowWordTiming&&!preserveTiming&&entry.HasLyrics&&
        (!LyricMatchScore.HasWordCoverage(entry.Lines!)||LyricTranslation.HasWordTimingGaps(entry));

    internal static LyricSource Needed(LyricLibraryEntry entry,bool allowWordTiming,bool preserveTiming)
    {
        if(!LyricTranslation.Eligible(entry))return LyricSource.None;
        if(!preserveTiming&&LyricMatchScore.NeedsAutomaticReview(entry))return LyricSource.Catalog;
        var sources=LyricSource.None;
        if(WantsWords(entry,allowWordTiming,preserveTiming))sources|=LyricSource.Words;
        if(entry.Lines!.Any(LyricMatchScore.NeedsTranslation))
            sources|=LyricSource.Translation;
        return sources;
    }

    internal static LyricCandidate ApplyWordPreference(LyricCandidate item,bool allowWordTiming)=>
        allowWordTiming||!item.Lines.Any(line=>line.Words!=null||line.VocalEnd!=null)?item:
            item with{Lines=item.Lines.Select(line=>line with{Words=null,VocalEnd=null}).ToArray()};

    internal static string Status(LyricCandidate item)=>
        (LyricMatchScore.HasWordCoverage(item.Lines)?"逐字歌词":item.Lines.Any(line=>double.IsFinite(line.Seconds))?"同步歌词":"文本歌词")+" · "+item.Source;

    internal static LyricLibraryEntry Enrich(LyricLibraryEntry entry,LyricCandidate[] catalog,bool partialFailure,
        bool allowWordTiming,bool preserveTiming)
    {
        if(!LyricTranslation.Eligible(entry))return entry;
        catalog=LyricMatchScore.BestVersions(entry,catalog,allowWordTiming);
        var source=OnlineLyricCatalog.SourceName(entry.Source!)??entry.Source!;
        var original=new LyricCandidate(entry.Title,entry.Artist,entry.Album,entry.Duration,source,entry.Lines!,SavedKey:entry.Adoption?.Key);
        var review=!preserveTiming&&LyricMatchScore.NeedsAutomaticReview(entry);
        LyricCandidate? better=null;
        if(!preserveTiming)
        {
            var enriched=catalog.Select(item=>item with{Lines=LyricTranslation.Fill(entry,item,catalog.Append(original))}).ToArray();
            better=LyricMatchScore.PickCachedUpgrade(entry,enriched,allowWordTiming,review);
            if(better!=null)better=ApplyWordPreference(better,allowWordTiming);
        }
        var lines=better?.Lines??LyricTranslation.Fill(entry,original,catalog,preserveLineBoundaries:true);
        if(allowWordTiming&&!preserveTiming)
            lines=LyricTranslation.FillWordTiming(entry,(better??original) with{Lines=lines},catalog.Append(original));
        var reviewed=review&&(!partialFailure||better!=null);
        var gainedWords=better==null&&!preserveTiming&&allowWordTiming&&
            !LyricMatchScore.HasWordCoverage(original.Lines)&&LyricMatchScore.HasWordCoverage(lines);
        return entry with
        {
            Lines=lines,
            Adoption=better==null?entry.Adoption:LyricAdoption.Capture(entry,better),
            Source=better!=null?Status(better with{Lines=lines}):gainedWords?Status(original with{Lines=lines}):entry.Source,
            AutomaticMatchingRestored=better==null&&entry.AutomaticMatchingRestored,
            AutomaticMatchRevision=reviewed?LyricMatchScore.AutomaticMatchRevision:entry.AutomaticMatchRevision
        };
    }

    // Publish at most once. Network arrival order must not break ties in the
    // final ranking, which retains the existing catalog order.
    internal static async Task<LyricSourceBatch> Gather(LyricLibraryEntry track,LyricSource requested,
        Func<LyricSource,Task<LyricSourceBatch>> fetch,CancellationToken token,Action<LyricCandidate>? preview=null,
        bool allowWordTiming=true)
    {
        async Task<LyricSourceBatch> Read(LyricSource source)
        {
            try{return await fetch(source);}
            catch(Exception ex) when(!token.IsCancellationRequested&&ex is
                (HttpRequestException or JsonException or IOException or InvalidDataException or OperationCanceledException or System.Xml.XmlException))
            {return new([],source,source);}
        }
        var calls=Order.Where(source=>(requested&source)!=0).Select(Read).ToArray();
        if(preview!=null)
        {
            var pending=calls.ToList();
            while(pending.Count>0)
            {
                var done=await Task.WhenAny(pending);
                pending.Remove(done);
                token.ThrowIfCancellationRequested();
                var batch=await done;
                var first=LyricMatchScore.PickAutomatic(track,batch.Items.Where(candidate=>
                    LyricMatchScore.Compare(track,candidate).Percent>=95),allowWordTiming);
                if(first==null)continue;
                preview(ApplyWordPreference(first,allowWordTiming));
                break;
            }
        }
        var results=await Task.WhenAll(calls);
        token.ThrowIfCancellationRequested();
        return new(results.SelectMany(batch=>batch.Items).ToArray(),requested,
            results.Aggregate(LyricSource.None,(failed,batch)=>failed|batch.Failed),
            results.Any(batch=>batch.Instrumental),results.Any(batch=>batch.Mismatch));
    }
}

// Per-recording cooldowns. Only the providers which actually failed get a
// second attempt. A user edit (new epoch) starts a fresh search.
internal sealed class LyricSourceAttempts
{
    private sealed record Attempt(LyricSource Completed,LyricSource CheckedWords,LyricSource Failed,LyricSource Exhausted,
        DateTimeOffset RetryAt,DateTimeOffset Until,string? Alias);
    private readonly Dictionary<(string Key,long Epoch),Attempt> _history=new();

    internal (LyricSource Sources,TimeSpan Delay,string? Alias) Plan(LyricLibraryEntry track,LyricSource needed,DateTimeOffset now,
        bool wantsWords=false)
    {
        lock(_history)
        {
            if(!_history.TryGetValue((track.Key,track.MatchEpoch),out var prior)||now>=prior.Until)
                return (needed,TimeSpan.Zero,null);
            var sources=needed&~(prior.Completed|prior.Exhausted);
            // A translation-only query may have discarded word timing. Turning
            // it on must not inherit the successful translation cooldown.
            if(wantsWords)sources|=needed&LyricSource.Words&prior.Completed&~prior.CheckedWords;
            var wait=(sources&prior.Failed)!=0&&now<prior.RetryAt?prior.RetryAt-now:TimeSpan.Zero;
            return (sources,wait,prior.Alias);
        }
    }

    internal void Record(LyricLibraryEntry track,LyricSourceBatch batch,DateTimeOffset now,bool checkedWords=true)
    {
        lock(_history)
        {
            var key=(track.Key,track.MatchEpoch);
            if(!_history.TryGetValue(key,out var prior)||now>=prior.Until)
            {
                if(_history.Count>=128)_history.Remove(_history.MinBy(pair=>pair.Value.Until).Key);
                prior=new(0,0,0,0,now,now+TimeSpan.FromHours(3),null);
            }
            _history[key]=new((prior.Completed&~batch.Requested)|(batch.Requested&~batch.Failed),
                (prior.CheckedWords&~batch.Requested)|(checkedWords?batch.Requested&LyricSource.Words:0),
                (prior.Failed&~batch.Requested)|batch.Failed,
                (prior.Exhausted&~batch.Requested)|(prior.Failed&batch.Failed),
                now+TimeSpan.FromSeconds(3),prior.Until,batch.Alias??prior.Alias);
        }
    }
}
