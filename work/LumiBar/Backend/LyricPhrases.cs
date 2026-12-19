using System.Text.RegularExpressions;

namespace LumiBar;

internal static partial class CapsuleLyricPages
{
    private static readonly HashSet<string> Links=new(StringComparer.OrdinalIgnoreCase)
        {"and","but","or","so","because","before","after","although","until","unless","when","whenever","while","where","wherever","then","if","though","yet","as","since"};
    private static readonly HashSet<string> PhraseStarts=new(StringComparer.OrdinalIgnoreCase)
        {"across","along","around","behind","beneath","beyond","down","from","in","into","near","on","outside","over","through","under","with","without","towards","against"};
    private static readonly HashSet<string> Incomplete=new(StringComparer.OrdinalIgnoreCase)
        {"a","an","the","of","to","at","by","my","your","our","their","his","her","some","for","this","these","those","that","i","you","we","they","he","she","it","am","is","are","was","were","be","been","have","has","will","would","could","should","can","cannot","not","don't","it's","i'm","i'll","you're","so","no"};
    private static readonly string[] ChineseLinks={"可是","但是","于是","因为","所以","如果","虽然","直到","然后","然而","而且","却又","当我","当你","而我","而你","我们","你们","他们","她们","它们","大家","我会","我想","我在","你在","你却","我却","只要","就算","哪怕","即使","曾经","再也","从此","依然","终于","仍然","走过","穿过","望着","看着","听见","看见","沿着","回到","带着","向着","於是","因為","雖然","然後","我們","你們","他們","她們","它們","我會","你卻","我卻","曾經","從此","終於","走過","穿過","望著","看著","聽見","看見","沿著","帶著","向著"};
    private const int EnglishTailLimit=6;
    private const string OpenEnd="的得地与和把被向跟将从在为于对让却就还也很或着比到只又再而没我你他她它们";
    private const string UnfinishedBeforeSpace="的得地与和把被向跟将从在为于对让却就还也很或着比到只又再而没與將從為於對讓卻還沒著";
    private const string WeakStart="的得地了着过呢啊吧吗呀哦，。？、！；：";
    private static readonly Regex SharedToken=new(@"[0-9]+(?:[.:][0-9]+)*|[a-zA-Z]{2,}(?:['’][a-zA-Z]+)?");
    private static bool Han(char c)=>c is >= '\u3400' and <= '\u9fff';

    private static bool Kana(char c)=>c is >= 'ぁ' and <= 'ゖ' or >= 'ァ' and <= 'ヺ' or >= '\uff66' and <= '\uff9d';
    private static bool Latin(char c)=>char.IsAsciiLetter(c)||char.IsLetter(c)&&
        c is >= '\u00c0' and <= '\u024f' or >= '\u1e00' and <= '\u1eff' or >= 'Ａ' and <= 'Ｚ' or >= 'ａ' and <= 'ｚ';

    // Without trustworthy boundaries, keep one complete line. Never manufacture
    // a break just because a glyph, a space or a word timestamp is available.
    internal static CapsuleLyricPage[] ForDisplay(string text,double width,double seconds,bool translation,
        Func<string,double> measure,int[]? pauses=null,Func<string,IReadOnlySet<int>?>? tokenize=null,
        CapsuleWordClock? clock=null,bool canScroll=true)
    {
        var pages=Plan(text,width,seconds,translation,measure,pauses,tokenize,clock,canScroll);
        if(canScroll||!double.IsFinite(width)||width<=0||text.Length is 0 or >1024||
            pages.All(page=>measure(page.Text)<=width))return pages;
        return StaticPages(text,width,measure,seconds,clock,text.Any(Han)?tokenize?.Invoke(text):null);
    }

    internal static double Position(int offset,int length,CapsuleWordClock? clock)=>
        clock?.At(offset,length)??offset/(double)Math.Max(1,length);

    internal static bool Readable(CapsuleLyricPage[] pages,int length,double seconds,CapsuleWordClock? clock)
    {
        for(var i=0;i<pages.Length&&seconds>0;i++)
        {
            var end=i+1<pages.Length?pages[i+1].Start:length;
            if(seconds*(Position(end,length,clock)-Position(pages[i].Start,length,clock))<.36)return false;
        }
        return true;
    }

