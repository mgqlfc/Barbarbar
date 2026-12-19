namespace LumiBar;

internal static class LyricLocalVersions
{
    // Library records own immutable line arrays. Marking a version changes the
    // record but keeps the array, so the preview identity survives undo.
    internal static bool IsCurrent(LyricLibraryEntry track,LyricCandidate candidate)=>
        track.HasLyrics&&ReferenceEquals(track.Lines,candidate.Lines);

    internal static LyricCandidate[] Rank(LyricLibraryEntry track,LyricLibraryEntry reference,
        IEnumerable<LyricCandidate> versions,bool includeCurrent,bool allowWordTiming=true)
    {
        var current=track is {HasLyrics:true,Deleted:false,Instrumental:false}
            ?new LyricCandidate(track.Title,track.Artist,track.Album,track.Duration,track.Source??"本地歌词",
                track.Lines!,SavedKey:track.Adoption?.Key)
            :null;
        var key=current==null?null:LyricDecisions.Key(current);
        // A local copy may share its provider ID with a newer online version.
        // Compare the actual data before deduplication; still pin the receipt
        // once and don't show it twice just because its metadata changed.
        var prior=current==null?default:LyricMatchScore.Rate(reference,current,allowWordTiming);
        var ranked=versions.Where(item=>!IsCurrent(track,item))
            .Select(item=>(Item:item,Key:LyricDecisions.Key(item),Score:LyricMatchScore.Rate(reference,item,allowWordTiming)))
            .Where(x=>key==null||x.Key!=key||x.Item.OriginalLines!=null&&
                x.Score.Sync+x.Score.Words+x.Score.Translation>prior.Sync+prior.Words+prior.Translation)
            .OrderByDescending(x=>x.Score.Rank)
            .ThenByDescending(x=>x.Item.OriginalLines!=null)
            .DistinctBy(x=>x.Key).Select(x=>x.Item);
        return (includeCurrent&&current!=null?ranked.Prepend(current):ranked.AsEnumerable()).Take(30).ToArray();
    }
}
