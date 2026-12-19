using System.Text;
using System.Text.Json;
using LumiBar;

internal static class LyricMatchingHandoffTests
{
    internal static void Run(Action<bool,string> check)
    {
        var track=new LyricLibraryEntry("fixture","Clair de lune","Artiste","Studio", "demo",120,DateTimeOffset.UtcNow);
        var lines=new[]
        {
            new LyricLine(0,"作词：Artiste"),
            new LyricLine(10,"Écoute le vent",[new(10,10.25,"Écoute "),new(10.25,10.5,"le "),new(10.5,11,"vent")],11,ParagraphEnd:12),
            new LyricLine(24,"Nous longeons la rive",[new(24,24.25,"Nous "),new(24.25,24.5,"longeons "),new(24.5,24.75,"la "),new(24.75,25,"rive")],25,"已有翻译","AMLL",26),
            new LyricLine(39,"Fais venir le jour",[new(39,39.25,"Fais "),new(39.25,39.5,"venir "),new(39.5,39.75,"le "),new(39.75,40,"jour")],40,ParagraphEnd:42),
            new LyricLine(55,"N'oublie pas ce moment",[new(55,55.25,"N'oublie "),new(55.25,55.5,"pas "),new(55.5,55.75,"ce "),new(55.75,56,"moment")],56,ParagraphEnd:58)
        };
        var primary=new LyricCandidate(track.Title,track.Artist,track.Album,null,"AMLL",lines,"1");
        var donor=new LyricCandidate(track.Title,track.Artist,"Other album",120.7,OnlineLyricCatalog.NeteaseName,
        [
            new(10.2,"Ecoute le vent",Translation:"听风"),new(24.3,"Nous longeons la rive",Translation:"不要替换"),
            new(38.7,"Fais venir le jour",Translation:"天将亮"),new(55.4,"N’oublie pas ce moment",Translation:"记住此刻")
        ],"2");
        var merged=LyricTranslation.Fill(track,primary,[donor]);
        check(merged.Length==5&&merged[0].Translation==null&&merged[1].Translation=="听风"&&merged[1].Words==lines[1].Words&&
            merged[1].ParagraphEnd==12&&merged[1].TranslationSource==OnlineLyricCatalog.NeteaseName&&
            merged[2].Translation=="已有翻译"&&merged[2].TranslationSource=="AMLL"&&merged[4].Translation=="记住此刻",
            "Cross-source translation requires aligned vocals, preserves word timing, and never overwrites a provider's translation");
        var firstDonor=donor with{Lines=donor.Lines.Select((line,i)=>i==0?line:line with{Translation=null}).ToArray()};
        var lastDonor=donor with{Source=OnlineLyricCatalog.QqName,
            Lines=donor.Lines.Select((line,i)=>i==3?line:line with{Translation=null}).ToArray()};
        var complementary=LyricTranslation.Fill(track,primary,[firstDonor,lastDonor]);
        check(complementary[1].TranslationSource==OnlineLyricCatalog.NeteaseName&&
            complementary[2].Translation=="已有翻译"&&complementary[3].Translation==null&&
            complementary[4].TranslationSource==OnlineLyricCatalog.QqName,
            "Independently aligned sources can fill complementary translations without inventing or replacing lines");
        check(ReferenceEquals(LyricTranslation.Fill(track,primary,[donor with{Artist="Different Artist"}]),lines)&&
            ReferenceEquals(LyricTranslation.Fill(track,primary,[donor with{Duration=130}]),lines)&&
            ReferenceEquals(LyricTranslation.Fill(track,primary,[donor with{Album="Live album"}]),lines),
            "Recording identity prevents translation borrowing from other artists, durations, and live editions");
        var shifted=donor with{Lines=donor.Lines.Select(line=>line with{Seconds=line.Seconds+4}).ToArray()};
        var onePhrase=donor with{Lines=donor.Lines.Take(1).ToArray()};
        check(ReferenceEquals(LyricTranslation.Fill(track,primary,[shifted,onePhrase]),lines),
            "Translation proof rejects shifted timelines and single-line coincidences");
        var repeated=primary with{Lines=lines.Skip(1).Select(line=>line with{Text="Same chorus"}).ToArray()};
        var repeatDonor=donor with{Lines=donor.Lines.Select(line=>line with{Text="Same chorus"}).ToArray()};
        check(ReferenceEquals(LyricTranslation.Fill(track,repeated,[repeatDonor]),repeated.Lines),
            "Repeated chorus cannot establish independent translation evidence");
        var fragmented=primary with{Lines=
        [
            new(10,"Écoute",[new(10,10.4,"Écoute")],10.4,ParagraphEnd:10.5),
            new(10.6,"le vent",[new(10.6,10.8,"le "),new(10.8,11,"vent")],11,ParagraphEnd:12),
            lines[2],lines[3],lines[4]
        ]};
        var joined=LyricTranslation.Fill(track,fragmented,[donor]);
        check(joined.Length==4&&joined[0].Text=="Écoute le vent"&&joined[0].Words?.Count==4&&
            joined[0].VocalEnd==11&&joined[0].ParagraphEnd==12&&joined[0].Translation=="听风",
            "A translated clause can join adjacent timed fragments without destroying word times or paragraph end");
        var preserved=LyricTranslation.Fill(track,fragmented,[donor],preserveLineBoundaries:true);
        check(preserved.Length==fragmented.Lines.Length&&preserved[0].Translation=="听风"&&
            preserved[1].Translation=="听风"&&preserved[3].Translation=="天将亮"&&
            preserved.Select((line,i)=>line with{Translation=fragmented.Lines[i].Translation,
                TranslationSource=fragmented.Lines[i].TranslationSource}).SequenceEqual(fragmented.Lines),
            "A shared translation does not change split lines, timing, existing translation or word tokens");
        var once=LyricTranslation.Fill(track,fragmented,[firstDonor],preserveLineBoundaries:true);
        check(once[0].Translation=="听风"&&once[1].Translation=="听风"&&
            ReferenceEquals(LyricTranslation.Fill(track,fragmented with{Lines=once},[firstDonor],preserveLineBoundaries:true),once),
            "Refilling a shared translation does not trigger an unchanged cache write");
        var automatic=track with{Lines=lines,Source="逐字歌词 · AMLL"};
        check(LyricTranslation.Eligible(automatic)&&LyricTranslation.Eligible(automatic with{Source="LRCLIB 歌词 · 缓存"})&&
            !LyricTranslation.Eligible(automatic with{Locked=true})&&!LyricTranslation.Eligible(automatic with{ManualSource=true})&&
            !LyricTranslation.Eligible(automatic with{Source="手动编辑"})&&!LyricTranslation.Eligible(automatic with{Instrumental=true}),
            "Automatic enrichment excludes local edits, locked sources, manual selection and instrumentals");
        var plain=new LyricCandidate(track.Title,track.Artist,track.Album,120,"LRCLIB",[new(double.PositiveInfinity,"plain")]);
        check(LyricMatchScore.Compare(track,plain).Percent==100&&
            LyricMatchScore.RankValue(track,primary)>LyricMatchScore.RankValue(track,plain)&&
            LyricMatchScore.Compare(track,donor with{Artist="艺名",ArtistAliases=[track.Artist]}).Reason.Contains("别称"),
            "Ranking can prefer a verified timed candidate while keeping metadata scores and verified catalog aliases visible");
        check(new LyricSearchTerms("  New Title  ",null).Reference(track) is {Title:"New Title",Artist:"Artiste"}&&
            new LyricSearchTerms(null,"New Singer").Combined(track)=="Clair de lune New Singer",
            "Manual search can revise the title and artist independently");
        var credited=donor with{Artist="Artiste Alias",ArtistAliases=[track.Artist]};
        check(LyricMatchScore.VerifiedSearchArtist(track,[credited])=="Artiste Alias"&&
            LyricMatchScore.VerifiedSearchArtist(track,[credited,credited with{Artist="Another Credit"}])==null&&
            LyricMatchScore.VerifiedSearchArtist(track,[credited with{Duration=130}])==null&&
            LyricMatchScore.VerifiedSearchArtist(track,[credited with{ArtistAliases=[]}])==null,
            "Alias searches require a unique, catalog-confirmed credit for the same recording");
        var extra=credited with{ArtistAliases=[]};
        var verifiedAlias=LyricMatchScore.VerifyAliasResult(track,"Artiste Alias",extra);
        check(verifiedAlias!=null&&LyricMatchScore.Compare(track,verifiedAlias).Automatic&&
            LyricMatchScore.VerifyAliasResult(track,"Artiste Alias",extra with{Title=extra.Title+" Live"})==null&&
            LyricMatchScore.VerifyAliasResult(track,"Artiste Alias",extra with{Duration=null})==null&&
            LyricMatchScore.VerifyAliasResult(track,"Artiste Alias",extra with{Artist="Different"})==null,
            "Alias results retain original identity and reject different versions, unknown duration and unrelated artists");
        var parsedClock=BrowserPlaybackClock.ReadLabel("1:08 of 3:55",DateTimeOffset.UtcNow);
        check(parsedClock is {Position:68,Duration:235}&&
            BrowserPlaybackClock.ReadLabel("35%",DateTimeOffset.UtcNow)==null&&
            BrowserPlaybackClock.ReadLabel("2:00 / 0:45",DateTimeOffset.UtcNow)==null&&
            BrowserPlaybackClock.ReadLabel("1:80 / 3:05",DateTimeOffset.UtcNow)==null,
            "The read-only browser clock accepts explicit playback times and rejects percentages or impossible values");
        var duplicateStamps=LyricDocument.EnsureLineIds([new(10,"First"),new(10,"Second"),new(20,"Repeat"),new(20,"Repeat")]);
        var revised=new List<LyricLine>{new(8,"Added"),new(10,"Second"),new(20,"Repeat"),new(20,"Repeat")};
        LyricDocument.RecoverUnambiguousLineIds(revised,duplicateStamps);
        check(revised[1].LineId==duplicateStamps[1].LineId&&revised[2].LineId==null&&
            duplicateStamps.Select(line=>line.LineId).Distinct().Count()==4&&
            LyricDocument.EnsureLineIds(duplicateStamps).SequenceEqual(duplicateStamps),
            "Lyric editing retains the exact repeated-timestamp row and never assigns ambiguous duplicate IDs");
        using var json=JsonDocument.Parse("""
            {"lrc":{"lyric":"[00:10]First line\n[00:30]Second line"},
             "tlyric":{"lyric":"[00:10]第一句\n[00:30]第二句"},
             "yrc":{"lyric":"[10000,2000](10000,800,0)First (11000,900,0)line\n[30000,2000](30000,800,0)Second (31000,900,0)line"}}
            """);
        var netease=OnlineLyricCatalog.ParseNeteaseLyrics(json.RootElement);
        check(netease.Length==2&&netease[0].Text=="First line"&&netease[0].Words?.Count==2&&
            netease[0].Translation=="第一句"&&netease[0].TranslationSource==OnlineLyricCatalog.NeteaseName&&netease[0].ParagraphEnd==12,
            "NetEase keeps native YRC word timing and a timestamp-aligned translation");
        using var sparseNetease=JsonDocument.Parse("""
            {"lrc":{"lyric":"[03:20.71]We want to believe.\n[03:24.16]Oh concentrate and watch us move the sea.\n[03:32.10]Entropically trending,\n[03:35.73]Broken lyric"},
             "tlyric":{"lyric":"[03:20.71]我们相信\n[03:24.16]我们会让大海颤抖"},
             "ytlrc":{"lyric":"[03:24.810]另一份网易云译文\n[03:32.100]在熵增的趋势中前行"},
             "yrc":{"lyric":"[200700,4110](200700,300,0)We (201000,300,0)want to believe.\n[204810,7290](204810,500,0)Oh (205310,3000,0)concentrate and watch us move the sea(212100,0,0).\n[212100,3630](212100,500,0)Entropically (212600,900,0)trending,\n[215730,2000](215730,500,0)Broken (216230,0,0)lyric"}}
            """);
        var restored=OnlineLyricCatalog.ParseNeteaseLyrics(sparseNetease.RootElement);
        check(restored is [_,{Seconds:204.81,Text:"Oh concentrate and watch us move the sea.",Translation:"我们会让大海颤抖"},_,_]&&
            restored[1].Words is {Count:3} tokens&&double.IsNaN(tokens[^1].Start)&&tokens[^1].Text=="."&&
            restored[1].VocalEnd==208.31&&restored[3].Words==null,
            "Zero-duration punctuation retains native word timing on the exact missing NetEase line while malformed vocal tokens stay untimed");
        check(restored[0].Translation=="我们相信"&&restored[2].Translation=="在熵增的趋势中前行"&&
            restored[1].TranslationSource==OnlineLyricCatalog.NeteaseName&&restored[2].TranslationSource==OnlineLyricCatalog.NeteaseName,
            "NetEase maps LRC translations to shifted original YRC rows by unique text and fills remaining gaps from LRC-form ytlrc");
        var cachedWithGap=primary with{Source=OnlineLyricCatalog.NeteaseName,CatalogId=null,
            Lines=lines.Select((line,index)=>index==3?line with{Words=null,VocalEnd=null}:line).ToArray()};
        var freshRecording=donor with{Lines=[
            donor.Lines[0],donor.Lines[1],new(38.7,lines[3].Text,lines[3].Words!.Select(w=>w with{Start=w.Start-.3,End=w.End-.3}).ToArray(),39.7,"天将亮"),
            donor.Lines[3]]};
        var patchedLines=LyricTranslation.Fill(track,cachedWithGap,[freshRecording],preserveLineBoundaries:true);
        var patchedWords=LyricTranslation.FillWordTiming(track,cachedWithGap with{Lines=patchedLines},[freshRecording]);
        check(LyricMatchScore.HasWordCoverage(cachedWithGap.Lines)&&
            LyricTranslation.HasWordTimingGaps(track with{Lines=cachedWithGap.Lines})&&
            patchedWords[3] is {Seconds:39,Translation:"天将亮",VocalEnd:40,Words.Count:4,ParagraphEnd:42}&&
            patchedWords[3].Words![0].Start==39&&patchedWords[3].Words![^1].End==40&&patchedWords[2]==lines[2],
            "A mostly timed auto cache accepts safe same-provider word and translation gap repairs while preserving other rows and line boundaries");
        var elsewhere=cachedWithGap with{CatalogId="different"};
        check(ReferenceEquals(LyricTranslation.Fill(track,elsewhere,[freshRecording]),cachedWithGap.Lines)&&
            ReferenceEquals(LyricTranslation.FillWordTiming(track,elsewhere,[freshRecording]),cachedWithGap.Lines)&&
            ReferenceEquals(LyricTranslation.FillWordTiming(track,cachedWithGap,[freshRecording with{Duration=130}]),cachedWithGap.Lines),
            "Gap repair rejects another same-provider catalog recording or different recording duration");
        using var kuwoJson=JsonDocument.Parse("""
            {"lrclist":[{"time":"1","lineLyric":"歌词翻译由某人提供"},{"time":"1","lineLyric":"First"},
             {"time":"3","lineLyric":"第一句"},{"time":"3","lineLyric":"Second"},
             {"time":"5","lineLyric":"第二句"},{"time":"5","lineLyric":"Third"},
             {"time":"7","lineLyric":"第三句"}]}
            """);
        var kuwo=OnlineLyricCatalog.ParseKuwoLyrics(kuwoJson.RootElement);
        check(kuwo is [{Text:"First",Translation:"第一句"},{Text:"Second",Translation:"第二句"},{Text:"Third",Translation:"第三句"}],
            "Kuwo shifted translations need their leading credit and a translation-only tail");
        var xml=new StringBuilder("<tt xmlns:ttm='urn:meta'><body><div>");
        for(var i=0;i<2000;i++)xml.Append("<p ttm:role='translation' begin='0s'>注解</p>");
        xml.Append("<p begin='8s'>Keep this actual lyric.</p></div></body></tt>");
        check(TimedLyrics.ParseTtml(xml.ToString()) is [{Seconds:8,Text:"Keep this actual lyric."}],
            "TTML annotation paragraphs do not consume the 2000 usable-line allowance");
        var deluxeCandidate=donor with{Album="Studio (Deluxe Edition)"};
        var amllAuto=primary with{Album="Other Studio Name",Duration=null};
        var liveRejected=donor with{Album="Live"};
        check(LyricMatchScore.Compare(track,deluxeCandidate).Automatic&&
            LyricMatchScore.Compare(track,amllAuto).Automatic&&
            !LyricMatchScore.Compare(track,liveRejected).Automatic,
            "Auto-match accepts benign album variations and AMLL null-duration synced candidates while rejecting Live versions");
        var collabTrack=track with{Artist="Taylor Swift, Bon Iver"};
        var collabCandidate=donor with{Artist="Taylor Swift / Bon Iver"};
        check(LyricMatchScore.SameArtist(collabTrack.Artist,collabCandidate.Artist)&&
            LyricMatchScore.Compare(collabTrack,collabCandidate).Automatic,
            "Multi-artist separator variations match automatically");
        var bare=new LyricCandidate(track.Title,track.Artist,track.Album,120,"LRCLIB",
            [new(10,"Écoute le vent"),new(24,"Nous longeons la rive"),new(39,"Fais venir le jour")]);
        var translatedSame=bare with{Source=OnlineLyricCatalog.QqName,Lines=
            [new(10,"Écoute le vent",Translation:"听风"),new(24,"Nous longeons la rive",Translation:"沿着河岸"),new(39,"Fais venir le jour",Translation:"天将亮")]};
        check(LyricMatchScore.RankValue(track,translatedSame)>LyricMatchScore.RankValue(track,bare),
            "Translated candidates outrank untranslated candidates with identical recording metadata");
        var richButLoose=translatedSame with{Duration=122.8};
        var preciseWords=primary with{Duration=120,Lines=lines.Select(line=>line with{Translation=null}).ToArray()};
        var staffRoll=preciseWords with{Lines=[..preciseWords.Lines,
            new(121,"制作行政 : Staff"),new(122,"第二小提琴：演奏者"),new(123,"吉他 : Player"),
            new(124,"錄音師助理 : Staff"),new(125,"混音室：Studio"),new(126,"OP: Publishing"),new(127,"ISRC US-A75-05-00203")]};
        var lateVocal=staffRoll with{Lines=[..staffRoll.Lines,new(129,"小提琴响起时我独自歌唱")]};
        check(LyricMatchScore.Compare(track,staffRoll).Automatic&&!LyricMatchScore.Compare(track,lateVocal).Automatic&&
            LyricMatchScore.PickAutomatic(track,[bare,staffRoll],true)==staffRoll,
            "Production fields beyond the recording are not vocals, but genuine late lyrics still fail");
        var outside=bare with{Lines=bare.Lines.Select(l=>l with{Words=[new(129,130,l.Text)],VocalEnd=130}).ToArray()};
        var headers=bare with{Lines=[new(0,"Artist: Artiste"),new(10,"Album: Studio"),new(25,"歌手: Artiste")]};
        check(!LyricMatchScore.Compare(track,outside).Automatic&&LyricMatchScore.Rate(track,outside).Points<80&&
            !LyricMatchScore.Compare(track,headers).Automatic&&LyricMatchScore.PickAutomatic(track,[headers,outside,bare],true)==bare,
            "Credits alone and out-of-track word clocks cannot beat valid vocal timestamps");
        var pristine=LyricMatchScore.Rate(track,staffRoll);
        var complete=preciseWords with{Lines=preciseWords.Lines.Select((l,i)=>l with{Translation="译文"+i}).ToArray()};
        check(pristine.Points==99&&LyricMatchScore.Rate(track,bare).Points==80&&
            LyricMatchScore.Rate(track,plain).Points==60&&LyricMatchScore.Rate(track,complete).Points==100&&
            LyricMatchScore.Rate(track,translatedSame).Points==81&&LyricMatchScore.Rate(track,lateVocal).Points<80,
            "Scores share a 100 point scale with 60 recording, 20 line, 19 word, 1 translation");
        var fraction=bare with{Source="Partial",Lines=[bare.Lines[0] with{Translation="译文"},..bare.Lines.Skip(1)]};
        check(LyricMatchScore.Rate(track,fraction).Points==80&&LyricMatchScore.RankValue(track,fraction)>LyricMatchScore.RankValue(track,bare)&&
            LyricLocalVersions.Rank(track,track,[bare,fraction],false)[0]==fraction,
            "Equal integer grades retain fractional coverage in the actual ordering");
        var sameText=bare with{Lines=bare.Lines.Select(l=>l with{Translation=l.Text}).ToArray()};
        check(LyricMatchScore.RankValue(track,sameText)==LyricMatchScore.RankValue(track,bare),
            "A duplicate original is not a translation bonus");
        var adopted=track with{Source="LRCLIB",Lines=bare.Lines,Adoption=LyricAdoption.Capture(track,bare)};
        var pinned=LyricLocalVersions.Rank(adopted,adopted,[staffRoll],true);
        check(pinned.Length==2&&LyricMatchScore.DisplayRating(adopted,adopted,pinned[0])?.Points==80&&
            LyricMatchScore.DisplayRating(adopted,adopted,pinned[1])?.Points==99&&adopted.Adoption!.Percent==100,
            "Current recording receipt stays intact while its visible grade includes lyric quality");
        var wronglyCreditedWords=preciseWords with{Artist="Other artist"};
        check(LyricMatchScore.RankValue(track,bare)>LyricMatchScore.RankValue(track,richButLoose)&&
            LyricMatchScore.RankValue(track,preciseWords)>LyricMatchScore.RankValue(track,translatedSame)&&
            LyricMatchScore.RankValue(track,bare)>LyricMatchScore.RankValue(track,wronglyCreditedWords),
            "Trust outranks translation richness, and only verified word timing ranks above verified line timing");
        check(!LyricMatchScore.SameArtist("Artist A / Artist B","Artist C / Artist B")&&
            !LyricMatchScore.SameArtist("Simon & Garfunkel","Simon")&&
            !LyricMatchScore.SameArtist("AC/DC","AC")&&
            !LyricMatchScore.Compare(track with{Artist="Artist A / Artist B"},donor with{Artist="Other",ArtistAliases=["Artist C / Artist B"]}).Automatic,
            "Artist matching prevents shared featured-artist collisions and duo splitting across primary names and aliases");
        var stubAmll=primary with{Duration=null,Lines=[new(10,"One line only")]};
        var liveBracket=donor with{Album="2024 巡演（Live）"};
        var liveTitle=donor with{Title="Clair de lune (Live 2024)"};
        check(!LyricMatchScore.Compare(track,stubAmll).Automatic&&
            !LyricMatchScore.Compare(track,liveBracket).Automatic&&
            !LyricMatchScore.Compare(track,liveTitle).Automatic,
            "Auto-match rejects 1-line null-duration stubs and bracketed Live variants");
        check(LyricMatchScore.RankValue(track,primary,allowWordTiming:true)>LyricMatchScore.RankValue(track,primary,allowWordTiming:false),
            "RankValue respects the AutoWordLyrics preference when weighting word-timed candidates");

        var legacy=track with{Source="同步歌词 · LRCLIB",Lines=translatedSame.Lines};
        var current=legacy with{AutomaticMatchRevision=LyricMatchScore.AutomaticMatchRevision};
        check(LyricMatchScore.NeedsAutomaticReview(legacy)&&!LyricMatchScore.NeedsAutomaticReview(current)&&
            !LyricMatchScore.NeedsAutomaticReview(legacy with{Locked=true})&&
            !LyricMatchScore.NeedsAutomaticReview(legacy with{ManualSource=true,Locked=false})&&
            !LyricMatchScore.NeedsAutomaticReview(legacy with{Source="手动编辑"})&&
            !LyricMatchScore.NeedsAutomaticReview(legacy with{Instrumental=true})&&
            !LyricMatchScore.NeedsAutomaticReview(legacy with{Deleted=true}),
            "Existing translated auto lyrics are eligible for one revision review; protected records are not");
        var incomplete=translatedSame with{Lines=[translatedSame.Lines[0]]};
        var unknownProvider=translatedSame with{Duration=null};
        var wrongDuet=translatedSame with{Artist=track.Artist+" / Other singer"};
        check(LyricMatchScore.PickAutomatic(track,[incomplete,unknownProvider,wrongDuet,bare,translatedSame],true)==translatedSame&&
            !LyricMatchScore.Compare(track,incomplete).Automatic&&!LyricMatchScore.Compare(track,unknownProvider).Automatic&&
            !LyricMatchScore.Compare(track,wrongDuet).Automatic,
            "Fresh tracks auto-select the verified translated winner after rejecting incomplete timestamps and unmatched duets");
        check(LyricMatchScore.PickAutomatic(legacy,[bare,translatedSame],true,legacy.Lines)==null,
            "An equal or lower quality automatic candidate leaves the existing version in place");
        var cached=track with{Source="同步歌词 · AMLL",AutomaticMatchRevision=1,
            Lines=lines.Select((line,i)=>line with{Words=null,VocalEnd=null,Translation=i==1?"听风":null,
                TranslationSource=i==1?OnlineLyricCatalog.NeteaseName:null}).ToArray()};
        var countMatches=primary with{Lines=lines.Select((line,i)=>line with{Translation=i==3?"天将亮":null,
            TranslationSource=null}).ToArray()};
        var verified=LyricMatchScore.PickCachedUpgrade(cached,[donor,countMatches],true,review:true);
        check(LyricMatchScore.NeedsAutomaticReview(cached)&&verified?.Source=="AMLL"&&
            verified.Lines[1].Translation==null&&verified.Lines[3].Translation=="天将亮"&&verified.Lines[1].Words==lines[1].Words,
            "The revision-1 cache upgrades when word timing improves the score even if translation coverage changes");
        var differentWording=countMatches with{Lines=countMatches.Lines.Select((line,i)=>i==1?
            line with{Translation="新来源的不同译文",TranslationSource=OnlineLyricCatalog.QqName}:line).ToArray()};
        var newWording=LyricMatchScore.PickCachedUpgrade(cached,[differentWording],true,review:true);
        check(newWording?.Lines[1].Translation=="新来源的不同译文"&&
            newWording.Lines[1].TranslationSource==OnlineLyricCatalog.QqName&&
            newWording.Lines[1].Words==lines[1].Words&&newWording.Lines[3].Translation=="天将亮",
            "A higher ranked word version keeps the new translation wording and provenance");
        var shiftedSynced=translatedSame with{Lines=translatedSame.Lines.Select(line=>line with{Seconds=line.Seconds+8}).ToArray()};
        var unannotated=legacy with{Lines=bare.Lines};
        check(LyricMatchScore.RankValue(unannotated,shiftedSynced)>LyricMatchScore.RankValue(unannotated,bare)&&
            LyricMatchScore.PickCachedUpgrade(unannotated,[shiftedSynced],true,review:true)==null,
            "Better metadata and translations cannot replace an already synchronized cache with a shifted timeline");
        var partialWords=countMatches with{Lines=countMatches.Lines.Select((line,i)=>i==1?line with{Words=[new(75,76,line.Text)]}:
            line with{Words=null,VocalEnd=null}).ToArray()};
        check(LyricMatchScore.PickCachedUpgrade(cached,[partialWords],true,review:true)==null,
            "An unverified partial word timeline cannot sneak through the line-only fallback");
        var plainCache=track with{Source="文本歌词 · LRCLIB",Lines=lines.Select(line=>line with{Seconds=double.PositiveInfinity,
            Words=null,VocalEnd=null,Translation=null}).ToArray()};
        check(LyricMatchScore.PickCachedUpgrade(plainCache,[donor,primary],true,review:false)==primary,
            "An automatic plain-text cache can upgrade to verified word timing");
        var splitUpgrade=LyricMatchScore.PickCachedUpgrade(legacy with{Lines=donor.Lines},
            [fragmented with{Lines=joined}],true,review:true);
        check(splitUpgrade is {Lines.Length:4}&&splitUpgrade.Lines[0].Translation=="听风"&&
            splitUpgrade.Lines[0].Words?.Count==4&&
            LyricTranslation.HasTranslationCoverage(legacy,donor.Lines,splitUpgrade),
            "Optional translation enrichment across verified fragments keeps a qualified word upgrade eligible");
        var interleaved=fragmented with{Lines=fragmented.Lines.Select((line,i)=>i==0?
            line with{Words=[new(10,10.4,"Écou"),new(10.9,11.2,"te")]}:line).ToArray()};
        var interleavedResult=LyricTranslation.Fill(legacy,interleaved,[donor]);
        check(interleavedResult.Length==interleaved.Lines.Length&&interleavedResult[0].Translation==null,
            "Translation carryover refuses to join fragments that would put word timestamps out of order");
        var oldJson=JsonSerializer.Serialize(legacy);
        var oldNode=System.Text.Json.Nodes.JsonNode.Parse(oldJson)!.AsObject();
        oldNode.Remove(nameof(LyricLibraryEntry.AutomaticMatchRevision));
        var reloaded=oldNode.Deserialize<LyricLibraryEntry>();
        check(reloaded is {AutomaticMatchRevision:0}&&LyricMatchScore.NeedsAutomaticReview(reloaded),
            "Existing lyric library JSON without revision continues to load and is reviewed lazily");
    }
}
