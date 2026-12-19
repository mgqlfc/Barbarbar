namespace LumiBar;

internal static class LyricTranslation
{
    private const double AlignmentTolerance=1.2;

    internal static bool Eligible(LyricLibraryEntry entry)=>
        entry is {HasLyrics:true,Locked:false,ManualSource:false,Instrumental:false,Deleted:false}&&
        entry.Source is { } source&&(entry.AutomaticMatchingRestored||OnlineLyricCatalog.SourceName(source)!=null);

    internal static LyricLine[] Fill(LyricLibraryEntry track,LyricCandidate primary,IEnumerable<LyricCandidate> candidates,bool preserveLineBoundaries=false)
    {
        if(!SameRecording(track,primary)||primary.Lines.Length>2000)return primary.Lines;
        var originals=VocalLines(primary.Lines,track.Duration);
        if(originals.Count<3||originals.All(line=>LyricMatchScore.ValidTranslation(line.Line)))return primary.Lines;
        var aligned=new List<(string Source,List<Match> Matches,int Coverage)>();
        foreach(var donor in candidates)
        {
            if(!CanShareRecording(track,primary,donor)||
                !donor.Lines.Any(LyricMatchScore.ValidTranslation))continue;
            var vocalist=VocalLines(donor.Lines,track.Duration);
            var matches=new List<Match>();
            var ranges=Align(originals,vocalist,track.Duration);
            // Only an already proven recording can bridge a few larger local
            // clock differences. Keep all strict anchors, including repeats.
            if(ranges.Count>0&&ranges.Count<Math.Min(originals.Count,vocalist.Count))
            {
                var extended=Align(originals,vocalist,track.Duration,tolerance:2.5);
                if(extended.Count>ranges.Count&&ranges.All(extended.ToHashSet().Contains))ranges=extended;
            }
            foreach(var range in ranges)
                if(TranslationFor(donor,primary.Lines,range) is {} match)matches.Add(match);
            if(matches.Count>0)aligned.Add((donor.Source,matches,matches.Sum(match=>match.End-match.Start+1)));
        }
        if(aligned.Count==0)return primary.Lines;
        var selected=new List<(Match Match,string? Source)>();
        var used=new bool[primary.Lines.Length];
        // Each donor must pass the complete recording alignment independently.
        // Fill remaining gaps from the next donor without taking over existing rows.
        foreach(var donor in aligned.OrderByDescending(item=>item.Source==primary.Source).ThenByDescending(item=>item.Coverage))
            foreach(var match in donor.Matches)
            {
                var length=match.End-match.Start+1;
                if(Enumerable.Range(match.Start,length).Any(index=>used[index]))continue;
                Array.Fill(used,true,match.Start,length);
                selected.Add((match,donor.Source));
            }
        return Apply(primary.Lines,selected,preserveLineBoundaries);
    }

    internal static bool HasWordTimingGaps(LyricLibraryEntry entry)=>
        entry.Lines is {Length:>0 and <=2000} lines&&VocalLines(lines,entry.Duration)
            .Any(row=>!LyricMatchScore.UsableWordTiming(row.Line));

    internal static LyricLine[] FillWordTiming(LyricLibraryEntry track,LyricCandidate primary,IEnumerable<LyricCandidate> candidates)
    {
        if(primary.Lines.Length>2000||!SameRecording(track,primary))return primary.Lines;
        var originals=VocalLines(primary.Lines,track.Duration);
        if(originals.Count<3||originals.All(line=>LyricMatchScore.UsableWordTiming(line.Line)))return primary.Lines;

        LyricLine[]? repaired=null;
        foreach(var donor in candidates.OrderByDescending(candidate=>candidate.Source==primary.Source))
        {
            if(!CanShareRecording(track,primary,donor)||!donor.Lines.Any(LyricMatchScore.HasWordTiming))continue;
            var matches=Align(originals,VocalLines(donor.Lines,track.Duration),track.Duration);
            foreach(var match in matches.Where(match=>match.Start==match.End&&match.Donor==match.DonorEnd))
            {
                var current=(repaired??primary.Lines)[match.Start];
                if(LyricMatchScore.UsableWordTiming(current))continue;
                var next=match.Start+1<primary.Lines.Length?primary.Lines[match.Start+1].Seconds:track.Duration;
                if(WithWordTiming(current,donor.Lines[match.Donor],Math.Min(next,track.Duration)) is not {} fixedLine)continue;
                repaired??=primary.Lines.ToArray();
                repaired[match.Start]=fixedLine;
            }
        }
        return repaired??primary.Lines;
    }

