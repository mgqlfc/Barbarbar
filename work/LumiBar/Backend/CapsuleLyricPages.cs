using System.Text;

namespace LumiBar;

internal readonly record struct CapsuleLyricPage(int Start,string Text)
{
    internal int End=>Start+Text.Length;

    internal CapsuleLyricSweep Project(CapsuleLyricSweep sweep)
    {
        var start=Math.Clamp(sweep.Start-Start,0,Text.Length);
        var end=Math.Clamp(sweep.End-Start,start,Text.Length);
        if(sweep.End<=sweep.Start||end==start)return new(start,end,0);
        var cursor=sweep.Start+(sweep.End-sweep.Start)*sweep.Fraction;
        return new(start,end,Math.Clamp((cursor-Start-start)/(end-start),0,1));
    }
}

internal static partial class CapsuleLyricPages
{
    private const string ClausePunctuation=",.;:!?，。；：！？…、";
    private const string Opening="([{‘“「『（［｛《〈【〔〖\"";
    private const string Closing=")]}’”」』）］｝》〉】〕〗\"";
    private static readonly HashSet<string> Abbreviations=new(StringComparer.OrdinalIgnoreCase)
    {
        "Dr","Mr","Mrs","Ms","Prof","Sr","Jr","St","vs","etc","e.g","i.e","feat","ft"
    };

    internal static CapsuleLyricPage[] Split(string text,double width,Func<string,double> measure)
    {
        var whole=new CapsuleLyricPage(0,text);
        if(text.Length==0||!double.IsFinite(width)||width<=0||measure(text)<=width)return [whole];
        var boundaries=ClauseBoundaries(text);
        if(boundaries.Count==2)return [whole];

        // Evaluate complete partitions so a good break never leaves an unreadable tail.
        var count=Enumerable.Repeat(int.MaxValue,boundaries.Count).ToArray();
        var slack=new double[boundaries.Count];
        var following=new int[boundaries.Count];
        count[^1]=0;
        for(var start=boundaries.Count-2;start>=0;start--)
        {
            for(var end=start+1;end<boundaries.Count;end++)
            {
                var phrase=Slice(start,end);
                var measured=measure(phrase);
                if(measured>width)break;
                if(count[end]==int.MaxValue||!CanReadAlone(phrase))continue;
                var candidateCount=count[end]+1;
                var gap=(width-measured)/width;
                var candidateSlack=slack[end]+gap*gap;
                if(candidateCount>count[start]||(candidateCount==count[start]&&candidateSlack>=slack[start]))continue;
                count[start]=candidateCount;
                slack[start]=candidateSlack;
                following[start]=end;
            }
        }

        if(count[0]==int.MaxValue)return [whole];
        var pages=new List<CapsuleLyricPage>(count[0]);
        for(var start=0;start<boundaries.Count-1;start=following[start])
            pages.Add(new(boundaries[start],Slice(start,following[start])));
        return [..pages];

        string Slice(int start,int end)=>text[boundaries[start]..boundaries[end]].TrimEnd();
    }

    private static List<int> ClauseBoundaries(string text)
    {
        var boundaries=new List<int>{0};
        var enclosed=new Stack<char>();
        for(var position=0;position<text.Length;position++)
        {
            var character=text[position];
            if(enclosed.TryPeek(out var close)&&character==close&&!IsApostrophe(text,position))
            {
                enclosed.Pop();
                if(enclosed.Count==0&&position>0&&ClausePunctuation.Contains(text[position-1])&&
                    !IsEmbeddedPunctuation(text,position-1))
                    AddBoundaryAfter(position);
                continue;
            }
            var opener=Opening.IndexOf(character);
            if(opener>=0&&HasClosingQuote(text,position,Closing[opener]))
            {
                enclosed.Push(Closing[opener]);
                continue;
            }
            if(enclosed.Count!=0||!ClausePunctuation.Contains(character)||IsEmbeddedPunctuation(text,position))continue;
            while(position+1<text.Length&&ClausePunctuation.Contains(text[position+1]))position++;
            AddBoundaryAfter(position);
        }
        boundaries.Add(text.Length);
        return boundaries;

        void AddBoundaryAfter(int position)
        {
            var next=position+1;
            while(next<text.Length&&char.IsWhiteSpace(text[next]))next++;
            if(next<text.Length&&!Closing.Contains(text[next])&&!ClausePunctuation.Contains(text[next]))
                boundaries.Add(next);
        }
    }

    private static bool IsApostrophe(string text,int position)=>
        text[position]=='’'&&position>0&&position+1<text.Length&&
        char.IsLetterOrDigit(text[position-1])&&char.IsLetterOrDigit(text[position+1]);

    private static bool HasClosingQuote(string text,int start,char closing)
    {
        for(var position=text.IndexOf(closing,start+1);position>=0;position=text.IndexOf(closing,position+1))
            if(!IsApostrophe(text,position))return true;
        return false;
    }

    private static bool IsEmbeddedPunctuation(string text,int position)
    {
        var character=text[position];
        if(position==0||position+1>=text.Length)return false;
        if((character is ',' or '.' or ':')&&char.IsDigit(text[position-1])&&char.IsDigit(text[position+1]))return true;
        if(character!='.')return false;
        if(char.IsLetterOrDigit(text[position+1]))return true;
        var start=position-1;
        while(start>=0&&(char.IsLetter(text[start])||text[start]=='.'))start--;
        return position-start==2||Abbreviations.Contains(text[(start+1)..position])||
            text.AsSpan(start+1,position-start-1).Contains('.');
    }

    private static bool CanReadAlone(string phrase)
    {
        var words=0;
        var letters=0;
        var compactLetters=0;
        var inWord=false;
        foreach(var rune in phrase.EnumerateRunes())
        {
            if(rune.Value is >=0x2e80 and <=0x9fff or >=0xac00 and <=0xd7af or
                >=0xf900 and <=0xfaff or >=0x20000 and <=0x323af)
            {
                if(Rune.IsLetter(rune))compactLetters++;
                inWord=false;
            }
            else if(Rune.IsLetterOrDigit(rune))
            {
                letters++;
                if(!inWord)words++;
                inWord=true;
            }
            else if(rune.Value is not ('\'' or '’' or '-')&&Rune.GetUnicodeCategory(rune)!=System.Globalization.UnicodeCategory.NonSpacingMark)
                inWord=false;
        }
        return compactLetters>=4||(words>=2&&letters>=5)||(compactLetters>=2&&words>=1&&letters>=3);
    }

    internal static int IndexAt(IReadOnlyList<CapsuleLyricPage> pages,double index)
    {
        for(var i=1;i<pages.Count;i++)
            if(index<pages[i].Start)return i-1;
        return pages.Count-1;
    }
}
