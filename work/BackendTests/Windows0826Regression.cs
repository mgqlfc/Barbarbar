using System.Text.Json;
using LumiBar;

internal static class Windows0826Regression
{
    internal static void Run(Action<bool,string> check)
    {
        var track=new LyricLibraryEntry("voyage","The crossing","Wind","Ocean","Player",240,DateTimeOffset.UtcNow);
        var source=OnlineLyricCatalog.NeteaseName;
        var lines=Enumerable.Range(1,20).Select(i=>
        {
            var t=i*10;
            return new LyricLine(t,$"Every river flows {i}",
                [new(t,t+1,"Every "),new(t+1,t+2,"river "),new(t+2,t+3,"flows "),new(t+3,t+4,i.ToString())],
                t+4,$"河流 {i}",source);
        }).ToArray();
        var translated=new LyricCandidate(track.Title,track.Artist,track.Album,240,source,lines,"test1");
        var synced=translated with{Source="LRCLIB",CatalogId="test2",
            Lines=lines.Select(l=>l with{Words=null,VocalEnd=null,Translation=null,TranslationSource=null}).ToArray()};
        var split=translated with{Source=OnlineLyricCatalog.KugouName,Album="",CatalogId="test3",Duration=241.5,
            Lines=lines.SelectMany(l=>new[]{
                new LyricLine(l.Seconds+.6,"Every river", [new(l.Seconds+.6,l.Seconds+1,"Every "),new(l.Seconds+1,l.Seconds+2,"river")],l.Seconds+2),
                new LyricLine(l.Seconds+2,l.Text[12..],l.Words!.Skip(2).ToArray(),l.Seconds+4)}).ToArray()};
        var saved=track with{Lines=split.Lines,Adoption=LyricAdoption.Capture(track,split),
            Source=LyricSourceSearch.Status(split),AutomaticMatchRevision=2};
        var reviewed=LyricSourceSearch.Enrich(saved,[translated],false,true,false);
        check(reviewed.Adoption?.Key==LyricDecisions.Key(translated)&&reviewed.DisplayAsWordTimed&&
            reviewed.Lines!.Length==20&&reviewed.Lines.All(l=>l.TranslationSource==source)&&
            !LyricMatchScore.NeedsAutomaticReview(reviewed),"0826 verified 40-to-20 regrouping upgrades the previous automatic choice");
        var retry=LyricSourceSearch.Enrich(saved with{AutomaticMatchRevision=LyricMatchScore.AutomaticMatchRevision},[translated],false,true,false);
        check(retry.Adoption?.Key==reviewed.Adoption?.Key,"0826 a recovered provider can still replace an untranslated current revision");
        var protectedRows=LyricSourceSearch.Enrich(saved,[translated],false,true,true);
        check(protectedRows.Adoption==saved.Adoption&&protectedRows.Lines!.All(l=>l.Translation!=null)&&
            protectedRows.Lines!.Select(l=>l with{Translation=null,TranslationSource=null}).SequenceEqual(split.Lines)&&
            new CapsuleLyricTimeline(protectedRows.Lines!).Read(11,0,240) is {SharedTranslation:true,Secondary:"河流 1"},
            "0826 custom offset keeps every timestamp while a shared translation spans original rows");
        check(new[]{saved with{Locked=true},saved with{ManualSource=true},saved with{Instrumental=true},
            saved with{Deleted=true},saved with{Source="本地 TTML 歌词"}}
            .All(row=>ReferenceEquals(LyricSourceSearch.Enrich(row,[translated],false,true,false),row)),
            "0826 manual, locked, instrumental, deleted and local lyrics remain untouched");
        var excluded=saved.SetExcluded(LyricDecisions.Key(translated),true);
        check(!LyricSourceSearch.Enrich(excluded,[translated],false,true,false).HasTranslation&&
            LyricMatchScore.SelectBest(excluded,[translated],true)==null,
            "0826 excluded regrouped songs cannot donate translations or win selection");
        var splitTranslations=split with{Lines=split.Lines.Select((l,i)=>l with{Translation="译文"+i}).ToArray()};
        var joined=LyricTranslation.Fill(track,synced,[splitTranslations]);
        check(joined.Length==20&&joined[0].Translation=="译文0 译文1"&&joined[19].Translation=="译文38 译文39"&&
            joined[0].TranslationSource==split.Source&&joined[0].Words==null,"0826 multiple donor lines can safely translate one unsplit line");
        var missing=splitTranslations with{Lines=splitTranslations.Lines.Select((l,i)=>i==1?l with{Translation=null}:l).ToArray()};
        check(LyricTranslation.Fill(track,synced,[missing])[0].Translation==null,
            "0826 an incomplete multi-line translation never supplies half of a phrase");
        var duplicate=translated with{Lines=[lines[0],lines[0] with{Translation="冲突"},..lines.Skip(1)]};
        check(LyricTranslation.Fill(track,synced,[duplicate])[0].Translation==null,
            "0826 coincident duplicate donor timestamps cannot pick the wrong translation");
        var shifted=translated with{Lines=lines.Select(l=>l with{Seconds=l.Seconds+2}).ToArray()};
        check(ReferenceEquals(synced.Lines,LyricTranslation.Fill(track,synced,[shifted])),
            "0826 larger local tolerances require a proven track on the tight clock");
        var localized=translated with{Lines=lines.Select((l,i)=>i==4?l with{Seconds=l.Seconds+2}:l).ToArray()};
        check(LyricTranslation.Fill(track,synced,[localized])[4].Translation==lines[4].Translation,
            "0826 a locally early onset surrounded by verified anchors can receive its own translation");
        check(LyricMatchScore.Same("ｶﾞ","ガ")&&!LyricMatchScore.Same("は","ば")&&
            !LyricMatchScore.Same("ぱ","ば")&&LyricMatchScore.Same("Écoute","ecoute")&&
            LyricMatchScore.Same("カ\u3099","ガ")&&!LyricMatchScore.Same("か","が"),
            "0826 distinguish kana voicing while accepting half-width, canonical and Latin accent variants");
        check(!LyricMatchScore.Compare(track with{Album=""},translated with{Album="Live at the Harbour"}).Automatic&&
            !LyricMatchScore.SameVersion(track with{Album="Extended Mix"},translated with{Album=""})&&
            LyricMatchScore.SameVersion(track with{Title="The crossing (Live)",Album=""},translated with{Title="The crossing (Live)",Album="Live"}),
            "0826 a missing album cannot hide a conflicting live or remix label");
        check(new LyricSearchTerms(track.Title,track.Artist).IsOriginalQuery(track)&&
            !new LyricSearchTerms("Another title",track.Artist).IsOriginalQuery(track)&&
            !new LyricSearchTerms(null,null,"custom").IsOriginalQuery(track),
            "0826 prefilled search keeps verified aliases, deliberate custom fields do not trigger fallback");
        var excerpt=translated with{Lines=lines.Take(3).ToArray()};
        var single=translated with{Lines=lines.Select(l=>l with{Words=[new(l.Seconds,l.Seconds+4,l.Text)]}).ToArray()};
        var overlaps=translated with{Lines=lines.Select(l=>l with{Words=[new(l.Seconds,l.Seconds+4,"Every "),new(l.Seconds,l.Seconds+4,l.Text[6..])]}).ToArray()};
        var broken=translated with{Lines=lines.Select(l=>l with{Words=[new(l.Seconds,l.Seconds+1,"Every "),new(l.Seconds+1,l.Seconds+2,"river")]}).ToArray()};
        check(LyricMatchScore.Rate(track,excerpt).Points<LyricMatchScore.Rate(track,synced).Points&&
            LyricMatchScore.PickAutomatic(track,[excerpt,synced],true)==synced,
            "0826 a few timed opening lines cannot defeat a complete synchronized song");
        check(new[]{single,overlaps,broken}.All(item=>LyricMatchScore.Rate(track,item).Words==0&&!LyricMatchScore.HasWordCoverage(item.Lines))&&
            LyricMatchScore.UsableWordTiming(new(10,"Hello!",[new(10,11,"Hello!")]))&&
            !LyricMatchScore.UsableWordTiming(new(10,"夜色多美",[new(10,11,"夜色多美")])),
            "0826 genuine single words count but single sentence tokens, simultaneous and partial text do not");
        check(!LyricMatchScore.Compare(track,translated with{Lines=lines.Reverse().ToArray()}).Automatic,
            "0826 reversed timeline rejected for automatic selection");
        var grade=LyricMatchScore.Rate(track,translated,allowWordTiming:false);
        check(grade.Points==100&&grade.Words==0&&LyricMatchScore.Rate(track,translated).Points==100&&
            LyricMatchScore.DisplayRating(track,track,translated,false)==grade,
            "0826 disabling word enrichment retains a normalized 100 point scale in the picker");
        check(LyricMatchScore.SelectBest(reviewed,[synced],true)==null&&
            LyricMatchScore.SelectBest(saved,[translated],true)==translated,
            "0826 recommendation respects a higher current score and the identical upgrade gate");
        var stale=synced with{Source=source,CatalogId=translated.CatalogId};
        var online=translated with{OriginalLines=translated.Lines};
        check(LyricLocalVersions.Rank(track,track,[stale,online],false).Single()==online&&
            LyricLocalVersions.Rank(track with{Source=source,Adoption=LyricAdoption.Capture(track,stale),Lines=stale.Lines},
                track,[online],true).Length==2,
            "0826 an old ID cannot hide the same recording's improved online data");
        var prior=translated with{Album="",CatalogId="old"};
        var completeCache=track with{Source=LyricSourceSearch.Status(prior),Lines=lines,
            AutomaticMatchRevision=2,Adoption=LyricAdoption.Capture(track,prior)};
        foreach(var gap in new[]{0,9,18})
        {
            var shortened=translated with{Lines=lines.Where((_,i)=>i<gap||i>=gap+2).ToArray()};
            var kept=LyricSourceSearch.Enrich(completeCache,[shortened],false,true,false);
            check(kept.Adoption==completeCache.Adoption&&kept.Lines!.SequenceEqual(lines),
                $"0826 a better album match cannot erase a complete passage at {gap}");
        }
        var stub=split with{Lines=split.Lines.Select((l,i)=>i==0?l with{Words=[new(10.6,11,"Every ")]}:l).ToArray()};
        var noLoss=LyricTranslation.Fill(track,stub,[translated]);
        check(noLoss[0].Text==stub.Lines[0].Text&&noLoss[1].Text==stub.Lines[1].Text&&
            noLoss[0].Translation==lines[0].Translation&&noLoss[1].Translation==lines[0].Translation,
            "0826 incomplete word tokens cannot truncate text while joining translations");
        var fake=synced with{Lines=synced.Lines.Select(l=>l with{Translation=l.Text}).ToArray()};
        check(fake.Lines.All(LyricMatchScore.NeedsTranslation)&&LyricTranslation.Fill(track,fake,[translated])
            .All(l=>l.Translation!=l.Text&&l.TranslationSource==source),
            "0826 duplicate originals do not block real translations");
        check(LyricMatchScore.BestVersions(track,[stale,online]).Single()==online&&
            LyricMatchScore.BestVersions(track,[online,stale]).Single()==online&&
            LyricMatchScore.BestVersions(track,[synced with{CatalogId=null},synced with{CatalogId=null,Lines=[new(1,"Other")]}]).Length==2,
            "0826 retry order never hides a better copy or merges unrelated null catalog IDs");
        var report=new LyricSourceBatch([],LyricSource.All,LyricSource.Lrclib|LyricSource.Exact|LyricSource.Netease);
        check(report.FailedNames.SequenceEqual([source,"LRCLIB"]),"0826 source status names failures and groups repeated endpoints");
        var err=false;
        try{OnlineLyricCatalog.ParseNeteaseLyrics(JsonDocument.Parse("""{"code":405}""").RootElement);}
        catch(HttpRequestException){err=true;}
        check(err,"0826 a service error inside HTTP 200 is not a successful empty recording");
        var payload=JsonSerializer.SerializeToElement(new{
            lrc=new{lyric=string.Join("\n",Enumerable.Range(1,20).Select(i=>$"[00:{i*2:00}]Open sea {i}"))},
            yrc=new{lyric="[2000,1400](2000,500,0)Open (2500,400,0)sea (2900,300,0)1\n[4000,1400](4000,500,0)Open (4500,400,0)sea (4900,300,0)2"},
            tlyric=new{lyric="[00:02]海面一\n[00:40]海面二十"},ytlrc=new{lyric="[00:04]海面二"}});
        var parsed=OnlineLyricCatalog.ParseNeteaseLyrics(payload);
        check(parsed.Length==20&&parsed[0].Words?.Count==3&&parsed[0].Translation=="海面一"&&
            parsed[1].Translation=="海面二"&&parsed[^1].Translation=="海面二十"&&!LyricMatchScore.HasWordCoverage(parsed),
            "0826 partial YRC retains a complete LRC with safe native clocks and both translation streams");
        var clock=new CapsuleLyricTimeline(TimedLyrics.ParseTtml("""
            <tt><body><p begin="1s" end="5s">Beyond the sea, we find the morning</p><p begin="13s" end="15s">The sky</p></body></tt>
            """));
        var mixed=new CapsuleLyricTimeline([new(1,"Beyond the sea, we find the morning",ParagraphEnd:5),new(13,"The sky")]);
        check(mixed.Read(4.99,0,18) is {LineSeconds:4,LineProgress:>.99}&&mixed.Read(8,0,18) is {Countdown:null,LineProgress:1},
            "0826 a known paragraph end still finishes on time even without a verified next paragraph end");
        check(clock.Read(4.99,0,18) is {LineSeconds:4,LineProgress:>.99}&&clock.Read(3,0,18) is {LineProgress:.5}&&
            clock.Read(8,0,18) is {Countdown:>0,LineProgress:0},
            "0826 a paragraph end finishes the line before an interlude and preserves backward seeking");
        var lead=new CapsuleLyricTimeline([new(1,"Intro"),new(4,"Every river, flows home",
            [new(4,4.8,"Every river,"),new(5.2,6," flows home")],6)]);
        var preview=lead.Read(2,0,7);
        var sung=lead.Read(5.3,0,7);
        check(preview is {NextPauses:[13]}&&sung is {Pauses:[13],Sweep:{Start:13},ClauseProgress:>.59 and <.61}&&
            ReferenceEquals(preview.Value.NextWordClock,sung.Value.WordClock),
            "0826 leading whitespace, clause time, highlight and next-line preview use the same syllable");
        const string japanese="あの日の風を感じた 遠くの空を見上げる";
        check(CapsuleLyricPages.ForDisplay(japanese,11,9,false,s=>s.Length).Length==2&&
            CapsuleLyricPages.ForDisplay("「"+japanese+"」",11,9,false,s=>s.Length).Length==1,
            "0826 balanced Japanese phrases can turn without translation anchors but preserve quotes");
        const string accented="Café lights fall on silent streets";
        check(CapsuleLyricPages.ForDisplay(accented,accented.Length-6,8,false,s=>s.Length).Length==1&&
            CapsuleLyricPages.ForDisplay(accented,accented.Length-7,8,false,s=>s.Length).Length==2,
            "0826 accented Latin lyrics respect six trailing letters");
        const string held="Bright morning, over the sea";
        var notes=new CapsuleWordClock([new(0,6,0,1),new(7,15,1,4.90),new(16,held.Length,4.90,5)],0,5);
        var plan=CapsuleLyricPages.ForDisplay(held,16,5,false,s=>s.Length,clock:notes);
        check(plan.All(page=>page.Start!=16)&&CapsuleLyricPages.Readable(plan,held.Length,5,notes),
            "0826 a held note cannot leave an unreadable 100 ms last page");
        const string cn="落日悄悄越过寂静山岗照亮村子";
        var quiet=CapsuleLyricPages.ForDisplay(cn,13,3,false,s=>s.Length,tokenize:_=>new HashSet<int>{0,2,4,6,8,10,12},canScroll:false);
        check(quiet.Length==2&&quiet[^1].Text=="照亮村子"&&string.Concat(quiet.Select(p=>p.Text))==cn,
            "0826 static fallback keeps a readable Chinese tail on the final page");
        var still=CapsuleLyricPages.ForDisplay(accented,accented.Length-4,8,false,s=>s.Length,canScroll:false);
        check(still.Length==2&&still.All(p=>p.Text.Length<=accented.Length-4)&&string.Join(" ",still.Select(p=>p.Text))==accented,
            "0826 reduced motion replaces a clipped overhang with complete static pages");
    }
}