    internal static LyricLine? WithWordTiming(LyricLine target,LyricLine donor,double nextTime)
    {
        if(donor.Words is not {Count:>0} words||!LyricMatchScore.UsableWordTiming(donor)||
            !string.Equals(target.Text,string.Concat(words.Select(word=>word.Text)),StringComparison.Ordinal))return null;
        var shift=target.Seconds-donor.Seconds;
        var starts=words.Where(word=>double.IsFinite(word.Start)).Select(word=>word.Start+shift).ToArray();
        var end=words.Where(word=>double.IsFinite(word.End)).Max(word=>word.End)+shift;
        if(starts.Any(start=>start<target.Seconds-.05)||starts.Zip(starts.Skip(1)).Any(pair=>pair.First>pair.Second)||
            end>nextTime+.15)return null;
        var transferred=words.Select(word=>word with{Start=word.Start+shift,End=word.End+shift}).ToArray();
        return target with{Words=transferred,VocalEnd=end};
    }

    private static bool CanShareRecording(LyricLibraryEntry track,LyricCandidate primary,LyricCandidate donor)=>
        !track.Excludes(donor)&&!ReferenceEquals(primary.Lines,donor.Lines)&&donor.Lines.Length<=2000&&SameRecording(track,donor)&&
        (donor.Source!=primary.Source||donor.CatalogId==null||primary.CatalogId==null||donor.CatalogId==primary.CatalogId);

    internal static bool HasTranslationCoverage(LyricLibraryEntry track,LyricLine[] previous,LyricCandidate proposed)
    {
        if(!SameRecording(track,proposed))return false;
        var translated=previous.Count(line=>!string.IsNullOrWhiteSpace(line.Translation));
        var ranges=Align(VocalLines(proposed.Lines,track.Duration),VocalLines(previous,track.Duration),track.Duration,tolerance:2.5);
        return ranges.Where(range=>Rows(proposed.Lines,range).All(line=>!string.IsNullOrWhiteSpace(line.Translation)))
            .Sum(range=>Enumerable.Range(range.Donor,range.DonorEnd-range.Donor+1)
                .Count(i=>!string.IsNullOrWhiteSpace(previous[i].Translation)))==translated;
    }

    internal static bool AlignsCachedTimeline(LyricLibraryEntry track,LyricLine[] previous,LyricCandidate proposed)
    {
        if(previous.Length>2000||proposed.Lines.Length>2000||!SameRecording(track,proposed))return false;
        var current=VocalLines(previous,track.Duration);
        var next=VocalLines(proposed.Lines,track.Duration);
        var aligned=Align(next,current,track.Duration,tolerance:2.5);
        if(aligned.Count==0)return false;
        // Treat the matched phrases as anchors. Changes in wording between
        // them are fine, but a missing verse or ending is never an upgrade.
        int oldIndex=0,newIndex=0;
        foreach(var range in aligned)
        {
            if(!KeepsPassage(range.Donor,range.Start))return false;
            while(oldIndex<current.Count&&current[oldIndex].Index<=range.DonorEnd)oldIndex++;
            while(newIndex<next.Count&&next[newIndex].Index<=range.End)newIndex++;
        }
        return KeepsPassage(previous.Length,proposed.Lines.Length);

        bool KeepsPassage(int oldEnd,int newEnd)
        {
            if(oldIndex>=current.Count||current[oldIndex].Index>=oldEnd)return true;
            if(newIndex>=next.Count||next[newIndex].Index>=newEnd||
                Math.Abs(current[oldIndex].Line.Seconds-next[newIndex].Line.Seconds)>2.5)return false;
            int before=0,after=0;
            for(var i=oldIndex;i<current.Count&&current[i].Index<oldEnd;i++)before+=current[i].Key.Length;
            for(var i=newIndex;i<next.Count&&next[i].Index<newEnd;i++)after+=next[i].Key.Length;
            return after>=before*.65;
        }
    }

    internal static bool AlignsWordTiming(LyricLibraryEntry track,IReadOnlyList<LyricLine> previous,LyricCandidate proposed)
    {
        if(previous.Count>2000||proposed.Lines.Length>2000||!SameRecording(track,proposed))return false;
        var vocals=VocalLines(proposed.Lines,track.Duration);
        var timed=vocals.Where(item=>LyricMatchScore.UsableWordTiming(item.Line)).ToArray();
        if(timed.Length<4||timed.Any(item=>item.Line.VocalEnd>track.Duration+2))return false;
        var earlier=VocalLines(previous,track.Duration);
        var ranges=Align(vocals,earlier,track.Duration,tolerance:2.5);
        var covered=new bool[proposed.Lines.Length];
        foreach(var range in ranges)Array.Fill(covered,true,range.Start,range.End-range.Start+1);
        var matched=timed.Where(item=>covered[item.Index]).ToArray();
        return matched.Select(item=>item.Key).Distinct().Count()>=4&&matched.Length>=timed.Length*.66&&
            matched[^1].Line.Seconds-matched[0].Line.Seconds>=Math.Min(35,track.Duration*.35);
    }