    private static CapsuleLyricPage[] Plan(string text,double width,double seconds,bool translation,
        Func<string,double> measure,int[]? pauses,Func<string,IReadOnlySet<int>?>? tokenize,CapsuleWordClock? clock,bool canScroll)
    {
        CapsuleLyricPage[] whole=[new(0,text)];
        if(width<=0||!double.IsFinite(width)||text.Length is 0 or >1024)return whole;
        var length=measure(text);
        if(length<=width||seconds is >0 and <.72)return whole;
        var fast=LyricViewport.TooFast(length-width,seconds);
        var han=text.Any(Han);
        var english=!han&&text.Any(Latin)&&!text.Any(c=>char.IsLetter(c)&&!Latin(c));
        // Measure the actual visible prefix in this font. A short tail can glide
        // into view, but a long held note should not force two screens to scroll.
        if(canScroll&&length<width*1.55)
        {
            // Round to the nearest Han cell so fractional layout and a
            // separator cannot turn roughly four characters into five.
            if(han&&length-width<4.5*measure("汉字宽度")/4)return whole;
            if(english)
            {
                // Separators and punctuation take up space, but do not spend
                // the letter budget. Measure through the seventh letter from the end.
                var remaining=EnglishTailLimit;
                var prefix=text.Length;
                while(prefix>0)
                {
                    if((Latin(text[prefix-1])||char.IsDigit(text[prefix-1]))&&remaining--==0)break;
                    prefix--;
                }
                if(prefix==0||measure(text[..prefix])<=width)return whole;
            }
        }
        var punctuated=Split(text,width,measure);
        if(punctuated.Length is 2 or 3&&Readable(punctuated,text.Length,seconds,clock))return punctuated;
        // The source can stand on its own when the translation is absent,
        // unspaced or in the opposite order. It does not prove bilingual pairing.
        if(!translation&&text.Any(Kana)&&text.Any(char.IsWhiteSpace)&&Phrases(text) is {} japanese&&
            Readable(japanese,text.Length,seconds,clock))return japanese;
        // Slow Chinese originals still need readable pages. Prefer explicit
        // separators. Without them, only consider existing clause cues.
        var chinese=!translation&&text.Any(Han)&&!text.Any(c=>char.IsLetter(c)&&!Han(c));
        var spaced=chinese&&text.Any(char.IsWhiteSpace);
        var slowOriginal=!translation&&!fast&&punctuated.Length==1;
        if(slowOriginal&&!chinese&&!english)return whole;
        var wordBreaks=new HashSet<int>();

        var cuts=new SortedDictionary<int,double>();
        foreach(var cut in ClauseBoundaries(text).Skip(1).SkipLast(1))cuts[cut]=0;
        var tokens=!(slowOriginal&&spaced)&&text.Any(Han)?tokenize?.Invoke(text):null;
        var quoted=new Stack<char>();
        for(var i=1;i<text.Length;i++)
        {
            var c=text[i-1];
            if(quoted.TryPeek(out var close)&&c==close&&!IsApostrophe(text,i-1)){quoted.Pop();continue;}
            var opener=Opening.IndexOf(c);
            if(opener>=0&&HasClosingQuote(text,i-1,Closing[opener]))quoted.Push(Closing[opener]);
            if(quoted.Count>0||cuts.ContainsKey(i)||char.IsWhiteSpace(text[i]))continue;
            if(slowOriginal&&spaced&&!char.IsWhiteSpace(c))continue;
            var pause=pauses?.Contains(i)==true;
            if(Han(text[i])&&Han(c))
            {
                if(tokens!=null&&!tokens.Contains(i)||OpenEnd.Contains(c)||WeakStart.Contains(text[i]))continue;
                if(pause&&tokens!=null)cuts[i]=.08;
                else if(i+1<text.Length&&text[i+1]=='们'&&"我你他她它".Contains(text[i]))cuts[i]=.06;
                else if(ChineseLinks.Any(link=>text.AsSpan(i).StartsWith(link,StringComparison.Ordinal)))cuts[i]=.17;
            }
            else if(char.IsWhiteSpace(c))
            {
                var previous=text[..i].TrimEnd().Split(' ')[^1];
                var word=text[i..].Split(' ',2)[0];
                if(Incomplete.Contains(previous)||Links.Contains(previous)||PhraseStarts.Contains(previous)&&!Links.Contains(word)||
                    Abbreviations.Contains(previous.TrimEnd('.'))||!char.IsLetterOrDigit(text[i]))continue;
                if(pause)cuts[i]=.08;
                else if(Links.Contains(word))cuts[i]=.10;
                else if(PhraseStarts.Contains(word))
                {
                    var following=text[(i+word.Length)..].TrimStart().Split(' ',2)[0];
                    if(!Links.Contains(following))cuts[i]=.27;
                }
                else if(english)wordBreaks.Add(i);
                else if(Han(text[i])&&previous.Length>0&&!(spaced?UnfinishedBeforeSpace:OpenEnd).Contains(previous[^1])&&
                    !WeakStart.Contains(text[i])&&!"著過嗎".Contains(text[i]))cuts[i]=.18;
            }
        }
        if(cuts.Count>36||cuts.Count==0&&wordBreaks.Count==0)return whole;
        // Let a long clause use an ordinary word boundary alongside a stronger
        // break. Keep the search bounded even for pasted paragraphs.
        if(cuts.Count+wordBreaks.Count<=36)
            foreach(var at in wordBreaks)cuts[at]=.42;
        var points=cuts.Keys.ToArray();
        var clauses=english?points.Where(p=>cuts[p]==0).ToArray():Array.Empty<int>();
        var scaled=new Dictionary<int,double>{{0,0},{text.Length,length}};
        var gaps=new Dictionary<int,double>{{0,0}};
        foreach(var point in points)
        {
            var prefix=text[..point];
            scaled[point]=measure(prefix.TrimEnd());
            gaps[point]=char.IsWhiteSpace(prefix[^1])?Math.Max(0,measure(prefix)-scaled[point]):0;
        }
        var best=double.PositiveInfinity;
        var bestFits=false;
        var bestExplicit=false;
        int[]? choice=null;
        void Evaluate(int[] boundaries)
        {
            var n=boundaries.Length-1;
            var score=(n-2)*.48;
            var fits=true;
            var explicitOnly=spaced;
            for(var j=0;j<n;j++)
            {
                var a=boundaries[j];var b=boundaries[j+1];
                var w=scaled[b]-scaled[a]-gaps[a];
                if(w>width)fits=false;
                if((!spaced&&w<length/n*.52)||!CanReadAlone(text[a..b].Trim()))return;
                if(seconds>0&&seconds*(Position(b,text.Length,clock)-Position(a,text.Length,clock))<.36)return;
                if(a!=0)
                {
                    if(!char.IsWhiteSpace(text[a-1]))explicitOnly=false;
                    score+=cuts[a];
                }
                score+=Math.Pow(w*n/length-1,2)*1.8+Math.Pow(Math.Max(0,w/width-1),2)*5;
            }
            // When even three pages need motion, keep complete clauses together
            // instead of putting the start of the next clause on the previous page.
            if(!fits&&english)
                explicitOnly=clauses.Length==n-1&&boundaries.AsSpan(1,n-1).SequenceEqual(clauses);
            // Prefer three legible, stationary phrases to two that still have to scroll.
            // For equally readable layouts, respect the lyricist's separators
            // before trading them for more evenly sized inferred phrases.
            if(choice==null||fits&&!bestFits||fits==bestFits&&
                (explicitOnly&&!bestExplicit||explicitOnly==bestExplicit&&score<best))
            {bestFits=fits;bestExplicit=explicitOnly;best=score;choice=boundaries;}
        }
        for(var i=0;i<points.Length;i++)
        {
            Evaluate([0,points[i],text.Length]);
            for(var j=i+1;j<points.Length;j++)Evaluate([0,points[i],points[j],text.Length]);
        }
        if(choice==null)return whole;
        return choice.Zip(choice.Skip(1),(a,b)=>new CapsuleLyricPage(a,text[a..b].TrimEnd())).ToArray();
    }

