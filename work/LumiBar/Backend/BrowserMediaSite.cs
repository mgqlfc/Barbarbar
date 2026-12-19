namespace LumiBar;

internal enum BrowserMediaSite { Unknown, MusicServiceLabel, Music, Video, Checking }

internal readonly record struct BrowserWindowEvidence(BrowserMediaSite Site,bool TitleMatches,bool Foreground,
    bool PreviouslyVerified,int Tabs,int AudibleTabs,bool SelectedAudible,bool Complete,bool VerifiedAudio=false);
internal readonly record struct BrowserPlaybackClock(double Position,double Duration,DateTimeOffset Observed)
{
    internal static BrowserPlaybackClock? ReadLabel(string? value,DateTimeOffset observed)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>96)return null;
        var match=System.Text.RegularExpressions.Regex.Match(value,
            @"^\s*(\d{1,2}(?::\d{2}){1,2})\s*(?:/|of|共|／)\s*(\d{1,2}(?::\d{2}){1,2})\s*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if(!match.Success||!Seconds(match.Groups[1].Value,out var position)||
            !Seconds(match.Groups[2].Value,out var duration)||duration<=0||duration>86400||position>duration)return null;
        return new(position,duration,observed);

        static bool Seconds(string text,out int result)
        {
            result=0;
            var parts=text.Split(':');
            for(var i=0;i<parts.Length;i++)
            {
                if(!int.TryParse(parts[i],out var unit)||unit<0||i>0&&unit>=60)return false;
                result=result*60+unit;
            }
            return true;
        }
    }
}

internal static class BrowserMediaSites
{
    // Gecko exposes the committed URL on the top-level browser document.
    // Unlike the address bar, this source must supply a full URL.
    internal static BrowserMediaSite FromGeckoDocument(string? value)
    {
        if(value==null||value.Length>2048||
            !Uri.TryCreate(value,UriKind.Absolute,out var url)||!url.IsWellFormedOriginalString()||
            url.Scheme is not ("http" or "https"))return BrowserMediaSite.Unknown;
        return FromAddress(value);
    }

    internal static BrowserMediaSite FromAddress(string? address)
    {
        var text=address?.Trim();
        if(string.IsNullOrEmpty(text)||text.Length>2048||text.Any(char.IsWhiteSpace))return BrowserMediaSite.Unknown;
        if(!Uri.TryCreate(text.Contains("://",StringComparison.Ordinal)?text:"https://"+text,UriKind.Absolute,out var uri)||
            uri.Scheme is not ("http" or "https")||uri.UserInfo.Length!=0)return BrowserMediaSite.Unknown;
        var host=uri.IdnHost.TrimEnd('.');
        bool Domain(string domain)=>host.Equals(domain,StringComparison.OrdinalIgnoreCase)||host.EndsWith("."+domain,StringComparison.OrdinalIgnoreCase);
        if(Domain("music.youtube.com")||Domain("music.163.com")||Domain("y.qq.com")||
            Domain("music.apple.com")||Domain("open.spotify.com")||Domain("music.amazon.com")||
            Domain("music.amazon.co.uk")||Domain("music.amazon.de")||Domain("music.amazon.co.jp")||
            Domain("music.amazon.fr")||Domain("music.amazon.it")||Domain("music.amazon.es")||
            Domain("music.amazon.ca")||Domain("music.amazon.com.au")||Domain("music.amazon.com.br")||
            Domain("music.amazon.com.mx")||Domain("music.amazon.in")||
            Domain("music.kugou.com")||Domain("music.migu.cn")||Domain("kuwo.cn")||Domain("soundcloud.com")||
            host.Equals("www.kugou.com",StringComparison.OrdinalIgnoreCase)&&
                (uri.AbsolutePath.Equals("/song",StringComparison.OrdinalIgnoreCase)||
                    uri.AbsolutePath.StartsWith("/song/",StringComparison.OrdinalIgnoreCase)))
        {
            var route=uri.AbsolutePath.Split('/').Concat(uri.Fragment.TrimStart('#').Split('?',2)[0].Split('/'));
            return route.Any(segment=>Uri.UnescapeDataString(segment).ToLowerInvariant() is
                "mv" or "mvdetail" or "video" or "videos" or "videodetail" or "music-video")
                ?BrowserMediaSite.Video:BrowserMediaSite.Music;
        }
        return Domain("youtube.com")||Domain("youtu.be")||Domain("bilibili.com")||Domain("b23.tv")||
            Domain("iqiyi.com")||Domain("v.qq.com")||Domain("youku.com")||Domain("mgtv.com")||
            Domain("netflix.com")||Domain("twitch.tv")||Domain("douyin.com")||Domain("vimeo.com")||
            Domain("miguvideo.com")||Domain("video.kugou.com")?
            BrowserMediaSite.Video:BrowserMediaSite.Unknown;
    }

    internal static BrowserMediaSite FromMetadata(string? serviceLabel,params string?[] labels)
    {
        var site=BrowserMediaSite.Unknown;
        foreach(var value in labels.Prepend(serviceLabel))
        {
            var label=value?.Trim();
            var address=FromAddress(label);
            if(address==BrowserMediaSite.Video)return address;
            if(address==BrowserMediaSite.Music){site=address;continue;}
            var name=label?.ToLowerInvariant();
            if(name is "youtube" or "哔哩哔哩" or "bilibili" or "b站" or "腾讯视频" or "爱奇艺" or "优酷")return BrowserMediaSite.Video;
        }
        if(site!=BrowserMediaSite.Unknown)return site;
        return serviceLabel?.Trim().ToLowerInvariant() is ("网易云音乐" or "netease cloud music" or "qq音乐" or "qq 音乐" or
            "qq music" or "apple music" or "spotify" or "youtube music" or "酷狗音乐" or "酷我音乐" or
            "咪咕音乐" or "咪咕 音乐" or "migu music" or "amazon music" or "soundcloud" or "kugou music" or "kuwo music")?
            BrowserMediaSite.MusicServiceLabel:BrowserMediaSite.Unknown;
    }

