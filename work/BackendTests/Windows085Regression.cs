using System.Text.Json;
using LumiBar;

internal static class Windows085Regression
{
    internal static void Run(Action<bool,string> check)
    {
        var now=DateTimeOffset.UtcNow;
        var warning=new WeatherAlert("1","大风","blue","","","","","",now.AddHours(-1),null,now.AddHours(1));
        var old=new Forecast(4,2,3,40,9,18,null,[],[],now.LocalDateTime,null,null,null,null,"和风天气",Alerts:[warning]);
        var clear=WeatherAlerts.MergeSnapshot(old with{Alerts=[]},old,now);
        check(clear.Alerts?.Count==0&&clear.Updated==old.Updated,"085 explicit all-clear keeps observation timestamp");
        check(WeatherAlerts.MergeSnapshot(old with{Alerts=null},old,now).Alerts?.Count==1&&
            WeatherAlerts.MergeSnapshot(old with{Alerts=[],ProviderNote=["alerts: timeout"]},old,now).Alerts?.Count==1&&
            !WeatherAlerts.ValidSnapshot([null!]),"085 incomplete alert updates cannot clear a valid warning");
        check(WeatherAlerts.Current([warning,warning with{Cancelled=true}],now).Count==0,
            "085 cancellation wins same ID and timestamp");
        check(WeatherAlerts.MergeSnapshot(old with{Alerts=null},old,now.AddHours(2)).Alerts?.Count==0,
            "085 failed alert refresh never restores expired warnings");
        bool Keep(string source,PlaybackKind kind,BrowserMediaSite site,BrowserMediaSite challenger,bool strict=true)=>
            MediaRules.PreserveMusic(source,kind,site,PlaybackKind.Unknown,challenger,strict);
        check(Keep("cloudmusic.exe",PlaybackKind.Unknown,default,BrowserMediaSite.Video)&&
            Keep("QQMusic.exe",PlaybackKind.Music,default,BrowserMediaSite.Checking),"085 preserve confirmed desktop music while checking browser or watching videos");
        check(!Keep("cloudmusic.exe",PlaybackKind.Music,default,BrowserMediaSite.Music)&&
            !Keep("Spotify.exe",PlaybackKind.Music,default,BrowserMediaSite.MusicServiceLabel,false),
            "085 trusted web music takes over in both policies");
        check(Keep("msedge.exe",PlaybackKind.Music,BrowserMediaSite.Music,BrowserMediaSite.Video)&&
            !Keep("msedge.exe",PlaybackKind.Music,BrowserMediaSite.Video,BrowserMediaSite.Video)&&
            !Keep("unknown",PlaybackKind.Unknown,default,BrowserMediaSite.Video),"085 don't pin arbitrary players or videos");
        var track=new LyricLibraryEntry("test","Orchard","Green Garden","Riverside","QQMusic",170,now);
        LyricLine[] Cue(int count)=>Enumerable.Range(1,40).Select(i=>new LyricLine(i*4,$"Line {i}",
            i<=count?[new(i*4,i*4+1,"Line "),new(i*4+1,i*4+2,$"{i}")]:null)).ToArray();
        var candidate=new LyricCandidate(track.Title,track.Artist,track.Album,170,"QQ",Cue(24));
        foreach(var pair in new[]{("Radio Edit","Remix"),("Sped Up","Slowed"),("加速版","慢速版"),("TV Size","Extended Mix")})
            check(!LyricMatchScore.SameVersion(track with{Album=pair.Item1},candidate with{Album=pair.Item2}),"085 distinguish "+pair.Item1);
        check(LyricMatchScore.SameVersion(track with{Album="Sped Up"},candidate with{Album="加速版"}),"085 localized same recording");
        LyricCandidate Credits(string artist,string album,double start=0)=>candidate with{
            Lines=[new(start,"演唱："+artist),new(start+1,"专辑："+album),..Cue(40).Select(x=>x with{Translation="译文"})]};
        var bad=Credits("Other Artist","Another Album");
        check(!LyricMatchScore.Compare(track,bad).Automatic&&LyricMatchScore.PickTextPreview(track,[bad])==null&&
            LyricMatchScore.PickAutomatic(track,[bad,candidate],true)==candidate,"085 conflicting opening credits block auto selection and text preview");
        check(!LyricMatchScore.CreditConflict(track,Credits("Other Artist",track.Album))&&
            !LyricMatchScore.CreditConflict(track,Credits("Other Artist / Green Garden","Another Album"))&&
            !LyricMatchScore.CreditConflict(track,Credits("Other Artist","Another Album",55))&&
            !LyricMatchScore.CreditConflict(track,bad with{ArtistAliases=["Other Artist"]})&&
            !LyricMatchScore.CreditConflict(track,Credits("中文艺人","唱片")),"085 partial metadata aliases and co-performers remain eligible");
        var header=Lrc.Parse("[ar:Other Artist]\n[al:Another Album]\n[00:08]Text");
        var joined=Lrc.Parse("[00:00]歌手：Other Artist\n[00:00]专辑：Another Album\n[00:08]Text");
        check(header.Count==1&&LyricMatchScore.CreditConflict(track,candidate with{Lines=header.ToArray()})&&
            LyricMatchScore.CreditConflict(track,candidate with{Lines=joined.ToArray()}),"085 same-time and non-timed credits are checked outside playback");
        var plain=candidate with{Lines=Cue(0)};
        check(LyricTranslation.Fill(track,plain,[bad]).All(x=>x.Translation==null)&&
            LyricTranslation.FillWordTiming(track,plain,[bad]).All(x=>x.Words==null),"085 rejected donors cannot supply translations or timing");
        check((track with{Lines=Cue(1)}) is {HasWords:true,DisplayAsWordTimed:false}&&
            !(track with{Lines=Cue(23)}).DisplayAsWordTimed&&(track with{Lines=Cue(24)}).DisplayAsWordTimed&&
            LyricMatchScore.Compare(track,candidate with{Lines=Cue(1)}).Reason.Contains("1/40"),"085 sparse words stay exportable while coverage governs the badge");
        var dir=Directory.CreateTempSubdirectory("lumibar085-");
        try
        {
            var identity=WeatherRequestIdentity.From(new City("test",22,117),"Auto","https://example.org");
            var file=Path.Combine(dir.FullName,identity.CacheName(old.Source));
            AtomicStore.Write(file,JsonSerializer.Serialize(old));
            AtomicStore.Write(file,JsonSerializer.Serialize(clear));
            check(WeatherCache.Read(dir.FullName,identity,null)?.Alerts?.Count==0,"085 offline cache reads latest all-clear with same weather time");
            var folder=Path.Combine(dir.FullName,"library");
            var library=new LyricLibraryStore(folder);
            var pending=new PendingLyricSave(null,track with{Lines=Cue(24),Source="QQ"});
            File.WriteAllText(folder,"block writes");
            bool failed=false;
            try{pending.Retry(library);}catch(IOException){failed=true;}
            File.Delete(folder);
            var placeholder=library.Observe(track.Key,track.Title,track.Artist,track.Album,track.Player,track.Duration);
            check(pending.CanResume(placeholder)&&!pending.CanResume(placeholder with{MatchEpoch=2})&&
                !pending.CanResume(placeholder with{Deleted=true}),"085 retry after re-observation keeps the new placeholder but respects clears and deletes");
            var saved=pending.Retry(library);
            check(failed&&new LyricLibraryStore(folder).Find(track.Key)?.DisplayAsWordTimed==true,"085 failed first write retries to disk");
            var upgrade=new PendingLyricSave(saved,saved with{Lines=Cue(40)});
            var manual=library.Replace(saved,saved with{Locked=true,ManualSource=true,Lines=Cue(0)});
            bool conflict=false;
            try{upgrade.Retry(library);}catch(LyricLibraryConflictException){conflict=true;}
            check(conflict&&ReferenceEquals(library.Find(track.Key),manual),"085 save retry cannot overwrite newer manual edits");
        }
        finally{dir.Delete(true);}
    }
}
