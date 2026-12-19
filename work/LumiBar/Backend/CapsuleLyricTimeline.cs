using System.Text.RegularExpressions;

namespace LumiBar;

internal readonly record struct CapsuleLyricSweep(int Start,int End,double Fraction);
// Shared by the preview and live rows. Fractions use actual note times,
// independently of the player's speed and the current display scale.
internal sealed class CapsuleWordClock
{
    internal readonly record struct Token(int Start,int End,double StartsAt,double EndsAt);
    private readonly Token[] _tokens;
    private readonly double _begin,_length;
    internal CapsuleWordClock(Token[] tokens,double begin,double end)
    {
        _tokens=tokens;_begin=begin;_length=end-begin;
    }

    internal double At(int offset,int length)
    {
        if(offset<=0)return 0;
        if(offset>=length)return 1;
        int lo=0,hi=_tokens.Length;
        while(lo<hi)
        {
            var mid=(lo+hi)/2;
            if(_tokens[mid].End<=offset)lo=mid+1;
            else hi=mid;
        }
        if(lo==_tokens.Length)return 1;
        var token=_tokens[lo];
        var within=Math.Clamp((offset-token.Start)/(double)(token.End-token.Start),0,1);
        return Math.Clamp((token.StartsAt+within*(token.EndsAt-token.StartsAt)-_begin)/_length,0,1);
    }
}

internal readonly record struct CapsuleLyricFrame(int Index,string Original,string Secondary,bool IsTranslation,
    CapsuleLyricSweep? Sweep,double? Countdown,bool IsIntro,double LineProgress,int PageIndex=0,
    int? TranslationGroup=null,double? TranslationProgress=null,double LineSeconds=0,double TranslationSeconds=0,
    int[]? Pauses=null,bool SharedTranslation=false,double NextSeconds=0,int[]? NextPauses=null,double? ClauseProgress=null,
    CapsuleWordClock? WordClock=null,CapsuleWordClock? NextWordClock=null);

internal sealed class CapsuleLyricTimeline
{
    private const double MinimumTitleSweepSeconds=2;
    private const double TimestampTolerance=1e-9;
    private sealed record PreparedLine(string Text,CapsuleWordClock.Token[] Words,int[]? Pauses=null,
        double? ClauseStart=null,CapsuleWordClock? Clock=null);
    private readonly record struct VocalRange(double Start,double? End);
    private sealed record TranslationSection(int First,int Last,string Text);
    private readonly LyricLine[] _lines;
    private readonly LyricCue[] _cues;
    private readonly PreparedLine?[] _prepared;
    private readonly VocalRange[] _vocals;
    private readonly TranslationSection?[] _translations;

    internal CapsuleLyricTimeline(IReadOnlyList<LyricLine> lines,string? title=null,string? artist=null,string? album=null)
    {
        var ordered=lines.Where(line=>double.IsFinite(line.Seconds)&&!string.IsNullOrWhiteSpace(line.Text))
            .OrderBy(line=>line.Seconds).ToArray();
        _lines=SkipLeadingMetadata(ordered,title,artist,album).Where(line=>!IsCreditOrTag(MetadataText(line.Text))).ToArray();
        _cues=TimedLyrics.Cues(_lines).Where(cue=>cue.VocalEnd.HasValue).ToArray();
        _prepared=new PreparedLine?[_lines.Length];
        _vocals=_lines.Select((line,index)=>VocalTimes(line,index+1<_lines.Length
            ?_lines[index+1].Seconds:double.PositiveInfinity)).ToArray();
        _translations=TranslationSections();
    }

    private static VocalRange VocalTimes(LyricLine line,double nextStart)
    {
        var start=line.Seconds;
        double? firstWord=null,lastWordEnd=null;
        if(line.Words is {} words)
            foreach(var word in words)
            {
                // A small difference is normal. Ignore word times from
                // outside this line's span or synthetic untimed tokens.
                if(!double.IsFinite(word.Start)||!double.IsFinite(word.End)||word.End<=word.Start||
                    word.Start<line.Seconds-.05||word.Start>=nextStart||string.IsNullOrWhiteSpace(word.Text))continue;
                firstWord=firstWord is {} first?Math.Min(first,word.Start):word.Start;
                lastWordEnd=lastWordEnd is {} last?Math.Max(last,word.End):word.End;
            }
        if(firstWord is {} vocalStart)start=vocalStart;
        double? ValidEnd(double? candidate)=>candidate is {} end&&double.IsFinite(end)&&end>start
            ?Math.Min(end,nextStart):null;
        return new(start,ValidEnd(line.VocalEnd)??ValidEnd(lastWordEnd)??ValidEnd(line.ParagraphEnd));
    }

