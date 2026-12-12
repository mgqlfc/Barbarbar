namespace LumiBar;

internal static class LyricLocalVersions
{
    // Library records own immutable line arrays. Marking a version changes the
    // record but keeps the array, so the preview identity survives undo.
    internal static bool IsCurrent(LyricLibraryEntry track,LyricCandidate candidate)=>
        track.HasLyrics&&ReferenceEquals(track.Lines,candidate.Lines);

    internal static LyricCandidate[] Rank(LyricLibraryEntry track,LyricLibraryEntry reference,
        IEnumerable<LyricCandidate> versions,bool includeCurrent)
    {
        var current=track is {HasLyrics:true,Deleted:false,Instrumental:false}
            ?new LyricCandidate(track.Title,track.Artist,track.Album,track.Duration,track.Source??"本地歌词",
                track.Lines!,SavedKey:track.Adoption?.Key)
            :null;
        var key=current==null?null:LyricDecisions.Key(current);
        var ranked=versions.Where(item=>!IsCurrent(track,item)&&(key==null||LyricDecisions.Key(item)!=key))
            .DistinctBy(LyricDecisions.Key)
            .OrderByDescending(item=>LyricMatchScore.RankValue(reference,item));
        return (includeCurrent&&current!=null?ranked.Prepend(current):ranked.AsEnumerable()).Take(30).ToArray();
    }
}
