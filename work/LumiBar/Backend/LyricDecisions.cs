using System.Security.Cryptography;
using System.Text;

namespace LumiBar;

// The receipt describes the selection, never a fresh comparison with today's catalog.
internal sealed record LyricAdoption(string Key,string Source,int Percent,string Reason,DateTimeOffset At)
{
    internal static LyricAdoption Capture(LyricLibraryEntry reference,LyricCandidate candidate)
    {
        var score=LyricMatchScore.Compare(reference,candidate);
        return new(LyricDecisions.Key(candidate),candidate.Source,score.Percent,score.Reason,DateTimeOffset.UtcNow);
    }
}

internal static class LyricDecisions
{
    internal static string Key(LyricCandidate candidate)
    {
        if(candidate.SavedKey is {Length:>0} key)return key;
        var id=!string.IsNullOrWhiteSpace(candidate.CatalogId)
            ?"catalog:"+candidate.CatalogId
            :"text:"+string.Join('\n',candidate.Lines.Select(line=>
                FormattableString.Invariant($"{line.Seconds:R}:{line.Text.Trim()}")));
        // Translation and word enrichment must not change the identity of a source.
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(candidate.Source+"\n"+id)));
    }

    internal static bool Excludes(this LyricLibraryEntry track,LyricCandidate candidate)=>
        track.ExcludedLyrics is {Length:>0} keys&&keys.Contains(Key(candidate),StringComparer.Ordinal);

    internal static bool CurrentExcluded(this LyricLibraryEntry track)=>
        track.Adoption is {} adopted&&track.ExcludedLyrics?.Contains(adopted.Key)==true;

    internal static LyricLibraryEntry SetExcluded(this LyricLibraryEntry track,string key,bool excluded)
    {
        var ids=new HashSet<string>(track.ExcludedLyrics??[],StringComparer.Ordinal);
        if(!(excluded?ids.Add(key):ids.Remove(key)))return track;
        return track with{CacheCutoff=track.LegacyCutoff,ExcludedLyrics=ids.Count==0?null:ids.ToArray(),MatchEpoch=track.MatchEpoch+1};
    }
}
