using LumiBar;

internal static class MediaPortRegression
{
    internal static void Run(Action<bool,string> check)
    {
        var issued=new DateTimeOffset(2026,11,30,0,0,0,TimeSpan.Zero);
        check(MediaRules.RetainDuration(0,123)==123,"Seek retains duration only for matching metadata");
        check(MediaRules.RetainDuration(double.NaN,double.PositiveInfinity)==0,"Unusable media durations remain unknown");
        check(MediaRules.RetainDuration(64,123)==64,"A valid new timeline duration supersedes the last report");
        check(MediaRules.SeekConfirmed(5.4,issued.AddSeconds(4),issued,true,double.NaN),"Seek confirmation tolerates live advancement with invalid playback speed");
        check(!MediaRules.SeekConfirmed(5.4,issued.AddSeconds(4),issued,false,double.NaN),"A paused timeline cannot advance beyond the seek target");
        check(!MediaRules.SeekConfirmed(double.NaN,issued.AddSeconds(4),issued,true,1),"A nonfinite seek result cannot confirm a transport command");
        check(MediaRules.BrowserLyricsBlocked("chrome.exe",PlaybackKind.Unknown,true),"Strict browser lyrics require confirmed music");
        check(MediaRules.BrowserLyricsBlocked("chrome.exe",PlaybackKind.Music,false),"A browser calling an unverified session Music does not create lyrics");
        check(!MediaRules.BrowserLyricsBlocked("msedge.exe",PlaybackKind.Unknown,true,BrowserMediaSite.Music),"A verified music site can supply lyrics without a Windows playback type");
        check(!MediaRules.BrowserLyricsBlocked("chrome.exe",PlaybackKind.Music,false,BrowserMediaSite.MusicServiceLabel)&&
            MediaRules.BrowserLyricsBlocked("chrome.exe",PlaybackKind.Music,true,BrowserMediaSite.MusicServiceLabel),"The browser setting can require a site address rather than a service label");
        check(MediaRules.BrowserLyricsBlocked("chrome.exe",PlaybackKind.Music,false,BrowserMediaSite.Video)&&
            MediaRules.BrowserLyricsBlocked("chrome.exe",PlaybackKind.Video,false,BrowserMediaSite.Music),"Explicit video evidence overrides conflicting music metadata");
        check(BrowserMediaSites.FromAddress("https://www.bilibili.com/video/BV1")==BrowserMediaSite.Video&&
            BrowserMediaSites.FromAddress("https://www.youtube.com/watch?v=a")==BrowserMediaSite.Video&&
            BrowserMediaSites.FromAddress("v.qq.com/x/page/example.html")==BrowserMediaSite.Video,
            "Bilibili, regular YouTube and Tencent Video are video sites");
        check(BrowserMediaSites.FromAddress("https://music.163.com/#/song?id=1")==BrowserMediaSite.Music&&
            BrowserMediaSites.FromAddress("https://y.qq.com/n/ryqq/songDetail/example")==BrowserMediaSite.Music&&
            BrowserMediaSites.FromAddress("https://music.youtube.com/watch?v=a")==BrowserMediaSite.Music,
            "NetEase Cloud Music, QQ Music and the dedicated YouTube Music site are music sites");
        check(BrowserMediaSites.FromAddress("https://music.163.com/#/mv?id=1")==BrowserMediaSite.Video&&
            BrowserMediaSites.FromAddress("https://y.qq.com/n/ryqq/mv/example")==BrowserMediaSite.Video&&
            BrowserMediaSites.FromAddress("https://music.163.com.other.example/song")==BrowserMediaSite.Unknown&&
            BrowserMediaSites.FromAddress("https://music.163.com@other.example/song")==BrowserMediaSite.Unknown,
            "Music-site videos and misleading host strings are not treated as songs");
        check(BrowserMediaSites.FromGeckoDocument("https://music.163.com/#/discover/recommend/taste")==BrowserMediaSite.Music&&
            BrowserMediaSites.FromGeckoDocument("https://music.163.com/#/song?id=1")==BrowserMediaSite.Music&&
            BrowserMediaSites.FromGeckoDocument("https://music.163.com/#/my/m/music/playlist?id=1")==BrowserMediaSite.Music&&
            BrowserMediaSites.FromGeckoDocument("https://open.spotify.com/track/123")==BrowserMediaSite.Music,
            "Gecko's committed document URL can identify recommendations, favorites and multiple music services");
        check(BrowserMediaSites.FromGeckoDocument("https://www.bilibili.com/video/BV1")==BrowserMediaSite.Video&&
            BrowserMediaSites.FromGeckoDocument("https://music.163.com/#/mv?id=1")==BrowserMediaSite.Video&&
            BrowserMediaSites.FromGeckoDocument("music.163.com/#/song?id=1")==BrowserMediaSite.Unknown&&
            BrowserMediaSites.FromGeckoDocument("about:blank")==BrowserMediaSite.Unknown&&
            BrowserMediaSites.FromGeckoDocument("https://music.163.com@other.example/#/song?id=1")==BrowserMediaSite.Unknown,
            "Gecko document evidence preserves video exclusion and requires a genuine absolute URL");
        check(BrowserMediaSites.FromMetadata("QQ 音乐人视频精选","artist")==BrowserMediaSite.Unknown&&
            BrowserMediaSites.FromMetadata("网易云音乐")==BrowserMediaSite.MusicServiceLabel&&
            BrowserMediaSites.FromMetadata(null,"网易云音乐","QQ音乐")==BrowserMediaSite.Unknown&&
            BrowserMediaSites.FromMetadata("https://music.163.com","YouTube")==BrowserMediaSite.Video,
            "Labels require exact evidence and video wins conflicts");
        check(BrowserMediaSites.CaptionMatches("Current song","Current song - Microsoft Edge")&&
            !BrowserMediaSites.CaptionMatches("Current","Current song - Microsoft Edge")&&
            !BrowserMediaSites.CaptionMatches("Background song","Another tab - Chrome"),"A browser address can only be used with a matching tab title");
        var silent=new BrowserWindowEvidence(BrowserMediaSite.Unknown,false,true,false,5,0,false,true);
        var music=new BrowserWindowEvidence(BrowserMediaSite.Music,false,false,false,7,1,true,true);
        var video=music with{Site=BrowserMediaSite.Video};
        check(BrowserMediaSites.PickWindow([silent,music],true)==1&&
            BrowserMediaSites.PickWindow([silent,video],true)==1&&
            BrowserMediaSites.PickWindow([silent,music with{TitleMatches=true,AudibleTabs=0,SelectedAudible=false}],true)==1,
            "An audible selected tab in another browser window is attributed without focus or song caption");
        check(BrowserMediaSites.PickWindow([silent,music],false)<0&&
            BrowserMediaSites.PickWindow([silent with{Complete=false},music],true)<0&&
            BrowserMediaSites.PickWindow([silent with{AudibleTabs=1},music],true)<0&&
            BrowserMediaSites.PickWindow([video,music],true)<0&&
            BrowserMediaSites.PickWindow([music with{SelectedAudible=false}],true)<0,
            "Missing, ambiguous or background-only audio evidence never inherits the selected tab address");
        check(BrowserMediaSites.PickWindow([video,music with{TitleMatches=true}],true)==1&&
            BrowserMediaSites.PickWindow([silent with{TitleMatches=true},music],true)==1&&
            BrowserMediaSites.PickWindow([silent with{TitleMatches=true,AudibleTabs=1},music],true)<0&&
            BrowserMediaSites.PickWindow([music with{TitleMatches=true},video with{TitleMatches=true}],true)<0,
            "A matching active caption resolves competing audio while conflicting or unreadable titles stay unknown");
        var silentTitle=music with{TitleMatches=true,AudibleTabs=0,SelectedAudible=false};
        check(BrowserMediaSites.PickWindow([silentTitle],false)<0&&
            BrowserMediaSites.PickWindow([silentTitle,silent with{Complete=false}],true)<0,
            "A silent title match cannot bypass an incomplete browser scan");
        check(BrowserMediaSites.CaptionMatches("Cherry Blossom Girl","Air — Cherry Blossom Girl - Chrome")&&
            BrowserMediaSites.AudioTabLabel("Sometimes - Audio playing")&&
            BrowserMediaSites.AudioTabLabel("音频正在播放 - 一个网页播放器")&&
            BrowserMediaSites.AudioTabLabel("Audio playing - Music player")&&
            BrowserMediaSites.AudioTabLabel("音频播放中")&&
            BrowserMediaSites.AudioTabLabel("歌名 - 音訊播放中")&&
            BrowserMediaSites.AudioTabLabel("Playing audio")&&BrowserMediaSites.AudioTabButton("静音标签页")&&
            !BrowserMediaSites.AudioTabLabel("not playing audio")&&!BrowserMediaSites.AudioTabButton("Unmute tab"),
            "Chromium and Gecko audio indicators recognize localized labels and full title boundaries");
        string[] musicAddresses=["music.migu.cn/v3/music/player","music.apple.com/us/album/record",
            "open.spotify.com/track/id","music.amazon.co.jp/albums/id","www.kugou.com/song/#hash=id",
            "kuwo.cn/play_detail/1","soundcloud.com/artist/track","music.youtube.com/watch?v=x"];
        check(musicAddresses.All(address=>BrowserMediaSites.FromAddress(address)==BrowserMediaSite.Music)&&
            BrowserMediaSites.FromAddress("www.miguvideo.com/mgs/website/v2/video?id=1")==BrowserMediaSite.Video&&
            BrowserMediaSites.FromAddress("music.migu.cn/v3/%76ideoDetail/1")==BrowserMediaSite.Video,
            "Trusted music sites share strict URL matching and stay separate from video routes");
        check(BrowserMediaSites.FromMetadata("咪咕音乐")==BrowserMediaSite.MusicServiceLabel&&
            BrowserMediaSites.FromMetadata("Amazon Music")==BrowserMediaSite.MusicServiceLabel&&
            BrowserMediaSites.FromMetadata("SoundCloud")==BrowserMediaSite.MusicServiceLabel&&
            MediaRules.BrowserLyricsBlocked("MSEdge",PlaybackKind.Music,true,BrowserMediaSite.MusicServiceLabel)&&
            !MediaRules.BrowserLyricsBlocked("MSEdge",PlaybackKind.Music,true,BrowserMediaSite.Music),
            "Strict mode still requires the selected audible tab's verified music URL");
        DuplicateLyricRegression.Run(check);
        check(BrowserMediaSites.UseVisibleDocument(2,1)&&BrowserMediaSites.UseVisibleDocument(4,1)&&
            !BrowserMediaSites.UseVisibleDocument(2,2)&&!BrowserMediaSites.UseVisibleDocument(2,0),
            "Firefox resolves one visible page beside hidden documents and rejects ambiguity");
        check(BrowserMediaSites.AwaitBrowserTrack("MSEdge",BrowserApplicationIds.StandardFirefoxId,false,1550,1000)&&
            BrowserMediaSites.AwaitBrowserTrack("MSEdge","",false,2300,1000)&&
            !BrowserMediaSites.AwaitBrowserTrack("MSEdge","",false,3500,1000)&&
            !BrowserMediaSites.AwaitBrowserTrack("MSEdge",BrowserApplicationIds.StandardFirefoxId,true,1550,1000)&&
            !BrowserMediaSites.AwaitBrowserTrack("MSEdge","MSEdge",false,1100,1000)&&
            !BrowserMediaSites.AwaitBrowserTrack("cloudmusic.exe","MSEdge",false,1100,1000),
            "Browser track gaps ignore paused competitors only during the existing metadata grace period");
        check(BrowserMediaSites.MinimizedGeckoPage(true,true,false,false,2,0)&&
            !BrowserMediaSites.MinimizedGeckoPage(true,false,false,false,2,0)&&
            !BrowserMediaSites.MinimizedGeckoPage(true,true,false,true,2,0)&&
            !BrowserMediaSites.MinimizedGeckoPage(true,true,true,false,2,0),
            "Only a minimized Firefox window without contrary address evidence can reuse a hidden selected tab");
        int[] tabId=[42,781,9];
        check(BrowserMediaSites.SameAudibleTab(tabId,[42,781,9],true,false,false,1,true)&&
            BrowserMediaSites.SameAudibleTab(tabId,[42,781,9],true,true,true,1,true),
            "An already identified music tab can keep playing when unselected or minimized");
        check(!BrowserMediaSites.SameAudibleTab(tabId,[42,781,8],true,false,false,1,true)&&
            !BrowserMediaSites.SameAudibleTab(null,tabId,true,false,false,1,true)&&
            !BrowserMediaSites.SameAudibleTab([],[],true,false,false,1,true)&&
            !BrowserMediaSites.SameAudibleTab(tabId,tabId,false,false,false,1,true)&&
            !BrowserMediaSites.SameAudibleTab(tabId,tabId,true,false,false,2,true)&&
            !BrowserMediaSites.SameAudibleTab(tabId,tabId,true,false,false,1,false)&&
            !BrowserMediaSites.SameAudibleTab(tabId,tabId,true,true,false,1,true),
            "A new tab, different window, unconfirmed navigation or competing audio cannot borrow music proof");
        var background=music with{SelectedAudible=false,VerifiedAudio=true};
        check(BrowserMediaSites.PickWindow([background,silent],true)==0&&
            BrowserMediaSites.PickWindow([background,silent],false)<0&&
            BrowserMediaSites.PickWindow([background,video],true)<0&&
            BrowserMediaSites.PickWindow([background,silent with{Complete=false}],true)<0,
            "A verified background player still needs one sound source across a complete scan");
        GeckoBrowserIdentity(check);
        BrowserLibrary(check);
        check(!MediaRules.CanObserveLyrics(0,PlaybackKind.Music,false)&&!MediaRules.CanObserveLyrics(double.NaN,PlaybackKind.Music,false),"Unconfirmed timeline cannot create a zero-duration lyric entry");
        check(!MediaRules.CanObserveLyrics(123,PlaybackKind.Video,false)&&!MediaRules.CanObserveLyrics(123,PlaybackKind.Unknown,true),"Video and blocked browser sessions stay out of the lyric library");
        check(MediaRules.CanObserveLyrics(123,PlaybackKind.Unknown,false),"Unknown desktop playback with a known duration can enter the library");
        check(MediaRules.ArtworkMatchesPreviousAlbum([1,2,3],[1,2,3])&&!MediaRules.ArtworkMatchesPreviousAlbum([1,2,3],[1,2,4]),"Only byte-identical late artwork is identified as a previous album cover");
        check(MediaRules.GuardPreviousArtwork(true,false,"","")&&
            MediaRules.GuardPreviousArtwork(true,false,"Voyage","")&&
            MediaRules.GuardPreviousArtwork(true,false,"","Voyage"),
            "Browser track changes guard the previous thumbnail even before album metadata is available");
        check(!MediaRules.GuardPreviousArtwork(true,true,"Voyage","VOYAGE")&&
            !MediaRules.GuardPreviousArtwork(false,false,"Voyage","")&&
            MediaRules.GuardPreviousArtwork(false,false,"Voyage","Arrival"),
            "Confirmed artwork reuse and desktop cross-album guards keep their existing behavior");
        var originalPixels=Enumerable.Repeat(new byte[]{90,100,110,255},32).SelectMany(pixel=>pixel).ToArray();
        var reencodedPixels=Enumerable.Repeat(new byte[]{92,98,111,255},32).SelectMany(pixel=>pixel).ToArray();
        var changedCover=reencodedPixels.ToArray();
        changedCover[0]=changedCover[4]=220;
        check(MediaRules.SameArtworkPixels(originalPixels,reencodedPixels)&&
            !MediaRules.SameArtworkPixels(originalPixels,changedCover)&&
            !MediaRules.SameArtworkPixels(originalPixels,[]),
            "Cover comparison detects light re-encoding but rejects visibly different artwork and missing pixel data");
        check(Lrc.Parse("[００:０１]bad\n[00:02]good").Single().Text=="good","Non-ASCII LRC time digits are skipped safely");
        TimedProviderRows(check);
        AutomaticSaveRace(check);
    }