    private static Match? TranslationFor(LyricCandidate donor,LyricLine[] target,LineRange range)
    {
        var rows=Rows(target,range);
        if(rows.Any(LyricMatchScore.ValidTranslation))return null;
        if(range.Start!=range.End&&rows.All(LyricMatchScore.UsableWordTiming)&&!CanJoinWordRows(rows))return null;
        var texts=new List<string>();
        string? source=null;
        for(var i=range.Donor;i<=range.DonorEnd;i++)
        {
            var line=donor.Lines[i];
            var text=line.Translation?.Trim();
            if(string.IsNullOrEmpty(text)||TimedLyrics.IsCredit(text)||
                LyricMatchScore.Identity(text) is not {Length:>0} key||key==LyricMatchScore.Identity(line.Text))return null;
            var name=line.TranslationSource??donor.Source;
            if(source!=null&&name!=source)return null;
            source=name;
            if(texts.Count==0||texts[^1]!=text)texts.Add(text);
        }
        return new(range.Start,range.End,string.Join(" ",texts),source);
    }

    private static IEnumerable<LyricLine> Rows(LyricLine[] lines,LineRange range)=>
        Enumerable.Range(range.Start,range.End-range.Start+1).Select(index=>lines[index]);

    private static bool CanJoinWordRows(IEnumerable<LyricLine> rows)
    {
        if(!rows.All(LyricMatchScore.HasWordTiming))return false;
        var starts=rows.SelectMany(line=>line.Words!).Where(word=>double.IsFinite(word.Start)).Select(word=>word.Start).ToArray();
        return !starts.Zip(starts.Skip(1)).Any(pair=>pair.First>pair.Second);
    }

    private static LyricLine[] Apply(LyricLine[] primary,IReadOnlyList<(Match Match,string? Source)> selected,bool preserveLineBoundaries)
    {
        if(selected.Count==0)return primary;
        var combined=primary.ToList();
        foreach(var (match,source) in selected.OrderByDescending(item=>item.Match.Start))
        {
            if(match.Start==match.End||preserveLineBoundaries||
                !Enumerable.Range(match.Start,match.End-match.Start+1).All(i=>LyricMatchScore.UsableWordTiming(primary[i])))
            {
                // The capsule treats adjacent identical translations as one
                // shared section. Never join or retime an existing cache here.
                for(var i=match.Start;i<=match.End;i++)
                    combined[i]=combined[i] with{Translation=match.Translation,TranslationSource=match.TranslationSource??source};
                continue;
            }
            var lines=combined.GetRange(match.Start,match.End-match.Start+1);
            var words=new List<LyricWord>();
            foreach(var line in lines)
            {
                if(words.Count>0&&NeedsSpace(words[^1].Text,line.Words![0].Text))
                    words.Add(new(double.NaN,double.NaN," "));
                words.AddRange(line.Words!);
            }
            var first=lines[0];
            var last=lines[^1];
            combined[match.Start]=first with{Text=string.Concat(words.Select(word=>word.Text)),Words=words,
                VocalEnd=lines.Max(line=>line.VocalEnd??line.Words!.Where(word=>double.IsFinite(word.End)).Max(word=>word.End)),
                ParagraphEnd=last.ParagraphEnd,Translation=match.Translation,TranslationSource=match.TranslationSource??source};
            combined.RemoveRange(match.Start+1,match.End-match.Start);
        }
        return [..combined];
    }

    private static bool NeedsSpace(string left,string right)=>left.Length>0&&right.Length>0&&
        !char.IsWhiteSpace(left[^1])&&!char.IsWhiteSpace(right[0])&&!char.IsPunctuation(right[0])&&
        !(IsCjk(left[^1])&&IsCjk(right[0]));

    private static bool IsCjk(char value)=>value is >= '\u3040' and <= '\u30ff' or >= '\u3400' and <= '\u9fff';

    private static bool SameRecording(LyricLibraryEntry track,LyricCandidate candidate)
    {
        if(!double.IsFinite(track.Duration)||track.Duration<=0||!LyricMatchScore.SameVersion(track,candidate)||
            LyricMatchScore.CreditConflict(track,candidate)||
            !LyricMatchScore.SameTitle(track.Title,candidate.Title,candidate.TitleAliases)||
            !LyricMatchScore.SameArtist(track.Artist,candidate.Artist,candidate.ArtistAliases))return false;
        return candidate.Duration is {} duration&&double.IsFinite(duration)&&duration>0?
            Math.Abs(track.Duration-duration)<=3:
            LyricMatchScore.LinesFitDuration(candidate.Lines,track.Duration,requireCoverage:true);
    }