    internal static bool CaptionMatches(string mediaTitle,string caption)
    {
        var title=mediaTitle.Trim();
        var window=caption.Trim();
        if(title.Length==0)return false;
        for(var start=window.IndexOf(title,StringComparison.OrdinalIgnoreCase);start>=0;
            start=window.IndexOf(title,start+title.Length,StringComparison.OrdinalIgnoreCase))
        {
            var before=window.AsSpan(0,start).TrimEnd();
            var after=window.AsSpan(start+title.Length).TrimStart();
            if((before.IsEmpty||IsTitleSeparator(before[^1]))&&(after.IsEmpty||IsTitleSeparator(after[0])))
                return true;
        }
        return false;

        static bool IsTitleSeparator(char value)=>value is '-' or '–' or '—' or '|' or '·' or '｜';
    }

    internal static bool AudioTabLabel(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return false;
        var label=value.Trim();
        ReadOnlySpan<string> hints=["Audio playing","Playing audio","This tab is playing audio",
            "正在播放音频","音频正在播放","音频播放中","正在播放音訊","音訊正在播放","音訊播放中",
            "正播放音訊","此标签页正在播放音频","此分頁正在播放音訊",
            "正在播放聲音","正在播放声音"];
        foreach(var hint in hints)
            if(label.Equals(hint,StringComparison.OrdinalIgnoreCase)||
                label.StartsWith(hint+" - ",StringComparison.OrdinalIgnoreCase)||
                label.EndsWith(" - "+hint,StringComparison.OrdinalIgnoreCase)||
                label.EndsWith("，"+hint,StringComparison.OrdinalIgnoreCase)||
                label.EndsWith(", "+hint,StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    internal static bool AudioTabButton(string? value)=>value?.Trim().ToLowerInvariant() is
        "mute tab" or "mute this tab" or "mute site" or "将标签页静音" or "将此标签页静音" or
        "静音标签页" or "标签页静音" or "对此标签页静音" or "将此网站静音" or "將分頁設為靜音" or
        "將這個分頁靜音" or "將分頁靜音";

    // Gecko may expose a second, hidden document alongside the actual page.
    internal static bool UseVisibleDocument(int documents,int visibleCount)=>
        documents>1&&visibleCount==1;

    // A browser may briefly withdraw its session while switching tracks.
    // Do not let a different, paused player steal the handoff during that gap.
    internal static bool AwaitBrowserTrack(string previous,string next,bool nextPlaying,long now,long lastRead)=>
        !nextPlaying&&previous!=next&&MediaRules.WithinMediaMetadataGrace(now,lastRead)&&
        MediaRules.IsBrowser(previous);

    internal static bool MinimizedGeckoPage(bool gecko,bool minimized,bool editing,bool addressPresent,
        int documents,int visibleCount)=>gecko&&minimized&&!editing&&!addressPresent&&
            documents>1&&visibleCount==0;

    // A background tab must have its own previously verified identity. A title,
    // browser process, or the currently selected tab's URL alone is insufficient.
    internal static bool SameAudibleTab(int[]? confirmed,int[]? playing,bool sameWindow,
        bool selected,bool hiddenGeckoPage,int audibleCount,bool complete)=>
        sameWindow&&complete&&audibleCount==1&&(!selected||hiddenGeckoPage)&&
        confirmed is {Length:>0}&&playing is {Length:>0}&&confirmed.AsSpan().SequenceEqual(playing);

    // The address bar always belongs to the selected tab.
    internal static int PickWindow(IReadOnlyList<BrowserWindowEvidence> windows,bool scanComplete)
    {
        var titleMatch=-1;
        var audibleMatch=-1;
        var audibleTabs=0;
        var complete=scanComplete;
        for(var i=0;i<windows.Count;i++)
        {
            var window=windows[i];
            complete&=window.Complete;
            audibleTabs+=window.AudibleTabs;
            if(window.SelectedAudible||window.VerifiedAudio)audibleMatch=i;
            if(window.TitleMatches)
            {
                if(titleMatch!=-1)return -1;
                titleMatch=i;
            }
        }
        if(titleMatch>=0)
        {
            var matched=windows[titleMatch];
            if(matched.Site!=BrowserMediaSite.Unknown&&matched.SelectedAudible&&!matched.VerifiedAudio)return titleMatch;
        }
        if(complete&&audibleTabs==1&&audibleMatch>=0&&windows[audibleMatch].Site!=BrowserMediaSite.Unknown)
            return audibleMatch;
        if(titleMatch>=0)
            return complete&&audibleTabs==0&&windows[titleMatch].Site!=BrowserMediaSite.Unknown?titleMatch:-1;
        if(complete&&audibleTabs==0&&windows.Count==1&&windows[0] is
            {Site:not BrowserMediaSite.Unknown,Tabs:1} only&&(only.Foreground||only.PreviouslyVerified))
            return 0;
        return -1;
    }
}