    private TranslationSection?[] TranslationSections()
    {
        var sections=new TranslationSection?[_lines.Length];
        var resumes=_cues.Select(cue=>cue.NextIndex).ToHashSet();
        for(var i=0;i<_lines.Length;i++)
        {
            if(_lines[i].Translation is not { } raw)continue;
            var text=OneLine(raw).Trim();
            if(text.Length==0)continue;
            var first=i;
            while(i+1<_lines.Length&&_lines[i+1].Translation is {} next&&
                StringComparer.Ordinal.Equals(text,OneLine(next).Trim())&&
                StringComparer.OrdinalIgnoreCase.Equals(Source(_lines[i]),Source(_lines[i+1]))&&
                !resumes.Contains(i+1)&&!(_vocals[i].End is {} end&&_vocals[i+1].Start-end>=4))
                i++;
            Array.Fill(sections,new TranslationSection(first,i,text),first,i-first+1);
        }
        return sections;

        static string Source(LyricLine line)=>line.TranslationSource?.Trim()??"";
    }

    private double TranslationDuration(TranslationSection section,double duration)
    {
        var start=_vocals[section.First].Start;
        var last=_vocals[section.Last];
        var next=section.Last+1<_lines.Length?_lines[section.Last+1].Seconds:duration;
        var end=last.End??(double.IsFinite(next)&&next>last.Start?next:last.Start+5);
        if(double.IsFinite(duration)&&duration>start)end=Math.Min(end,duration);
        return Math.Max(0,end-start);
    }

    internal bool HasVocals=>_vocals.Length!=0;

    internal static double? SongProgress(double position,double duration,bool verified,bool matching,bool video)
    {
        if(!verified||matching||video||!double.IsFinite(position)||!double.IsFinite(duration)||duration<=0||position<0)return null;
        return Math.Clamp(position/duration,0,1);
    }

    internal double? IntroProgress(double position,double offset,double duration)
    {
        if(!HasVocals||!double.IsFinite(position)||!double.IsFinite(offset))return null;
        var end=_vocals[0].Start-offset;
        if(!double.IsFinite(end)||end-MinimumTitleSweepSeconds<=TimestampTolerance||
            position>=end||double.IsFinite(duration)&&duration>0&&end>=duration)return null;
        return Math.Clamp(position/end,0,1);
    }

    internal CapsuleLyricFrame? Read(double position,double offset,double duration)
    {
        if(_lines.Length==0||!double.IsFinite(position)||!double.IsFinite(offset))return null;
        var elapsed=Math.Max(0,position);
        var clock=elapsed+offset;
        if(!double.IsFinite(clock))return null;
        var firstVocalStart=_vocals[0].Start;
        if(clock<firstVocalStart)
        {
            var end=firstVocalStart-offset;
            if(!double.IsFinite(end)||end<=0||double.IsFinite(duration)&&duration>0&&end>=duration)return null;
            var sweep=IntroProgress(elapsed,offset,duration);
            return Frame(0,clock,duration,sweep,true);
        }

        foreach(var cue in _cues)
        {
            if(cue.NextStart<=clock)continue;
            if(cue.Progress(position,offset,duration) is {} progress)
                return Frame(cue.NextIndex,clock,duration,progress,false);
            break;
        }

        return Frame(Math.Max(0,Lrc.Active(_lines,clock)),clock,duration,null,false);
    }

