namespace LumiBar;

// A retry is tied to the exact record read by the failed writer, never to the selected UI row.
internal sealed record PendingLyricSave(LyricLibraryEntry? Expected,LyricLibraryEntry Proposed)
{
    internal long CreatedAt {get;}=Environment.TickCount64;
    internal bool CanResume(LyricLibraryEntry? current)=>ReferenceEquals(Expected,current)||
        Expected==null&&current is {HasLyrics:false,ExplicitlyManaged:false,Deleted:false,MatchEpoch:0}&&current.Key==Proposed.Key;

    internal LyricLibraryEntry Retry(LyricLibraryStore library)
    {
        if(Expected!=null)return library.Replace(Expected,Proposed);
        // First observation itself failed. Never resurrect a cleared/deleted record.
        var first=library.Observe(Proposed.Key,Proposed.Title,Proposed.Artist,Proposed.Album,Proposed.Player,
            Proposed.Duration,Proposed.ConfirmedBrowserMusic,Proposed.TimelineVerified);
        if(!CanResume(first))
            throw new LyricLibraryConflictException();
        return library.Replace(first,first with{Lines=Proposed.Lines,Source=Proposed.Source,Adoption=Proposed.Adoption,
            AutomaticMatchRevision=Proposed.AutomaticMatchRevision});
    }
}

internal static class LyricMatchCommit
{
    // A metadata-only writer can race first-match persistence. Always keep a newer edit,
    // import, deletion, or completed match. Retry at most once against the newer empty row.
    internal static LyricLibraryEntry? Save(LyricLibraryStore library,LyricLibraryEntry expected,
        LyricLine[] lines,string source,bool matched,CancellationToken token,LyricAdoption? adoption=null)
    {
        var matchEpoch=expected.MatchEpoch;
        for(var attempt=0;attempt<2;attempt++)
        {
            token.ThrowIfCancellationRequested();
            if(expected.Deleted||expected.ExplicitlyManaged||expected.HasLyrics||expected.MatchEpoch!=matchEpoch)return expected;
            try
            {
                return library.Replace(expected,expected with{Lines=lines,Source=source,Adoption=adoption,
                    AutomaticMatchRevision=matched?LyricMatchScore.AutomaticMatchRevision:expected.AutomaticMatchRevision});
            }
            catch(LyricLibraryConflictException)
            {
                if(library.Find(expected.Key) is not {} latest)return null;
                expected=latest;
            }
        }
        return expected;
    }
}
