using LumiBar;

internal static class Windows0810Regression
{
    internal static void Run(Action<bool,string> check)
    {
        static DailyMoon At(int month,int date,int hour)=>DailyMoon.At(new DateTimeOffset(2024,month,date,hour,0,0,TimeSpan.Zero));
        check(At(4,8,18) is {Name:"新月",Illumination:<.002},"new moon at April 2024 solar eclipse");
        check(At(3,25,7) is {Name:"满月",Illumination:>.998},"full moon at March 2024 lunar eclipse");
        check(At(4,15,19) is {Waxing:true,Illumination:>.47 and <.53},"first quarter is right-lit");
        check(At(4,2,3) is {Waxing:false,Illumination:>.47 and <.53},"last quarter is left-lit");
        var date=new DateTime(2026,12,12);
        var zone=WeatherClock.Zone("Asia/Shanghai");
        var dates=Enumerable.Range(0,30).Select(i=>DailyMoon.ForDate(date.AddDays(i),zone)).ToArray();
        check(dates.Take(10).Select(d=>Math.Round(d.Illumination*100,1)).Distinct().Count()==10&&
            dates.Zip(dates.Skip(1)).All(pair=>Math.Abs(pair.First.Illumination-pair.Second.Illumination)<.14),
            "daily illumination changes continuously across named phase boundaries");
        check(dates[0]==DailyMoon.At(new DateTimeOffset(2026,12,12,12,0,0,TimeSpan.Zero))&&
            dates[0]!=DailyMoon.ForDate(date,TimeZoneInfo.Utc),"lunar phase samples forecast city evening");
        static CapsuleLyricPage[] Split(string value,int width)=>CapsuleLyricPages.ForDisplay(value,width*10,7.71,true,s=>s.Length*10);
        check(Split("我们走过山岗，直到天色微亮",11).Length==1,"a two-character overhang keeps the translation whole");
        check(Split("I crossed the river and followed you",30).Length==1,"a small two-word overflow does not force paging");
        var cn="天边的星星逐渐亮起，我紧紧握住你的手 向着海岸走去 等待清晨洒下的第一缕阳光";
        var parts=Split(cn,18);
        check(parts.Length==3&&parts[0].Text=="天边的星星逐渐亮起，","long translation keeps the first complete clause");
        check(CapsuleLyricPages.SubjectPair("The stars appeared, I held your hand and walked towards the shore",cn,parts)?.Length==2,
            "a new first person clause anchors the remaining translated phrases");
        check(CapsuleLyricPages.SubjectPair("The stars appeared, she took me to the shore",cn,parts)==null,
            "different subjects do not lock two clauses together");
        check(CapsuleLyricPages.ConflictingOrder("Paris to London","从London到Paris"),"reversed anchors retain the full meaning");
        check(!CapsuleLyricPages.ConflictingOrder("Paris London Paris","Paris到London再回Paris"),"repeated places are not evidence of inversion");
        check(!CapsuleLyricPages.ConflictingOrder("night love","glove night"),"partial English words are not bilingual anchors");
        check(Split("漫长季节隐没于寂静无声绵延不绝的旷野深处",12).Length==1,"unmarked long sentence is not chopped into glyphs");
    }
}
