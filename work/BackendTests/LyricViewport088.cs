using LumiBar;

internal static class LyricViewport088
{
    internal static void Run(Action<bool,string> check)
    {
        static CapsuleLyricPage[] Parts(string text,int width,double seconds=1.9,bool translated=false,int[]? pauses=null)=>
            CapsuleLyricPages.ForDisplay(text,width*6,seconds,translated,s=>s.Length*6,pauses);
        static CapsuleLyricPage[] Two(string first,string last)=>[new(0,first),new(first.Length,last)];
        var intact="And the quick brown fox jumps high";
        check(Parts(intact,20,.2).Single().Text==intact,"unmarked words do not become arbitrary lyric fragments");
        var longLine="We kept the lights on, until the train arrived";
        check(Parts(longLine,24).Select(p=>p.Text).SequenceEqual(["We kept the lights on,","until the train arrived"]),
            "keep punctuation with its clause");
        var rapid=Parts("We watched the sun go down and we waited for the morning",28,.95);
        check(rapid.Length==2&&rapid[1].Text.StartsWith("and we"),"an explicit connector can begin the second phrase");
        check(Parts("Drive away it's the same,drive away it's the same",30).Length==2,"repetition never strands the last word");
        check(Parts("We kept the lights on, forever",20,.15).Length==1,"one-word tail stays attached");
        check(Parts("等风吹过山岗我们沿着小路回家",8,8,true).Length==2,"a long translation splits even at a slow singing pace");
        var cn="晚霞漫过无人的海岸我们沿着熟悉的街道回家";
        var chinese=CapsuleLyricPages.ForDisplay(cn,100,1.75,true,s=>s.Length*10);
        check(chinese.Length==2&&chinese[1].Text.StartsWith("我们")&&string.Concat(chinese.Select(p=>p.Text))==cn,
            "a fast unpunctuated translation splits at a complete phrase");
        var road="远方的灯火在窗外渐渐熄灭我们沿着寂静的河岸走过熟悉的路口走向远处的星光";
        var pages=CapsuleLyricPages.ForDisplay(road,144,2,true,s=>s.Length*12,[14]);
        check(pages.Length is 2 or 3&&pages[0].Text=="远方的灯火在窗外渐渐熄灭"&&
            string.Concat(pages.Select(p=>p.Text))==road,"even a timed pause must not strand a Chinese subject");
        var stationary=CapsuleLyricPages.ForDisplay(road,172,2,true,s=>s.Length*10);
        check(stationary.Select(p=>p.Text).SequenceEqual(["远方的灯火在窗外渐渐熄灭","我们沿着寂静的河岸","走过熟悉的路口走向远处的星光"]),
            "prefer three complete visible phrases over two that require scrolling");
        check(Parts("The station was empty, the carriage was crowded",29,.53).Length==1,
            "punctuated phrases need time to read");
        const string firstCn="當清晨的第一班列車離開車站";
        const string secondCn="窗外的雲跟著我們去旅行";
        foreach(var separator in new[]{" ","　","  "," \t "})
        {
            var pieces=Parts(firstCn+separator+secondCn,14,8.1);
            check(pieces.Length==2&&pieces[0].Text==firstCn&&pieces[1].Text==secondCn&&pieces[1].Start==firstCn.Length+separator.Length,
                $"Slow Chinese lyrics preserve a complete 13+11 split across {separator.Length} whitespace characters");
        }
        check(Parts("暮色轻轻落在远处 渔火照亮回家的路",11,9).Length==2,
            "Simplified Chinese originals also honor explicit spaces at a slow pace");
        check(Parts("山间的晨雾散去 天边的云彩泛红 河岸的灯光熄灭",9,9).Length==3,
            "Three complete Chinese phrases can page without punctuation");
        check(Parts(firstCn+" "+secondCn,30,8).Length==1&&Parts(firstCn+secondCn,14,8).Length==1&&
            Parts(firstCn+" 啊",10,8).Length==1&&Parts("「"+firstCn+" "+secondCn+"」",14,8).Length==1&&
            Parts(firstCn+" "+secondCn,14,.4).Length==1,
            "Fitting, unmarked, orphaned, quoted or fleeting lines stay intact");
        check(Parts("夏天在山谷里等着 我们走过田野",10,8).Length==1&&
            Parts("这一段歌词有我的 一段未完成的心愿",10,8).Length==1,
            "Do not leave Chinese particles hanging at the end of a spaced phrase");
        check(Parts("等到海边最后一盏灯终于熄灭 远处天亮",10,10).Length==2,
            "A short but complete four-character closing thought can stand after a longer phrase");
        check(Parts("一艘小船慢慢靠岸我们沿着小路回家",10,10).Length==2,
            "A slow Chinese original can also use an explicit new clause without a space");
        check(Parts("星光灑落我又想起你 明天還要繼續遠行",11,9).Length==2&&
            Parts("最后一班车带走了我们 夜色落在窗外",11,9).Length==2,
            "An explicit Chinese phrase can end in a personal pronoun");
        check(CapsuleLyricPages.ForDisplay("暮色慢慢降临 河岸边我们沿着街道回家",120,1.1,false,s=>s.Length*10)
            .Select(p=>p.Text).SequenceEqual(["暮色慢慢降临","河岸边我们沿着街道回家"]),
            "A fast Chinese lyric prefers a fitting explicit break to a more balanced inferred one");
        const string marginCn="海边的晨雾散开 天边升起明月";
        const string marginEn="We crossed the river and kept walking";
        foreach(var translated in new[]{false,true})
        {
            check(Parts(marginCn,marginCn.Length-4,7,translated).Length==1&&
                Parts(marginCn,marginCn.Length-5,7,translated).Length==2,
                $"Chinese keeps a four-character overhang and pages a fifth (translation={translated})");
            check(Parts(marginEn,marginEn.Length-6,9,translated).Length==1&&
                Parts(marginEn,marginEn.Length-7,9,translated).Length==2&&
                Parts(marginEn,marginEn.Length-8,9,translated).Length==2,
                $"English keeps six overflowing letters but pages seven or eight (translation={translated})");
            const string shortTail="We crossed the river and turned around";
            check(Parts(shortTail,shortTail.Length-7,9,translated).Length==1,
                $"A separator before six trailing letters does not count as a seventh letter (translation={translated})");
            const string twoWords="We crossed the river and went by";
            check(Parts(shortTail+"!",shortTail.Length-6,9,translated).Length==1&&
                Parts(twoWords,twoWords.Length-7,9,translated).Length==1&&
                Parts(marginEn+"!",marginEn.Length-7,9,translated).Length==2,
                $"Punctuation and spaces do not use the six-letter budget (translation={translated})");
            const string ordinary="Golden rain fills empty streets";
            var split=Parts(ordinary,ordinary.Length-7,9,translated);
            check(Parts(ordinary,ordinary.Length-6,9,translated).Length==1&&split.Length==2&&
                string.Join(" ",split.Select(page=>page.Text))==ordinary&&split.All(page=>page.Text.Length<=ordinary.Length-7),
                $"Seven extra letters permit a whole-word break below 1.4 widths (translation={translated})");
        }
        check(CapsuleLyricPages.ForDisplay("清早月台的人群漸漸散去 只剩遠方燈火",172,12,false,
            s=>s.Sum(c=>c==' '?3.5:13)).Length==1,
            "Fractional space and capsule edge insets preserve a roughly four-cell overhang");
        check(Parts("Golden rain fills empty streets",17,10).Length==2,
            "A long slow English line can use a balanced whole-word boundary");
        check(Parts("We stayed by the river and waited all night",32,10).Length==2,
            "Several overflowing short English words can start a new phrase");
        check(Parts("We ran and watched golden rivers flow",20,10).Select(p=>p.Text)
            .SequenceEqual(["We ran and watched","golden rivers flow"]),
            "A connector too early to form a phrase does not block a fitting English word boundary");
        check(Parts("Drive away it's the same,drive away it's the same",15,10).Select(p=>p.Text)
            .SequenceEqual(["Drive away it's the same,","drive away it's the same"]),
            "Very narrow layouts keep explicit clauses rather than leaking words across punctuation");
        const string triple="The early light that we were expecting is on the horizon";
        foreach(var translated in new[]{false,true})
        {
            var three=Parts(triple,22,5,translated);
            check(three.Length==3&&three.All(p=>p.Text.Length<=22&&triple.Substring(p.Start,p.Text.Length)==p.Text)&&
                string.Join(" ",three.Select(p=>p.Text))==triple,"Long English phrases combine ordinary breaks with connectors");
        }
        check(Parts("“"+triple+"”",22,5).Length==1&&Parts(triple,22,.6).Length==1,
            "English fallback respects quotations and brief lines");
        check(LyricViewport.KeepVisible(120,414,440,180,false)==260&&
            LyricViewport.KeepVisible(140,26,440,180,true)==0&&LyricViewport.KeepVisible(20,96,440,180,false)==20,
            "Karaoke catches up at either trailing edge without shifting a readable syllable");
        var preview=new CapsuleLyricTimeline([new(2,"Intro"),new(4,"Heading out towards the coast",
            [new(4,5,"Heading out "),new(5.4,6,"towards the coast")],6)]);
        var before=preview.Read(2.5,0,6);
        var during=preview.Read(4.5,0,6);
        check(before is {NextSeconds:2,NextPauses:[12]}&&during is {Pauses:[12]},
            "next lyric preview and live page share the vocal break");
        var a=Two("We left Paris,","we love London");
        check(CapsuleLyricPages.CanPair(a,Two("离开Paris，","我们爱London")),"two ordered place names pair");
        check(!CapsuleLyricPages.CanPair(a,Two("我们爱London，","离开Paris")),"reordered place names must not pair");
        check(!CapsuleLyricPages.CanPair(a,Two("离开巴黎，","我们爱伦敦")),"equal number of clauses cannot prove semantic alignment");
        check(!CapsuleLyricPages.CanPair(Two("We spoke at 10","we left at 10"),Two("10点交谈","10点离开")),"repeated timing markers do not imply order");
        check(CapsuleLyricPages.CanPair(Two("We met in 1997","we left in 2009"),Two("1997年相遇","2009年离开")),"distinct years preserve order");
        const string jp="海へと続く道を歩いて 空を見上げる";
        const string zh="走在通往大海的小路上 抬头望着天空";
        var aligned=CapsuleLyricPages.JapaneseSpacePair(jp,zh,9);
        check(aligned is {} pair&&pair.Original[1].Start==jp.IndexOf('空')&&pair.Translation[1].Text=="抬头望着天空",
            "Japanese kana and matching Chinese clauses can pair through held notes");
        var wide=CapsuleLyricPages.JapaneseSpacePair(jp.Replace(" ","　 "),zh.Replace(" ","  "),9);
        check(wide is {} gap&&gap.Original[1].Start==jp.IndexOf('空')+1&&gap.Translation[1].Start==zh.IndexOf('抬')+1,
            "Multiple full-width and half-width spaces preserve the UTF-16 offsets of both lines");
        check(CapsuleLyricPages.JapaneseSpacePair("春を探して 夏を追って 秋を迎えた","寻找春天 追逐夏天 迎接秋天",5)?.Original.Length==3,
            "Three distinct spaced clauses keep their original sequence");
        check(CapsuleLyricPages.JapaneseSpacePair("春を探して いつかきっと きみのもとへ","寻找春天 回到你身边 总有一天",5)==null,
            "One matching phrase cannot establish the order of three clauses");
        check(CapsuleLyricPages.JapaneseSpacePair(jp,"抬头望着天空 走在通往大海的小路上",9)==null,
            "Reversed Japanese and Chinese anchors cannot force a paired switch");
        check(CapsuleLyricPages.JapaneseSpacePair(jp,zh.Replace(" ",""),9)==null&&
            CapsuleLyricPages.JapaneseSpacePair(jp,zh+" 喝一杯水",9)==null,
            "Unmatched spaces leave the independent phrase plans intact");
        check(CapsuleLyricPages.JapaneseSpacePair("「海へ続く坂を 空へ歩く」",zh,9)==null&&
            CapsuleLyricPages.JapaneseSpacePair(jp,zh,.57)==null&&
            CapsuleLyricPages.JapaneseSpacePair("朝の海へと歩いて 空",zh,9)==null,
            "Quoted phrases, blink-long spans and single-character tails stay intact");
        check(CapsuleLyricPages.JapaneseSpacePair("ここからずっと ほほえんで","四周一片寂静 微笑看着我",8)==null&&
            CapsuleLyricPages.JapaneseSpacePair("右手に花を 左手に夢を","左手捧着梦 右手举着花",8)==null,
            "No shared anchor or a repeated character across both clauses cannot establish order");
        check(CapsuleLyricPages.JapaneseSpacePair("右手に花を 左手に夢を","右手举着花  左手捧着梦",8)!=null,
            "A repeated character does not mask two other distinct anchors");
        var separated=new CapsuleLyricTimeline([new(1,jp,[new(1,4,jp.Split(' ')[0]),new(4,4.5," "),
            new(4.5,8,jp.Split(' ')[1])],8,zh)]);
        check(separated.Read(4.49,0,9)?.Sweep is {Fraction:1}&&
            separated.Read(4.5,0,9)?.Sweep?.Start==jp.IndexOf('空'),
            "An independent whitespace token waits for the next sung word");
        check(Parts("彩虹下的游乐场悄无声息渐渐消失",6,.2,true).Length==1,"no safe Chinese pivot keeps the whole line");
        check(Parts("A complete thought then another sentence",12,.45).Length==1,"a very short span should not flash separate phrases");
        check(LyricViewport.Travel(.24,70,4,true)==.24&&LyricViewport.Travel(1,70,4,true)==1,
            "088 normal translations retain linear travel to the last word");
        var gentle=new[]{30d,68,92,96}.All(d=>
        {
            var path=Enumerable.Range(0,101).Select(i=>d*LyricViewport.Travel(i/100d,d,2,false)).ToArray();
            return path.Zip(path.Skip(1)).All(p=>p.Second>=p.First&&p.Second-p.First<=LyricViewport.SpeedLimit*.02+.001);
        });
        check(gentle,"088 easing never accelerates a normal line beyond the reading limit");
        var timeline=new CapsuleLyricTimeline([new(1,"The first",VocalEnd:3,Translation:"相同的译文"),
            new(3,"The second",VocalEnd:6,Translation:"相同的译文"),new(7,"End")]);
        var first=timeline.Read(2,0,10);var next=timeline.Read(4,0,10);
        check(first is {LineSeconds:2,TranslationSeconds:5}&&next is {LineSeconds:3,TranslationSeconds:5}&&
            first.Value.TranslationProgress<next.Value.TranslationProgress,"088 shared translation uses both lines and does not rewind");
    }
}