    private static List<IndexedLine> VocalLines(IReadOnlyList<LyricLine> lines,double duration)
    {
        var first=TimedLyrics.Cues(lines).FirstOrDefault();
        var result=new List<IndexedLine>();
        for(var index=first.NextIndex;index<lines.Count;index++)
        {
            var line=lines[index];
            if(double.IsFinite(line.Seconds)&&line.Seconds>=0&&line.Seconds<=duration+2&&
                LyricMatchScore.Identity(line.Text) is {Length:>0} key&&!LyricMatchScore.IsHeader(line)&&!TimedLyrics.IsCredit(line.Text))
                result.Add(new(index,line,key));
        }
        return result;
    }

    // Match contiguous phrases in both directions. Never infer a translation
    // from the clock alone, skip a credit, or reuse an earlier chorus.
    private static List<LineRange> Align(List<IndexedLine> primary,List<IndexedLine> donor,double duration,double tolerance=AlignmentTolerance)
    {
        if(primary.Count<3||donor.Count<3||!Ordered(primary)||!Ordered(donor))return [];
        var start=0;
        int agreed=0,donorAgreed=0;
        var distinct=new HashSet<string>(StringComparer.Ordinal);
        var additions=new List<LineRange>();
        var firstTime=double.PositiveInfinity;
        var lastTime=0d;
        for(var i=0;i<primary.Count;)
        {
            var line=primary[i];
            while(start<donor.Count&&donor[start].Line.Seconds<line.Line.Seconds-tolerance)start++;
            int nearest=-1,end=i,donorEnd=-1;
            var distance=double.PositiveInfinity;
            var ambiguous=false;
            var identity="";
            for(var j=start;j<donor.Count&&j<start+16;j++)
            {
                var delta=Math.Abs(donor[j].Line.Seconds-line.Line.Seconds);
                if(delta>tolerance)break;
                if(delta>distance)continue;
                // Grow only the shorter side. Stop at the first complete
                // equality, so two matching lines never turn into one.
                var a=i;var b=j;
                var left=line.Key;var right=donor[j].Key;
                while(left.Length!=right.Length)
                {
                    if(left.Length<right.Length)
                    {
                        if(!CanExtend(primary,i,a))break;
                        left+=primary[++a].Key;
                    }
                    else
                    {
                        if(!CanExtend(donor,j,b))break;
                        right+=donor[++b].Key;
                    }
                }
                if(left!=right)continue;
                if(a>i&&b+1<donor.Count&&primary[a].Line.Seconds>=donor[b+1].Line.Seconds+tolerance||
                   b>j&&a+1<primary.Count&&donor[b].Line.Seconds>=primary[a+1].Line.Seconds+tolerance)continue;
                if(Math.Abs(delta-distance)<.001){ambiguous=true;continue;}
                nearest=j;end=a;donorEnd=b;distance=delta;identity=left;ambiguous=false;
            }
            if(nearest<0||ambiguous){i++;continue;}
            start=donorEnd+1;
            agreed+=end-i+1;
            donorAgreed+=donorEnd-nearest+1;
            distinct.Add(identity);
            firstTime=Math.Min(firstTime,line.Line.Seconds);
            lastTime=primary[end].Line.Seconds;
            additions.Add(new(line.Index,primary[end].Index,donor[nearest].Index,donor[donorEnd].Index));
            i=end+1;
        }
        return distinct.Count>=3&&agreed*5>=primary.Count*3&&donorAgreed*5>=donor.Count*3&&
            lastTime-firstTime>=Math.Min(18,duration*.15)?additions:[];

        static bool Ordered(List<IndexedLine> lines)
        {
            for(var k=1;k<lines.Count;k++)if(lines[k].Line.Seconds<lines[k-1].Line.Seconds)return false;
            return true;
        }
        static bool CanExtend(List<IndexedLine> lines,int first,int last)=>
            last-first<2&&last+1<lines.Count&&lines[last+1].Index==lines[last].Index+1&&
            lines[last+1].Line.Seconds>lines[last].Line.Seconds&&lines[last+1].Line.Seconds-lines[first].Line.Seconds<=10&&
            lines[last+1].Line.Seconds-(lines[last].Line.VocalEnd??lines[last].Line.ParagraphEnd??lines[last].Line.Seconds)<5;
    }

    private readonly record struct IndexedLine(int Index,LyricLine Line,string Key);
    private readonly record struct LineRange(int Start,int End,int Donor,int DonorEnd);
    private readonly record struct Match(int Start,int End,string Translation,string? TranslationSource);
}