    private static void GeckoBrowserIdentity(Action<bool,string> check)
    {
        var firefox=BrowserApplicationIds.StandardFirefoxId;
        var privateFirefox=firefox+";PrivateBrowsingAUMID";
        check(MediaLabels.Player(firefox)=="Firefox"&&MediaLabels.Player(privateFirefox.ToLowerInvariant())=="Firefox"&&
            MediaLabels.Player("ZenBrowser.Sample")=="Zen Browser"&&MediaLabels.Player("msedge.exe")=="Microsoft Edge",
            "Browser session names are readable for Firefox hashes and normal browser IDs");
        check(BrowserApplicationIds.MatchesWindow("ZenBrowser.app","zen-browser",()=>null)&&
            BrowserApplicationIds.MatchesWindow("MicrosoftEdge.App","msedge",()=>null)&&
            !BrowserApplicationIds.MatchesWindow("ZenBrowser.app","firefox",()=>null),
            "Zen and Edge application aliases bind to their own process family");
        check(MediaRules.IsBrowser(firefox)&&MediaRules.IsBrowser(privateFirefox)&&
            !MediaRules.IsBrowser("0123456789ABCDEF")&&!MediaRules.IsBrowser(firefox+";Other"),
            "Firefox taskbar IDs recognize its private variant without treating arbitrary hashes as browsers");
        check(MediaRules.BrowserLyricsBlocked(privateFirefox,PlaybackKind.Music,false)&&
            !MediaRules.BrowserLyricsBlocked(firefox,PlaybackKind.Music,false,BrowserMediaSite.Music),
            "Firefox web playback enters the library only with allowed music evidence");

        var browserFolder=Path.Combine(Path.GetTempPath(),"gecko-browser");
        var firefoxFolder=Path.Combine(browserFolder,"firefox");
        var zenFolder=Path.Combine(browserFolder,"zen");
        const string registeredZen="ABCDEFABCDEFABCD";
        var ids=new Dictionary<string,HashSet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            [firefox]=new(StringComparer.OrdinalIgnoreCase){firefoxFolder},
            [registeredZen]=new(StringComparer.OrdinalIgnoreCase){zenFolder}
        };
        check(BrowserApplicationIds.MatchesRegisteredExecutable(privateFirefox,Path.Combine(firefoxFolder,"firefox.exe"),ids)&&
            BrowserApplicationIds.MatchesRegisteredExecutable(registeredZen,Path.Combine(zenFolder,"zen.exe"),ids)&&
            !BrowserApplicationIds.MatchesRegisteredExecutable(firefox,Path.Combine(zenFolder,"zen.exe"),ids)&&
            !BrowserApplicationIds.MatchesRegisteredExecutable(firefox,Path.Combine(firefoxFolder,"other.exe"),ids)&&
            BrowserApplicationIds.TaskbarId("ABCDEFABCDEFXYZ0")==null,
            "Each registered Gecko ID binds only to a recognized browser executable in its own registered installation");
    }

    private static void TimedProviderRows(Action<bool,string> check)
    {
        var absolute=TimedLyrics.ParseTtml("<tt><body><p begin='12s'><span begin='12.2s' end='13s'>word</span></p></body></tt>");
        var relative=TimedLyrics.ParseTtml("<tt><body><p begin='12s'><span begin='0.2s' end='1s'>word</span></p></body></tt>");
        check(absolute.Single().Words?.Single().Start==12.2&&relative.Single().Words?.Single().Start==12.2,
            "Unnamespaced TTML without paragraph end preserves both absolute and relative word timestamps");
        using var json=System.Text.Json.JsonDocument.Parse("""
            {"lrclist":[{"time":"1","lineLyric":"歌词翻译由酷我提供"},{"time":"1","lineLyric":"first"},
            {"time":"2","lineLyric":"第一句"},{"time":"2","lineLyric":"second 中文"},
            {"time":"3","lineLyric":"第二句"},{"time":"3","lineLyric":"third"},{"time":"4","lineLyric":"第三句"}]}
            """);
        var kuwo=OnlineLyricCatalog.ParseKuwoLyrics(json.RootElement);
        check(kuwo.Length==4&&kuwo[0].Text=="first"&&kuwo[1].Text.Contains("second 中文"),
            "Ambiguous shifted Kuwo translation falls back to original timed rows");
        var language=Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("""
            {"content":[{"type":1,"lyricContent":[["第三秒"],["无效行"],["第一秒"]]}]}
            """));
        var krc=OnlineLyricCatalog.ParseKugouKrc($"[language:{language}]   \r\n[3000,500]<0,300,0>third\r\n[2000,0]bad\r\n[1000,500]<0,300,0>first");
        check(krc.Length==2&&krc[0].Text=="first"&&krc[0].Translation=="第一秒"&&krc[1].Translation=="第三秒",
            "Kugou translation uses original timed row indices through dropped and sorted rows");
    }

    private static void AutomaticSaveRace(Action<bool,string> check)
    {
        var dir=Directory.CreateTempSubdirectory("lumibar-match-race-");
        try
        {
            var library=new LyricLibraryStore(dir.FullName);
            LyricLibraryEntry Empty(string key)=>library.Observe(key,"A title","Artist","","Native",150);
            var initial=Empty("match");
            library.Replace(initial,initial with{Duration=151});
            var saved=LyricMatchCommit.Save(library,initial,[new(1,"First line")],"LRCLIB",true,default);
            check(saved is {HasLyrics:true,Duration:151,AutomaticMatchRevision:LyricMatchScore.AutomaticMatchRevision},
                "Automatic first-match save retries once against a newer metadata-only row");
            var editing=Empty("editing");
            var edit=library.Replace(editing,editing with{Locked=true,Source="手动编辑",Lines=[new(2,"My edit")]});
            var result=LyricMatchCommit.Save(library,editing,[new(1,"Different")],"LRCLIB",true,default);
            check(ReferenceEquals(result,edit)&&library.Find(edit.Key)?.Lines?.Single().Text=="My edit",
                "Automatic first-match save preserves a concurrent manual lyric edit");
            var deleting=Empty("deleting");
            library.Delete(deleting,()=>{});
            check(LyricMatchCommit.Save(library,deleting,[new(1,"No resurrection")],"LRCLIB",true,default) is {Deleted:true},
                "Automatic first-match save does not resurrect a deleted lyric");
        }
        finally
        {
            foreach(var file in dir.EnumerateFiles())file.Delete();
            dir.Delete();
        }
    }

    private static void BrowserLibrary(Action<bool,string> check)
    {
        var dir=Path.Combine(Path.GetTempPath(),"lumibar-browser-test-"+Guid.NewGuid().ToString("N"));
        try
        {
            var store=new LyricLibraryStore(dir);
            var old=store.Observe("old-video","Video","","","chrome.exe",120);
            var lookedUp=store.Replace(old,old with{Source="同步歌词 · 网易云音乐",Lines=[new(0,"Wrong lookup")]});
            var manual=store.Observe("imported","Manual","","","msedge.exe",120);
            store.Replace(manual,manual with{Source="本地 LRC 歌词",Lines=[new(0,"Manual")]});
            store.Observe("native","Native song","","","cloudmusic.exe",120);
            store.Observe("old-music","Older web song","","music.163.com","chrome.exe",120);
            store.Observe("confirmed","Web song","","","msedge.exe",120,confirmedBrowserMusic:true);
            var firefox=BrowserApplicationIds.StandardFirefoxId;
            store.Observe("firefox-video","A video","","",firefox,120);
            store.Observe("firefox-private-video","A private video","","",firefox+";PrivateBrowsingAUMID",120);
            store.Observe("firefox-web","A web song","https://music.163.com","",firefox,120);
            var local=store.Observe("firefox-imported","Imported lyrics","","",firefox,120);
            store.Replace(local,local with{Source="本地 LRC 歌词",Lines=[new(0,"My import")]});
            var reopened=new LyricLibraryStore(dir);
            check(reopened.List().Select(item=>item.Key).ToHashSet().SetEquals(
                ["imported","native","confirmed","old-music","firefox-web","firefox-imported"])&&
                reopened.Find("old-video")?.Source==lookedUp.Source&&reopened.Find("firefox-video")!=null&&
                reopened.Find("firefox-private-video")!=null,
                "Legacy unverified web rows stay on disk but out of the lyric library; manual and desktop rows remain");
            reopened.Observe("old-video","Video","","","chrome.exe",120,confirmedBrowserMusic:true);
            check(new LyricLibraryStore(dir).List().Any(item=>item.Key=="old-video"&&item.HasLyrics),
                "Replaying a genuine web song can confirm and restore its existing row");
        }
        finally
        {
            if(Directory.Exists(dir))
            {
                foreach(var file in Directory.EnumerateFiles(dir))File.Delete(file);
                Directory.Delete(dir);
            }
        }
    }
}
