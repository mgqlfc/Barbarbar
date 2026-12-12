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
        if(originals.Count<3||originals.All(line=>!string.IsNullOrWhiteSpace(line.Line.Translation)))return primary.Lines;
        var aligned=new List<(string Source,List<Match> Matches,int Coverage)>();
        foreach(var donor in candidates)
        {
            if(!CanShareRecording(track,primary,donor)||
                !donor.Lines.Any(line=>!string.IsNullOrWhiteSpace(line.Translation)))continue;
            var vocalist=VocalLines(donor.Lines,track.Duration);
            var matches=Align(originals,vocalist,track.Duration).Where(match=>
                Donatable(donor.Lines[match.Donor],primary.Lines,match)).Select(match=>
                new Match(match.Start,match.End,donor.Lines[match.Donor].Translation!,
                    donor.Lines[match.Donor].TranslationSource)).ToList();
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
                if(preserveLineBoundaries&&length>1)continue;
                if(Enumerable.Range(match.Start,length).Any(index=>used[index]))continue;
                Array.Fill(used,true,match.Start,length);
                selected.Add((match,donor.Source));
            }
        return Apply(primary.Lines,selected);
    }

    internal static bool HasWordTimingGaps(LyricLibraryEntry entry)=>
        entry.Lines is {Length:>0 and <=2000} lines&&VocalLines(lines,entry.Duration)
            .Any(row=>!LyricMatchScore.HasWordTiming(row.Line));

    internal static LyricLine[] FillWordTiming(LyricLibraryEntry track,LyricCandidate primary,IEnumerable<LyricCandidate> candidates)
    {
        if(primary.Lines.Length>2000||!SameRecording(track,primary))return primary.Lines;
        var originals=VocalLines(primary.Lines,track.Duration);
        if(originals.Count<3||originals.All(line=>LyricMatchScore.HasWordTiming(line.Line)))return primary.Lines;

        LyricLine[]? repaired=null;
        foreach(var donor in candidates.OrderByDescending(candidate=>candidate.Source==primary.Source))
        {
            if(!CanShareRecording(track,primary,donor)||!donor.Lines.Any(LyricMatchScore.HasWordTiming))continue;
            var matches=Align(originals,VocalLines(donor.Lines,track.Duration),track.Duration);
            foreach(var match in matches.Where(match=>match.Start==match.End))
            {
                var current=(repaired??primary.Lines)[match.Start];
                if(LyricMatchScore.HasWordTiming(current))continue;
                var next=match.Start+1<primary.Lines.Length?primary.Lines[match.Start+1].Seconds:track.Duration;
                if(WithWordTiming(current,donor.Lines[match.Donor],Math.Min(next,track.Duration)) is not {} fixedLine)continue;
                repaired??=primary.Lines.ToArray();
                repaired[match.Start]=fixedLine;
            }
        }
        return repaired??primary.Lines;
    }

    private static LyricLine? WithWordTiming(LyricLine target,LyricLine donor,double nextTime)
    {
        if(donor.Words is not {Count:>0} words||!LyricMatchScore.HasWordTiming(donor)||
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
        return ranges.Count(range=>!string.IsNullOrWhiteSpace(previous[range.Donor].Translation)&&
            Rows(proposed.Lines,range).All(line=>!string.IsNullOrWhiteSpace(line.Translation)))==translated;
    }

    internal static bool AlignsCachedTimeline(LyricLibraryEntry track,LyricLine[] previous,LyricCandidate proposed)=>
        previous.Length<=2000&&proposed.Lines.Length<=2000&&SameRecording(track,proposed)&&
        Align(VocalLines(proposed.Lines,track.Duration),VocalLines(previous,track.Duration),track.Duration,tolerance:2.5).Count>0;

    internal static bool AlignsWordTiming(LyricLibraryEntry track,IReadOnlyList<LyricLine> previous,LyricCandidate proposed)
    {
        if(previous.Count>2000||proposed.Lines.Length>2000||!SameRecording(track,proposed))return false;
        var vocals=VocalLines(proposed.Lines,track.Duration);
        var timed=vocals.Where(item=>LyricMatchScore.HasWordTiming(item.Line)).ToArray();
        if(timed.Length<4||timed.Any(item=>item.Line.VocalEnd>track.Duration+2))return false;
        var earlier=VocalLines(previous,track.Duration);
        var ranges=Align(vocals,earlier,track.Duration,tolerance:2.5);
        var covered=new bool[proposed.Lines.Length];
        foreach(var range in ranges)Array.Fill(covered,true,range.Start,range.End-range.Start+1);
        var matched=timed.Where(item=>covered[item.Index]).ToArray();
        return matched.Select(item=>item.Key).Distinct().Count()>=4&&matched.Length>=timed.Length*.66&&
            matched[^1].Line.Seconds-matched[0].Line.Seconds>=Math.Min(35,track.Duration*.35);
    }

    private static bool Donatable(LyricLine donor,LyricLine[] target,LineRange range)
    {
        if(string.IsNullOrWhiteSpace(donor.Translation)||LyricMatchScore.Identity(donor.Translation)==LyricMatchScore.Identity(donor.Text))
            return false;
        var rows=Rows(target,range);
        return rows.All(line=>string.IsNullOrWhiteSpace(line.Translation))&&
            (range.Start==range.End||CanJoinWordRows(rows));
    }

    private static IEnumerable<LyricLine> Rows(LyricLine[] lines,LineRange range)=>
        Enumerable.Range(range.Start,range.End-range.Start+1).Select(index=>lines[index]);

    private static bool CanJoinWordRows(IEnumerable<LyricLine> rows)
    {
        if(!rows.All(LyricMatchScore.HasWordTiming))return false;
        var starts=rows.SelectMany(line=>line.Words!).Where(word=>double.IsFinite(word.Start)).Select(word=>word.Start).ToArray();
        return !starts.Zip(starts.Skip(1)).Any(pair=>pair.First>pair.Second);
    }

    private static LyricLine[] Apply(LyricLine[] primary,IReadOnlyList<(Match Match,string? Source)> selected)
    {
        if(selected.Count==0)return primary;
        var combined=primary.ToList();
        foreach(var (match,source) in selected.OrderByDescending(item=>item.Match.Start))
        {
            if(match.Start==match.End)
            {
                combined[match.Start]=combined[match.Start] with{Translation=match.Translation,TranslationSource=match.TranslationSource??source};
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

    private static List<LineRange> Align(List<IndexedLine> primary,List<IndexedLine> donor,double duration,double tolerance=AlignmentTolerance)
    {
        var start=0;
        var agreed=0;
        var firstTime=double.PositiveInfinity;
        var lastTime=0d;
        var distinct=new HashSet<string>(StringComparer.Ordinal);
        var additions=new List<LineRange>();
        for(var i=0;i<primary.Count;)
        {
            var line=primary[i];
            while(start<donor.Count&&donor[start].Line.Seconds<line.Line.Seconds-tolerance)start++;
            var joined=new List<string>{line.Key};
            for(var next=i+1;next<primary.Count&&next<=i+2;next++)
            {
                if(primary[next].Index!=primary[next-1].Index+1)break;
                joined.Add(joined[^1]+primary[next].Key);
            }
            var nearest=-1;
            var count=0;
            var distance=double.PositiveInfinity;
            for(var j=start;j<donor.Count;j++)
            {
                var delta=donor[j].Line.Seconds-line.Line.Seconds;
                if(delta>tolerance)break;
                var offset=joined.IndexOf(donor[j].Key);
                if(offset<0||Math.Abs(delta)>=distance)continue;
                if(offset>0&&j+1<donor.Count&&primary[i+offset].Line.Seconds>=donor[j+1].Line.Seconds+tolerance)continue;
                nearest=j;
                count=offset+1;
                distance=Math.Abs(delta);
            }
            if(nearest<0){i++;continue;}
            var found=donor[nearest];
            start=nearest+1;
            agreed+=count;
            distinct.Add(found.Key);
            firstTime=Math.Min(firstTime,line.Line.Seconds);
            lastTime=Math.Max(lastTime,primary[i+count-1].Line.Seconds);
            additions.Add(new(line.Index,primary[i+count-1].Index,found.Index));
            i+=count;
        }
        return distinct.Count>=3&&agreed*5>=primary.Count*3&&lastTime-firstTime>=Math.Min(18,duration*.15)?additions:[];
    }

    private readonly record struct IndexedLine(int Index,LyricLine Line,string Key);
    private readonly record struct LineRange(int Start,int End,int Donor);
    private readonly record struct Match(int Start,int End,string Translation,string? TranslationSource);
}
