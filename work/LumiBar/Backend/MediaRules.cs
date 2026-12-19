using System.Text;
using System.Security.Cryptography;

namespace LumiBar;

internal enum PlaybackKind { Unknown,Music,Video }

internal static class MediaRules
{
    public static bool IsBrowser(string source) =>
        BrowserApplicationIds.NameLooksLikeBrowser(source)||BrowserApplicationIds.IsRegisteredBrowser(source);

    public static PlaybackKind Classify(string? reported) => reported switch
    {
        "Music"=>PlaybackKind.Music,"Video" or "Image"=>PlaybackKind.Video,_=>PlaybackKind.Unknown
    };
    public static int Select(IReadOnlyList<(bool Playing, bool Current, bool Previous)> candidates)
    {
        if (candidates.Count == 0) return -1;
        for (var i = 0; i < candidates.Count; i++) if (candidates[i].Playing && candidates[i].Current) return i;
        for (var i = 0; i < candidates.Count; i++) if (candidates[i].Playing && candidates[i].Previous) return i;
        for (var i = 0; i < candidates.Count; i++) if (candidates[i].Playing) return i;
        for (var i = 0; i < candidates.Count; i++) if (candidates[i].Previous) return i;
        for (var i = 0; i < candidates.Count; i++) if (candidates[i].Current) return i;
        return 0;
    }

    internal static bool PreserveMusic(string priorSource,PlaybackKind priorKind,BrowserMediaSite priorSite,
        PlaybackKind incomingKind,BrowserMediaSite incomingSite,bool strict)
    {
        if(priorKind==PlaybackKind.Video||priorSite==BrowserMediaSite.Video)return false;
        if(incomingKind!=PlaybackKind.Video&&(incomingSite==BrowserMediaSite.Music||
            !strict&&incomingSite==BrowserMediaSite.MusicServiceLabel))return false;
        if(IsBrowser(priorSource))return priorSite==BrowserMediaSite.Music;
        return priorKind==PlaybackKind.Music||MediaLabels.Player(priorSource) is
            "网易云音乐" or "QQ 音乐" or "Spotify" or "Apple Music" or "iTunes" or "foobar2000" or "MusicBee" or "AIMP";
    }

    public static string TrackKey(string source, string title, string artist, string album, double duration)
    {
        // Length-prefixed metadata avoids delimiter collisions; duration separates studio/live recordings.
        var fields = new[] { source, title, artist, album, Math.Round(Math.Max(0, duration)).ToString(System.Globalization.CultureInfo.InvariantCulture) };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(fields.Select(f => $"{f.Length}:{f}")))));
    }

    internal static double RetainDuration(double reported,double previous)=>
        double.IsFinite(reported)&&reported>0?reported:double.IsFinite(previous)&&previous>0?previous:0;

    internal static bool SeekConfirmed(double delta,DateTimeOffset updated,DateTimeOffset issued,bool playing,double? rate)
    {
        if(!double.IsFinite(delta))return false;
        var speed=rate is {} value&&double.IsFinite(value)?Math.Clamp(value,.1,4):1;
        var advanced=playing?Math.Max(0,(updated-issued).TotalSeconds)*speed:0;
        return delta>=-1.5&&delta<=advanced+1.5;
    }

    internal static bool BrowserLyricsBlocked(string source,PlaybackKind kind,bool strict,BrowserMediaSite site=BrowserMediaSite.Unknown)=>
        IsBrowser(source)&&(kind==PlaybackKind.Video||!(site==BrowserMediaSite.Music||
            !strict&&site==BrowserMediaSite.MusicServiceLabel));

    internal static bool CanObserveLyrics(double duration,PlaybackKind kind,bool browserBlocked,bool timelineVerified=true)=>
        timelineVerified&&double.IsFinite(duration)&&duration>0&&kind!=PlaybackKind.Video&&!browserBlocked;

    internal static bool CanCheckSharedCover(MediaTimelineIdentityResult clock)=>
        double.IsFinite(clock.Duration)&&clock.Duration>0&&
        (clock.Status==MediaTimelineStatus.Confirmed||
         clock.Status==MediaTimelineStatus.Recovered&&clock.UseTimeline);

    internal static bool ArtworkMatchesPreviousAlbum(byte[]? previous,byte[] incoming)=>
        previous!=null&&previous.AsSpan().SequenceEqual(incoming);

    internal static bool GuardPreviousArtwork(bool browser,bool canReuse,string? previousAlbum,string album)=>
        !canReuse&&(browser||!string.IsNullOrWhiteSpace(previousAlbum)&&!string.IsNullOrWhiteSpace(album)&&
            !StringComparer.OrdinalIgnoreCase.Equals(previousAlbum,album));

    internal static bool SameArtworkPixels(ReadOnlySpan<byte> first,ReadOnlySpan<byte> second)
    {
        if(first.IsEmpty||first.Length!=second.Length||first.Length%4!=0)return false;
        var error=0L;
        var changed=0;
        for(var i=0;i<first.Length;i+=4)
        {
            var difference=Math.Abs(first[i]-second[i])+Math.Abs(first[i+1]-second[i+1])+
                Math.Abs(first[i+2]-second[i+2])+Math.Abs(first[i+3]-second[i+3]);
            error+=difference;
            if(difference>24)changed++;
        }
        var pixels=first.Length/4;
        return error<=8L*pixels&&20L*changed<=pixels;
    }

    internal static bool CanRetainMediaFields(double acceptedDuration,double reportedDuration)=>
        !(acceptedDuration>0&&reportedDuration>0)||MediaTimelineIdentity.SameDuration(acceptedDuration,reportedDuration);

    internal static bool WithinMediaMetadataGrace(long now,long lastGoodRead)=>now-lastGoodRead is >=0 and <2500;

    internal static (string Artist,string Album) CompleteMetadata(string artist,string album,string previousArtist,string previousAlbum)
    {
        var artistMissing=string.IsNullOrWhiteSpace(artist);
        var albumMissing=string.IsNullOrWhiteSpace(album);
        if(!artistMissing&&!string.IsNullOrWhiteSpace(previousArtist)&&artist!=previousArtist||
            !albumMissing&&!string.IsNullOrWhiteSpace(previousAlbum)&&album!=previousAlbum)
            return (artist,album);
        return (artistMissing?previousArtist:artist,albumMissing?previousAlbum:album);
    }

    public static double Position(double position, double duration, bool playing, double rate, DateTimeOffset updated, DateTimeOffset now)
    {
        if (!double.IsFinite(position) || !double.IsFinite(duration) || duration <= 0) return 0;
        // Missing/stale timestamps must not jump a newly discovered track to its end.
        var age = (now - updated).TotalSeconds;
        var elapsed = playing && age >= 0 && age <= 600 && double.IsFinite(rate) ? age * Math.Clamp(rate, .1, 4) : 0;
        return Math.Clamp(position + elapsed, 0, duration);
    }

    public static bool LyricsMatch(string title, string artist, double duration, string foundTitle, string foundArtist, double foundDuration)
    {
        return duration > 0 && double.IsFinite(foundDuration) && Math.Abs(foundDuration - duration) <= 3
            && Identity(title) == Identity(foundTitle) && Identity(artist) == Identity(foundArtist);
    }
    public static string Identity(string value)=>LyricMatchScore.Identity(value);
}