    // Reduced motion disables the marquee. Use static, whole-word pages
    // instead of sacrificing the last few words to an ellipsis. Fall back
    // to a grapheme boundary only when a single token exceeds the viewport.
    private static CapsuleLyricPage[] StaticPages(string text,double width,Func<string,double> measure,
        double seconds,CapsuleWordClock? clock,IReadOnlySet<int>? tokens)
    {
        var starts=System.Globalization.StringInfo.ParseCombiningCharacters(text).Append(text.Length).ToArray();
        var pages=new List<CapsuleLyricPage>();
        var first=0;
        while(first<starts.Length-1)
        {
            while(first<starts.Length-1&&char.IsWhiteSpace(text[starts[first]]))first++;
            if(first>=starts.Length-1)break;
            int lo=first+1,hi=starts.Length-1;
            while(lo<hi)
            {
                var mid=(lo+hi+1)/2;
                if(measure(text[starts[first]..starts[mid]].TrimEnd())<=width)lo=mid;
                else hi=mid-1;
            }
            var last=lo;
            if(last<starts.Length-1)
            {
                var best=double.PositiveInfinity;
                var startTime=Position(starts[first],text.Length,clock);
                // Near the end, leave enough time and space for the final word.
                // Prefer a real segment boundary over a split inside a Han word.
                for(var k=lo;k>first&&lo-k<48;k--)
                {
                    var at=starts[k];
                    var next=text[at];
                    var prior=text[at-1];
                    if(Closing.Contains(next)||ClausePunctuation.Contains(next))continue;
                    var explicitBreak=char.IsWhiteSpace(next)||char.IsWhiteSpace(prior)||ClausePunctuation.Contains(prior);
                    if(!explicitBreak&&!Han(prior)&&!Kana(prior))continue;
                    var cut=Position(at,text.Length,clock);
                    double cost=(lo-k)/(double)(lo-first);
                    if(!explicitBreak&&tokens!=null&&!tokens.Contains(at))cost+=1;
                    if(OpenEnd.Contains(prior)||WeakStart.Contains(next))cost+=1;
                    if(k-first<4||starts.Length-1-k<4)cost+=2;
                    if(seconds>0&&seconds*Math.Min(cut-startTime,1-cut)<.36)cost+=4;
                    if(cost>=best)continue;
                    best=cost;last=k;
                    if(cost==0)break;
                }
            }
            pages.Add(new(starts[first],text[starts[first]..starts[last]].TrimEnd()));
            first=last;
        }
        return pages.Count>0?pages.ToArray():[new(0,text)];
    }