    private static readonly Regex HeaderTag=new(
        @"^(?:\s*\[(?:ti|ar|al|au|by|offset|length|re|ve|id|language|tool):[^\]\r\n]*\])+$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex HeaderRole=new(
        @"^(?:作[词詞曲](?:人)?|(?:词曲|詞曲)(?:作者)?|作词作曲|作詞作曲|填[词詞]|編曲|编曲|制作人|製作人|演唱者?|词作者|詞作者|曲作者|吉他|貝斯|贝斯|鼓|钢琴|鋼琴|弦乐|弦樂|录音室|錄音室|出品|发行公司|發行公司|统筹|統籌|监制|監製|copyright|composer|lyricist|songwriter|writer|arranger|producer|guitar|bass|drums|piano|strings|engineer|performed by|music by|lyrics by|written by|composed by|produced by)\s*[:：]",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex HeaderLabel=new(
        @"^(?:歌名|歌曲(?:名[称稱]|信息|資訊)?|標題|标题|歌手|艺人|藝人|专辑名?|專輯名?|发行|發行|title|song(?:\s+title)?|artist|album)\s*[:：]",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex HeaderByline=new(
        @"^(?:words and music|lyrics|music|composed|written|performed|produced)\s+by\s+(?<author>\S.*)$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex MetadataSeparator=new(@"^\s*(?:-|–|—|·|\||／)\s*$");
    private static readonly Regex MetadataSpace=new(@"\s+");

    private static bool IsCreditOrTag(string text)=>TimedLyrics.IsCredit(text)||HeaderTag.IsMatch(text)||
        HeaderRole.IsMatch(text);

    private static IEnumerable<LyricLine> SkipLeadingMetadata(
        LyricLine[] ordered,string? title,string? artist,string? album)
    {
        // LRC parsing joins multiple texts with the same timestamp. Inspect
        // those pieces only for the preamble, then keep the rest of the line
        // together with its original timestamp and translation.
        var fragments=ordered.SelectMany((line,index)=>
            line.Words is {Count:>0}||!line.Text.Contains('\n')
                ?new[]{(Index:index,Line:line)}
                :line.Text.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
                    .Select(text=>(Index:index,Line:line with{Text=text}))).ToArray();
        var first=LeadingMetadataCount(fragments.Select(fragment=>fragment.Line).ToArray(),title,artist,album);
        if(first==fragments.Length)return [];
        var index=fragments[first].Index;
        if(first==0||fragments[first-1].Index!=index)return ordered.Skip(index);
        var remaining=string.Join("\n",fragments.Skip(first).TakeWhile(fragment=>fragment.Index==index)
            .Select(fragment=>fragment.Line.Text));
        return ordered.Skip(index+1).Prepend(ordered[index] with{Text=remaining});
    }

    private static int LeadingMetadataCount(LyricLine[] lines,string? title,string? artist,string? album)
    {
        var known=new[]{MetadataText(title),MetadataText(artist),MetadataText(album)};
        var identities=lines.Select(line=>MetadataText(line.Text)).ToArray();
        int Identity(int index)=>identities[index].Length>0?Array.IndexOf(known,identities[index]):-1;
        bool HasVocalEvidence(int index)=>!string.IsNullOrWhiteSpace(lines[index].Translation)||
            lines[index].Words?.Any(word=>double.IsFinite(word.Start)&&double.IsFinite(word.End)&&
                word.End>word.Start&&!string.IsNullOrWhiteSpace(word.Text))==true;
        bool CloseToCredit(int index,int other)=>other>=0&&other<lines.Length&&
            Math.Abs(lines[index].Seconds-lines[other].Seconds)<=2&&IsCreditOrTag(identities[other]);
        bool IsLabeled(int index)
        {
            var text=identities[index];
            if(IsCreditOrTag(text))return true;
            if(HasVocalEvidence(index))return false;
            if(HeaderLabel.IsMatch(text))return true;
            var byline=HeaderByline.Match(text);
            return byline.Success&&(known[1].Length>0&&MetadataText(byline.Groups["author"].Value)==known[1]||
                CloseToCredit(index,index-1)||CloseToCredit(index,index+1));
        }
        bool PairedTitleArtist(int index)
        {
            if(known[0].Length==0||known[1].Length==0)return false;
            var value=identities[index];
            bool Matches(string left,string right)=>value.Length>left.Length+right.Length&&
                value.StartsWith(left,StringComparison.Ordinal)&&value.EndsWith(right,StringComparison.Ordinal)&&
                MetadataSeparator.IsMatch(value[left.Length..^right.Length]);
            return Matches(known[0],known[1])||Matches(known[1],known[0]);
        }

        for(var i=0;i<lines.Length;i++)
        {
            if(IsLabeled(i))continue;
            if(HasVocalEvidence(i))return i;
            if(PairedTitleArtist(i))continue;
            var kind=Identity(i);
            if(kind<0)return i;

            // A bare title can be an actual first lyric. Require another
            // metadata field next to it, or an immediately following credit
            // for a leading title printed right at the start of the file.
            var previousKind=i>0?Identity(i-1):-1;
            var nextKind=i+1<lines.Length?Identity(i+1):-1;
            var previousSupports=previousKind>=0&&previousKind!=kind&&!HasVocalEvidence(i-1)&&
                lines[i].Seconds-lines[i-1].Seconds<=2;
            var nextSupports=nextKind>=0&&nextKind!=kind&&!HasVocalEvidence(i+1)&&
                lines[i+1].Seconds-lines[i].Seconds<=2;
            var earlyTitleCredit=kind==0&&lines[i].Seconds<=.25&&i+1<lines.Length&&IsLabeled(i+1)&&
                lines[i+1].Seconds-lines[i].Seconds<=5;
            if(!previousSupports&&!nextSupports&&!earlyTitleCredit)return i;
        }
        return lines.Length;
    }

    private static string MetadataText(string? value)=>MetadataSpace.Replace(
        (value??"").Trim().Trim('\ufeff','\u200b','《','》','“','”','"').Trim()," ").ToLowerInvariant();

    private CapsuleLyricFrame Frame(int index,double clock,double duration,double? countdown,bool intro)
    {
        var line=_lines[index];
        var prepared=_prepared[index]??=Prepare(line,_vocals[index]);
        var translation=_translations[index];
        var secondary=translation?.Text??
            (index+1<_lines.Length?(_prepared[index+1]??=Prepare(_lines[index+1],_vocals[index+1])).Text:"");
        CapsuleLyricSweep? sweep=null;
        if(countdown!=null||clock<(index==0?_vocals[0].Start:line.Seconds))
            sweep=new(0,0,0);
        else if(prepared.Words.Length>0)
        {
            var words=prepared.Words;
            int lo=0,hi=words.Length;
            while(lo<hi)
            {
                var mid=lo+(hi-lo)/2;
                if(words[mid].StartsAt<=clock)lo=mid+1;
                else hi=mid;
            }
            if(lo==0)sweep=new(0,0,0);
            else
            {
                var word=words[lo-1];
                sweep=new(word.Start,word.End,Math.Clamp((clock-word.StartsAt)/(word.EndsAt-word.StartsAt),0,1));
            }
        }
        var nextStart=index+1<_lines.Length?_lines[index+1].Seconds:duration;
        if(!double.IsFinite(nextStart)||nextStart<=line.Seconds)nextStart=line.Seconds+5;
        var start=_vocals[index].Start;
        var end=Math.Min(_vocals[index].End??nextStart,nextStart);
        if(duration>start&&double.IsFinite(duration))end=Math.Min(end,duration);
        var seconds=Math.Max(.001,end-start);
        var lineProgress=countdown.HasValue?0:Math.Clamp((clock-start)/seconds,0,1);
        var translationSeconds=translation==null?0:TranslationDuration(translation,duration);
        double? translationProgress=translation==null?null:countdown.HasValue||translationSeconds<=0?0:
            Math.Clamp((clock-_vocals[translation.First].Start)/translationSeconds,0,1);
        var previewSeconds=0d;
        if(translation==null&&index+1<_lines.Length)
        {
            var next=_vocals[index+1];
            var until=next.End??(index+2<_lines.Length?_lines[index+2].Seconds:duration);
            previewSeconds=double.IsFinite(until)&&until>next.Start?until-next.Start:5;
        }
        return new(index,prepared.Text,secondary,translation!=null,sweep,countdown,intro,lineProgress,
            TranslationGroup:translation?.First,TranslationProgress:translationProgress,
            LineSeconds:seconds,TranslationSeconds:translationSeconds,
            Pauses:prepared.Pauses,SharedTranslation:translation!=null&&translation.First!=translation.Last,
            NextSeconds:previewSeconds,NextPauses:previewSeconds>0?_prepared[index+1]?.Pauses:null,
            ClauseProgress:prepared.ClauseStart is {} cut?Math.Clamp((cut-start)/seconds,0,1):null,
            WordClock:prepared.Clock,NextWordClock:previewSeconds>0?_prepared[index+1]?.Clock:null);
    }

    private static PreparedLine Prepare(LyricLine line,VocalRange vocal)
    {
        var display=OneLine(line.Text).Trim();
        if(line.Words is not {Count:>0} source)return new(display,[]);
        var tokens=source.Select(word=>OneLine(word.Text)).ToArray();
        var combined=string.Concat(tokens);
        if(!StringComparer.Ordinal.Equals(display,combined.Trim()))return new(display,[]);
        var leading=combined.Length-combined.TrimStart().Length;
        var words=new List<CapsuleWordClock.Token>(tokens.Length);
        var cursor=-leading;
        for(var i=0;i<tokens.Length;i++)
        {
            var token=tokens[i];
            var word=source[i];
            var start=Math.Max(0,cursor);
            cursor+=token.Length;
            var end=Math.Min(display.Length,cursor);
            while(start<end&&char.IsWhiteSpace(display[start]))start++;
            if(end<=start||!double.IsFinite(word.Start)||
                !double.IsFinite(word.End)||word.End<=word.Start)continue;
            if(words.Count>0&&word.Start<words[^1].StartsAt)return new(display,[]);
            words.Add(new(start,end,word.Start,word.End));
        }
        var pauses=words.Zip(words.Skip(1)).Where(pair=>pair.Second.StartsAt-pair.First.EndsAt>=.20)
            .Select(pair=>pair.Second.Start).ToArray();
        var clause=CapsuleLyricPages.ClauseBreak(display);
        var cut=clause>0?words.FindIndex(w=>w.Start>=clause):-1;
        var tokensByTime=words.ToArray();
        var clock=tokensByTime.Length>0&&vocal.End is {} until&&until>vocal.Start?
            new CapsuleWordClock(tokensByTime,vocal.Start,until):null;
        return new(display,tokensByTime,pauses.Length==0?null:pauses,cut>0?words[cut].StartsAt:null,clock);
    }

    private static string OneLine(string text)=>text.Replace('\r',' ').Replace('\n',' ').Replace('\t',' ');
}
