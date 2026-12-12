using LumiBar;

internal static class Windows087Regression
{
    internal static void Run(Action<bool,string> check)
    {
        check(FramePacing.Interval(true,false,false,false,false,false)==250,"087 static panels use idle rate");
        check(FramePacing.Interval(true,false,false,true,false,false)==16&&FramePacing.Interval(true,true,false,false,false,false)==16,
            "087 playing preview and media keep full rate");
        check(FramePacing.Interval(false,true,true,true,true,true)==250&&FramePacing.Interval(true,false,true,false,false,false)==16,
            "087 display sleep overrides fast path and hover stays responsive");
        var folder=Path.Combine(Path.GetTempPath(),"LumiBar087-"+Guid.NewGuid().ToString("N"));
        var store=new LyricLibraryStore(folder);
        try
        {
            var start=DateTimeOffset.UtcNow;
            var zero=MediaRules.TrackKey("cloud","title","artist","album",0);
            var choice=store.Observe(zero,"title","artist","album","cloud",0);
            var receipt=new LyricAdoption("key","source",93,"okay",start);
            choice=store.Replace(choice,choice with{Locked=true,ManualSource=true,Adoption=receipt,Source="source",
                Lines=[new(20,"line",Translation:"译文")],ExcludedLyrics=["other"]});
            LyricLibraryEntry Song(double length)=>new(MediaRules.TrackKey("cloud","title","artist","album",length),
                "title","artist","album","cloud",length,DateTimeOffset.UtcNow,TimelineVerified:true);
            var full=Song(182);
            check(!store.PromoteChoice(Song(30),start,false),"087 preview stays separate");
            check(!store.PromoteChoice(full,start.AddMinutes(1),false),"087 stale session not promoted");
            check(!store.PromoteChoice(full with{Album="live"},start,false),"087 no album mismatch");
            check(!store.PromoteChoice(full with{TimelineVerified=false},start,false),"087 wait for verified clock");
            check(!store.PromoteChoice(full,start,true),"087 existing offset protected");
            var live=Song(240);
            var locked=store.Observe(live.Key,live.Title,live.Artist,live.Album,live.Player,live.Duration);
            store.Replace(locked,locked with{Locked=true,Source="user"});
            check(!store.PromoteChoice(live,start,false)&&store.Find(live.Key)?.Source=="user","087 protect both choices");
            check(store.PromoteChoice(full,start,false,offsetOnly:false)==true,"087 initial handoff before archive retry fixture");
            var laterStart=DateTimeOffset.UtcNow;
            var flagged=store.Observe(zero,"title","artist","album","cloud",0);
            store.Replace(flagged,flagged.SetExcluded("skip",true));
            var next=Song(220);
            var warning=false;
            using(var hold=File.Open(Path.Combine(folder,LyricLibraryStore.FileToken(zero)+".json"),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                check(store.PromoteChoice(next,laterStart,false,true,_=>warning=true)&&store.Find(next.Key)?.ExcludedLyrics?.Contains("skip")==true,
                    "087 exclusion alone survives provisional handoff");
                check(!OperatingSystem.IsWindows()||warning,"087 locked provisional file reports archive warning separately");
                check(new LyricLibraryStore(folder).List().All(row=>row.Key!=zero),"087 archive failure never adds duplicate visible song");
            }
            check(store.PromoteChoice(next,laterStart,false,true)&&store.Find(zero)==null,"087 retry archives old key without deleting next version");
            check(store.PromoteChoice(Song(191),laterStart,false,true),"087 per-song offset alone can transfer on clock confirmation");
            var placeholder=store.Observe(full.Key,full.Title,full.Artist,full.Album,full.Player,full.Duration);
            check(placeholder.Locked,"087 hand off same recording on clock confirmation");
            var fresh=new LyricLibraryStore(folder);
            var saved=fresh.Find(full.Key);
            check(saved is {TimelineVerified:true,Locked:true,ManualSource:true}&&saved.Adoption==receipt&&
                saved.Lines?[0].Translation=="译文"&&saved.ExcludedLyrics?.Contains("other")==true,"087 handoff survives restart with receipt and exclusions");
            check(fresh.List().Count(item=>item.Key==zero||item.Key==full.Key)==1&&!fresh.PromoteChoice(full,start,false),"087 single visible choice, repeat idempotent");
            try{store.Replace(choice,choice with{Source="stale"});check(false,"087 stale write");}
            catch(LyricLibraryConflictException){check(true,"087 stale lookup cannot overwrite promoted recording");}
        }
        finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }
}