    private static CapsuleLyricPage[]? Phrases(string line)
    {
        var chunks=Regex.Matches(line,@"\S+");
        if(chunks.Count is <2 or >3)return null;
        var pages=new CapsuleLyricPage[chunks.Count];
        var depth=0;
        for(var i=0;i<chunks.Count;i++)
        {
            var part=chunks[i];
            if(!CanReadAlone(part.Value)||part.Length<line.Length*.52/chunks.Count)return null;
            foreach(var c in part.Value)
            {
                if(Opening.Contains(c))depth++;
                else if(Closing.Contains(c))depth--;
            }
            if(depth!=0)return null;
            pages[i]=new(part.Index,part.Value);
        }
        return pages;
    }

    // One or two matching spaces in Japanese and Chinese lyrics can be explicit
    // phrase markers, even when the singer holds a note right up to the next onset.
    internal static (CapsuleLyricPage[] Original,CapsuleLyricPage[] Translation)? JapaneseSpacePair(
        string text,string meaning,double seconds)
    {
        if(text.Length is 0 or >1024||meaning.Length is 0 or >1024||!text.Any(Kana)||
            meaning.Any(Kana)||!meaning.Any(Han)||!text.Any(char.IsWhiteSpace)||!meaning.Any(char.IsWhiteSpace))return null;

        if(Phrases(text) is not {} a||Phrases(meaning) is not {} b||a.Length!=b.Length||
            ConflictingOrder(text,meaning))return null;
        for(var i=0;i<a.Length;i++)
        {
            var portion=a[i].Text.Length/(double)text.Length;
            if(seconds*portion<.36||Math.Abs(portion-b[i].Text.Length/(double)meaning.Length)>.20||
               b[i].Text.Count(Han)<4)return null;
        }
        // Only use characters that identify a single phrase on each side.
        // Repeated characters (e.g. 手 in both 左手 and 右手) cannot indicate order.
        var anchored=new HashSet<int>();
        var conflicts=0;
        foreach(var c in text.Where(Han).Distinct())
        {
            var source=Array.FindIndex(a,p=>p.Text.Contains(c));
            var target=Array.FindIndex(b,p=>p.Text.Contains(c));
            if(target<0||a.Skip(source+1).Any(p=>p.Text.Contains(c))||b.Skip(target+1).Any(p=>p.Text.Contains(c)))continue;
            if(source==target)anchored.Add(source);
            else conflicts++;
        }
        // A single incidental character (見上げる / 小路上) should not outweigh
        // two matching clauses. Three clauses need at least two ordered anchors.
        return anchored.Count>=a.Length-1&&anchored.Count>conflicts?(a,b):null;
    }

