using System.Text;

namespace LumiBar;

internal sealed partial record LyricMatchScore
{
    private static bool Vocal(LyricLine line)=>double.IsFinite(line.Seconds)&&!string.IsNullOrWhiteSpace(line.Text)&&
        !IsHeader(line)&&!TimedLyrics.IsCredit(line.Text);

    internal static bool ValidTranslation(LyricLine line)=>!string.IsNullOrWhiteSpace(line.Translation)&&
        !TimedLyrics.IsCredit(line.Translation)&&Identity(line.Translation) is {Length:>0} key&&key!=Identity(line.Text);
    internal static bool NeedsTranslation(LyricLine line)=>Vocal(line)&&!ValidTranslation(line);

    private static double TranslationFraction(IEnumerable<LyricLine> lines)
    {
        int total=0,translated=0;
        foreach(var line in lines.Where(Vocal))
        {
            var length=Identity(line.Text).Length;
            total+=length;
            if(ValidTranslation(line))translated+=length;
        }
        return translated/(double)Math.Max(1,total);
    }

    private static (int Text,int Timed) VocalSize(IEnumerable<LyricLine> lines)
    {
        int total=0,timed=0;
        foreach(var line in lines.Where(Vocal))
        {
            var length=Identity(line.Text).Length;
            total+=length;
            if(UsableWordTiming(line))timed+=length;
        }
        return (total,timed);
    }

    // A handful of valid timestamps at the beginning of a long track isn't
    // evidence of full synchronization. Keep short clips and long instrumental
    // passages eligible, discount only the time-dependent parts of the score.
    private static double TimelineCoverage(LyricLine[] timed,double duration)
    {
        if(duration<45)return 1;
        var span=timed[^1].Seconds-timed[0].Seconds;
        return Math.Clamp(span/Math.Min(90,duration*.24),0,1);
    }

    internal static bool UsableWordTiming(LyricLine line)=>WordQuality(line)>0;

    private static double WordQuality(LyricLine line)
    {
        if(line.Words is not {Count:>0} words||!double.IsFinite(line.Seconds))return 0;
        var count=0;
        var previous=double.NegativeInfinity;
        var previousEnd=double.NegativeInfinity;
        var cursor=0;
        foreach(var word in words)
        {
            if(!line.Text.AsSpan(cursor).StartsWith(word.Text.AsSpan(),StringComparison.Ordinal))return 0;
            cursor+=word.Text.Length;
            if(!word.Text.EnumerateRunes().Any(Rune.IsLetterOrDigit))continue;
            if(!double.IsFinite(word.Start)||!double.IsFinite(word.End)||word.End<=word.Start||
                word.Start<line.Seconds-.05||word.Start<=previous||word.Start<previousEnd-.15)return 0;
            previous=word.Start;
            previousEnd=word.End;
            count++;
        }
        if(cursor!=line.Text.Length||count==0)return 0;
        // A single token covering a whole sentence is line timing. Allow a
        // genuine one-word line, punctuation and untimed white space.
        int separated=0,eastAsian=0;
        var inWord=false;
        foreach(var rune in line.Text.EnumerateRunes())
        {
            if(rune.Value is >=0x3040 and <=0x30ff or >=0x3400 and <=0x9fff or >=0xac00 and <=0xd7af or >=0x20000 and <=0x323af)
            {
                eastAsian++;
                inWord=false;
            }
            else if(Rune.IsLetterOrDigit(rune))
            {
                if(!inWord)separated++;
                inWord=true;
            }
            else if(Rune.IsWhiteSpace(rune))inWord=false;
        }
        if(count==1&&separated+eastAsian>1)return 0;
        return Math.Min(1,count/(double)Math.Max(1,separated+(eastAsian+1)/2));
    }
}
