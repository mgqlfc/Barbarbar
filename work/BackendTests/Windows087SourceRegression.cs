using LumiBar;

internal static class Windows087SourceRegression
{
    internal static void Run(Action<bool,string> check)=>RunAsync(check).GetAwaiter().GetResult();

    private static async Task RunAsync(Action<bool,string> check)
    {
        var now=DateTimeOffset.UtcNow;
        var track=new LyricLibraryEntry("first","Harbor","North","Evening","Player",170,now);
        var lines=Enumerable.Range(1,40).Select(i=>new LyricLine(i*4,$"Verse {i}")).ToArray();
        var plain=new LyricCandidate(track.Title,track.Artist,track.Album,track.Duration,"LRCLIB",lines,"100");
        var timed=plain with{Source=OnlineLyricCatalog.NeteaseName,CatalogId="101",
            Lines=lines.Select(line=>line with{Translation="译 "+line.Text,
                Words=[new(line.Seconds,line.Seconds+.5,"Verse "),new(line.Seconds+.5,line.Seconds+1,line.Text[6..])]}).ToArray()};
        var slow=new TaskCompletionSource<LyricSourceBatch>(TaskCreationOptions.RunContinuationsAsynchronously);
        var previews=new List<LyricCandidate>();
        var batchTask=LyricSourceSearch.Gather(track,LyricSource.Exact|LyricSource.Qq|LyricSource.Netease,
            source=>source switch
            {
                LyricSource.Exact=>slow.Task,
                LyricSource.Qq=>Task.FromResult(new LyricSourceBatch([plain],source,0)),
                _=>Task.FromException<LyricSourceBatch>(new TaskCanceledException())
            },default,previews.Add);
        check(!batchTask.IsCompleted&&previews.SequenceEqual([plain]),"087 trusted lyrics visible before a slow source finishes");
        slow.SetResult(new([plain with{CatalogId="102"}],LyricSource.Exact,0));
        var batch=await batchTask;
        check(previews.Count==1&&batch.Items.Length==2&&batch.Items[0].CatalogId=="102"&&batch.Failed==LyricSource.Netease,
            "087 stable final order, one preview and independent failure despite successful peers");
        previews.Clear();
        var marked=track.SetExcluded(LyricDecisions.Key(plain),true);
        await LyricSourceSearch.Gather(marked,LyricSource.Lrclib,source=>Task.FromResult(new LyricSourceBatch(
            [plain,plain with{Title="Harbor (Live)",CatalogId="201"},plain with{Album="Other",CatalogId="202"},
             plain with{Duration=250,CatalogId="203"}],source,0)),default,previews.Add);
        check(previews.Count==0,"087 no early display for wrong recording, flagged, weak or mismatched candidates");
        await LyricSourceSearch.Gather(track,LyricSource.Netease,source=>Task.FromResult(new LyricSourceBatch([timed],source,0)),
            default,previews.Add,allowWordTiming:false);
        check(previews.Count==1&&previews[0].Lines.All(line=>line.Words==null),"087 early display honors word timing preference");
        using(var cancel=new CancellationTokenSource())
        {
            var cancelled=false;
            try
            {
                await LyricSourceSearch.Gather(track,LyricSource.Qq,source=>
                {
                    cancel.Cancel();
                    return Task.FromResult(new LyricSourceBatch([plain],source,0));
                },cancel.Token,previews.Add);
            }
            catch(OperationCanceledException){cancelled=true;}
            check(cancelled&&previews.Count==1,"087 switching track cancels preview before publication");
        }

        var history=new LyricSourceAttempts();
        var entry=track with{Lines=lines,Source="同步歌词 · LRCLIB",Adoption=LyricAdoption.Capture(track,plain),
            AutomaticMatchRevision=LyricMatchScore.AutomaticMatchRevision};
        var needed=LyricSourceSearch.Needed(entry,true,false);
        history.Record(entry,batch with{Requested=LyricSource.All,Failed=LyricSource.Netease|LyricSource.Megalobiz},now);
        var plan=history.Plan(entry,needed,now);
        check(plan.Sources==LyricSource.Netease&&plan.Delay==TimeSpan.FromSeconds(3),
            "087 retry only failed capable source after three seconds");
        check(history.Plan(entry,needed,now.AddSeconds(4)).Delay==TimeSpan.Zero&&
            history.Plan(entry with{MatchEpoch=1},needed,now).Sources==needed&&
            history.Plan(entry with{Key="second"},needed,now).Sources==needed,"087 retry scoped to track and revision");
        history.Record(entry,new([],plan.Sources,plan.Sources),now.AddSeconds(4));
        check(history.Plan(entry,needed,now.AddSeconds(20)).Sources==0&&history.Plan(entry,needed,now.AddHours(4)).Sources==needed,
            "087 retry bounded when a provider stays down");
        var toggled=new LyricSourceAttempts();
        toggled.Record(entry,new([],LyricSource.All,0),now,checkedWords:false);
        check(toggled.Plan(entry,needed,now).Sources==0&&
            toggled.Plan(entry,needed,now,wantsWords:true).Sources==LyricSource.Words,
            "087 enabling word timing after a line-only search opens only word providers");
        var translated=entry with{Lines=lines.Select(line=>line with{Translation="译 "+line.Text}).ToArray()};
        check(LyricSourceSearch.Needed(translated,true,false)==LyricSource.Words&&
            LyricSourceSearch.Needed(translated,true,true)==0&&LyricSourceSearch.Needed(translated,false,false)==0&&
            LyricSourceSearch.Needed(entry with{Locked=true},true,false)==0,"087 no unnecessary searches after lock, offset or complete coverage");
        var enriched=LyricSourceSearch.Enrich(entry,[timed],false,true,false);
        check(enriched.HasWords&&enriched.HasTranslation&&LyricSourceSearch.Needed(enriched,true,false)==0,
            "087 recovered provider fills missing word timing and translations");
        var protectedEntry=LyricSourceSearch.Enrich(entry,[timed],false,true,true);
        check(!protectedEntry.HasWords&&protectedEntry.HasTranslation&&protectedEntry.Adoption==entry.Adoption&&
            protectedEntry.Lines!.Select(line=>line with{Translation=null,TranslationSource=null}).SequenceEqual(lines),
            "087 offset change preserves every original timestamp and receipt, allows aligned translations");

        var directory=Directory.CreateTempSubdirectory("lumibar087-local");
        try
        {
            var store=new LyricLibraryStore(directory.FullName);
            var row=store.Observe(track.Key,track.Title,track.Artist,track.Album,track.Player,track.Duration);
            store.Replace(row,row with{Source="本地 LRC 歌词",Lines=lines,Locked=true,ManualSource=true});
            var reopened=new LyricLibraryStore(directory.FullName);
            var imported=reopened.Find(track.Key)!;
            var current=LyricLocalVersions.Rank(imported,imported,[],true).Single();
            check(LyricLocalVersions.IsCurrent(imported,current)&&imported.Adoption==null&&current.Lines.Length==lines.Length,
                "087 offline imported file visible from reopened database without a synthetic receipt");
            var flagged=reopened.Replace(imported,imported.SetExcluded(LyricDecisions.Key(current),true));
            var undone=reopened.Replace(flagged,flagged.SetExcluded(LyricDecisions.Key(current),false));
            check(flagged.Excludes(current)&&!undone.Excludes(current)&&LyricLocalVersions.IsCurrent(undone,current)&&undone.Locked,
                "087 current local version keeps identity through mark and undo");
            var selected=entry with{Adoption=entry.Adoption! with{Percent=92}};
            var ranked=LyricLocalVersions.Rank(selected,selected,[plain,timed],true);
            check(ranked.Length==2&&LyricLocalVersions.IsCurrent(selected,ranked[0])&&ranked[1]==timed&&
                selected.Adoption.Percent==92&&LyricDecisions.Key(ranked[0])==selected.Adoption.Key,
                "087 current receipt pinned once, excluded from fresh scoring");
            check(LyricLocalVersions.Rank(selected,selected,[plain with{Lines=lines.ToArray()}],false).Length==0&&
                LyricLocalVersions.Rank(selected with{Deleted=true},selected,[],true).Length==0,
                "087 batch cannot elect current receipt, deleted current hidden");
        }
        finally{directory.Delete(true);}
    }
}
