using LumiBar;
using System.Text.Json;

internal static class Windows086Regression
{
    internal static void Run(Action<bool,string> check)
    {
        var city=new City("武清区",39,117,"武清区，天津市，中国","Asia/Shanghai");
        check(city.DisplayName=="武清区 · 天津市，中国"&&city.Region.StartsWith("武清区")&&city.TimeZone=="Asia/Shanghai","086 city label only removes repeated leading level");
        check((city with{Region="武清区北，天津市"}).DisplayName=="武清区 · 武清区北，天津市"&&
            (city with{Region="武清区"}).DisplayName=="武清区","086 preserve different districts and trim empty suffix");
        check(new City("New York",0,0,"New York · USA").DisplayName=="New York · USA"&&
            new City("York",0,0,"York County").DisplayName=="York · York County","086 city names may contain spaces");
        var prefs=JsonSerializer.Deserialize<Preferences>("{\"Sensitivity\":1.8}")!;
        prefs.Normalize();prefs.Sensitivity=1.1;
        check(prefs.ExpandedResponse==1.8,"086 inherit old response before first independent change");
        prefs.ExpandedSensitivity=2.4;prefs.Normalize();
        var saved=JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(prefs))!;
        check(saved.ExpandedResponse==2.4&&saved.Sensitivity==1.1,"086 expanded response persists independently");

        var tmp=Directory.CreateTempSubdirectory("lumibar086");
        try
        {
            var db=new LyricLibraryStore(tmp.FullName);
            var song=db.Observe("key","Orchard","Green Garden","Riverside","QQMusic",170);
            var lines=Enumerable.Range(1,40).Select(i=>new LyricLine(i*4,$"Line {i}")).ToArray();
            var wrong=new LyricCandidate(song.Title,song.Artist,song.Album,170,"QQ",lines.Select(line=>line with{
                Translation="译文",Words=[new(line.Seconds,line.Seconds+1,"Line "),new(line.Seconds+1,line.Seconds+2,line.Text[5..])]}).ToArray(),"123");
            var other=wrong with{CatalogId="124",Lines=lines};
            var key=LyricDecisions.Key(wrong);
            var flagged=db.Replace(song,song.SetExcluded(key,true));
            check(flagged.LegacyCutoff==DateTimeOffset.MinValue,"086 marking does not hide previously imported files");
            check(!song.Excludes(wrong)&&flagged.Excludes(wrong)&&!flagged.Excludes(other)&&
                !flagged.Excludes(wrong with{Source="网易云"}),"086 mark is scoped to recording, provider and version");
            check(LyricMatchScore.PickAutomatic(flagged,[wrong,other],true)==other&&
                LyricMatchScore.PickTextPreview(flagged,[wrong])==null,"086 skip flagged match and untimed preview");
            var primary=other with{Source="LRCLIB"};
            check(LyricTranslation.Fill(song,primary,[wrong]).Any(l=>l.Translation!=null)&&
                LyricTranslation.Fill(flagged,primary,[wrong]).All(l=>l.Translation==null)&&
                LyricTranslation.FillWordTiming(song,primary,[wrong]).Any(l=>l.Words!=null)&&
                LyricTranslation.FillWordTiming(flagged,primary,[wrong]).All(l=>l.Words==null),"086 no flagged translation or word donors");
            check(!LyricMatchCommit.Save(db,song,wrong.Lines,"QQ",true,default)!.HasLyrics,"086 mark wins in-flight match race");
            var receipt=LyricAdoption.Capture(flagged,other);
            var selected=LyricMatchCommit.Save(db,flagged,lines,"QQ",true,default,receipt)!;
            check(LyricMatchScore.PickCachedUpgrade(selected,[wrong],true,true)==null,"086 cached upgrade honors exclusion");
            var again=new LyricLibraryStore(tmp.FullName).Find(song.Key)!;
            check(again.Adoption==receipt&&again.Excludes(wrong)&&song.Adoption==null&&
                LyricMatchScore.Compare(again,other with{Title="Unrelated"}).Percent!=again.Adoption.Percent,
                "086 adoption score and exclusions survive disk and rescore, legacy score unknown");
            check(LyricMatchScore.PickCachedUpgrade(again with{Adoption=receipt with{Percent=90}},[other],true,true)==other,
                "086 adopted score prevents regrading the cached version against itself");
            var unmarked=again.SetExcluded(key,false);
            check(LyricMatchScore.PickAutomatic(unmarked,[wrong],true)==wrong&&unmarked.Adoption==receipt,
                "086 undo only affects future choices");
            var local=other with{CatalogId=null};
            check(LyricDecisions.Key(local)==LyricDecisions.Key(local with{Lines=wrong.Lines})&&
                LyricDecisions.Key(local)!=LyricDecisions.Key(local with{Lines=[new(1,"different")]}),"086 stable fallback survives translation enrichment");
        }
        finally{tmp.Delete(true);}
    }
}