    // A bilingual clause can be longer in one language. Keep the same subject
    // on both sides of a single explicit break, then page inside that clause.
    internal static int ClauseBreak(string text)
    {
        if(text.Length is 0 or >1024)return 0;
        var edges=ClauseBoundaries(text);
        return edges.Count==3?edges[1]:0;
    }

    internal static CapsuleLyricPage[]? SubjectPair(string text,string meaning,CapsuleLyricPage[] parts)
    {
        if(parts.Length is <2 or >3||ClauseBreak(meaning)!=parts[1].Start)return null;
        var cut=ClauseBreak(text);
        if(cut==0||cut<text.Length*.20||cut>text.Length*.8)return null;
        var last=text[cut..].Trim();
        var first=text[..cut].TrimEnd();
        if(!CanReadAlone(first)||!CanReadAlone(last))return null;
        var subject=last.Split(' ',2)[0].ToLowerInvariant() switch
        {
            "i" or "i'm" or "i'll"=>"我","you"=>"你","we"=>"我们",
            "they"=>"他们","he"=>"他","she"=>"她",_=>""
        };
        if(subject==""||!parts[1].Text.StartsWith(subject,StringComparison.Ordinal))return null;
        if(subject.Length==1&&parts[1].Text.StartsWith(subject+"们",StringComparison.Ordinal))return null;
        if(parts[0].Text.StartsWith(subject,StringComparison.Ordinal)||
            first.StartsWith(last.Split(' ',2)[0]+" ",StringComparison.OrdinalIgnoreCase))return null;
        return [new(0,first),new(cut,last)];
    }

    internal static bool ConflictingOrder(string original,string meaning)
    {
        if(original.Length>1024||meaning.Length>1024)return false;
        static Dictionary<string,int> Positions(string line)
        {
            var positions=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            foreach(Match token in SharedToken.Matches(line))
            {
                var key=token.Value;
                if(Incomplete.Contains(key)||Links.Contains(key)||PhraseStarts.Contains(key))continue;
                if(!positions.TryAdd(key,token.Index))positions[key]=-1;
            }
            return positions;
        }
        var target=Positions(meaning);
        var seen=-1;
        foreach(var (key,index) in Positions(original).OrderBy(pair=>pair.Value))
        {
            if(index<0||!target.TryGetValue(key,out var at)||at<0)continue;
            if(at<seen)return true;
            seen=at;
        }
        return false;
    }

    // Accept only distinct, ordered anchors shared by both languages. Commas
    // alone say nothing about the order of clauses in the translated sentence.
    internal static bool CanPair(CapsuleLyricPage[] original,CapsuleLyricPage[] translation)
    {
        if(original.Length<2||original.Length!=translation.Length)return false;
        static HashSet<string> Tokens(CapsuleLyricPage page)=>SharedToken.Matches(page.Text).Select(m=>m.Value)
            .Where(s=>!Incomplete.Contains(s)&&!Links.Contains(s)&&!PhraseStarts.Contains(s)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var a=original.Select(Tokens).ToArray();
        var b=translation.Select(Tokens).ToArray();
        for(var i=0;i<a.Length;i++)
        {
            if(!a[i].Overlaps(b[i]))return false;
            for(var j=0;j<a.Length;j++)if(i!=j&&a[i].Overlaps(b[j]))return false;
        }
        return true;
    }
}
