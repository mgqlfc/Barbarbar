using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LumiBar;

internal readonly record struct LyricSearchTerms(string? Title,string? Artist,string? Keywords=null)
{
    internal bool HasFields=>!string.IsNullOrWhiteSpace(Title)||!string.IsNullOrWhiteSpace(Artist);
    internal string Query=>Keywords?.Trim()??"";
    internal string Song(LyricLibraryEntry track)=>string.IsNullOrWhiteSpace(Title)?track.Title:Title.Trim();
    internal string Performer(LyricLibraryEntry track)=>string.IsNullOrWhiteSpace(Artist)?track.Artist:Artist.Trim();
    internal string Combined(LyricLibraryEntry track)=>Query.Length>0?Query:string.Join(" ",new[]{Song(track),Performer(track)}.Where(value=>value.Length>0));
    internal bool IsOriginalQuery(LyricLibraryEntry track)=>Query.Length==0&&
        string.Equals(Song(track),track.Title.Trim(),StringComparison.OrdinalIgnoreCase)&&
        string.Equals(Performer(track),track.Artist.Trim(),StringComparison.OrdinalIgnoreCase);
    internal LyricLibraryEntry Reference(LyricLibraryEntry track)=>this.HasFields?track with{Title=Song(track),Artist=Performer(track)}:track;
}

internal sealed record LyricCandidate(string Title,string Artist,string Album,double? Duration,string Source,LyricLine[] Lines,
    string? CatalogId=null,IReadOnlyList<string>? TitleAliases=null,IReadOnlyList<string>? ArtistAliases=null,string? SavedKey=null,LyricLine[]? OriginalLines=null);
internal sealed partial record LyricMatchScore(int Percent,bool Automatic,string Reason)
{
    private static readonly Regex LiveVersion=new(@"^\s*live\s*$|现场|現場|演唱会|演唱會|[\(\[（【]\s*live(?:\b|[\s\-·:：0-9])|(?:\s+-\s+|\s+)live\s*$|\blive (?:at|from|in|album|version)\b|\bin concert\b|\bunplugged\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex InstrumentalVersion=new(@"伴奏|纯音乐|純音樂|\b(?:instrumental|karaoke)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex[] AlternateVersions=new[]
    {
        @"\bradio[ -]+edit\b|电台剪辑版|電台剪輯版", @"\bextended[ -]+(?:mix|version|edit)\b|加长版|加長版",
        @"\bsped[ -]+up\b|加速版", @"\bslowed\b|慢速版|降速版", @"\bacoustic(?:[ -]+version)?\b|原声吉他版",
        @"\bdemo(?:[ -]+version)?\b|样带版", @"\bremix(?:es)?\b|混音版", @"\btv[ -]*size\b|电视短版"
    }.Select(pattern=>new Regex(pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)).ToArray();
    private static readonly Regex BenignSuffix=new(@"\s*[\(\[（【]\s*(?:feat\.?|ft\.?|explicit|clean|remastered?(?:\s+\d{4})?|single\s+version)\b[^\)\]）】]*[\)\]）】]\s*$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex ExplicitGuest=new(@"\s+\b(?:feat|ft)\.?\s+",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex CollabSeparator=new(@"\s*(?:/|,|、|;|；|\bfeat\.?\b|\bft\.?\b)\s*",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    internal static string Identity(string value)
    {
        var decoded=WebUtility.HtmlDecode(value.Replace("&nbsp;"," ",StringComparison.OrdinalIgnoreCase)).Normalize(NormalizationForm.FormKD);
        var result=new StringBuilder(decoded.Length);
        // Fold accents on Latin names, but keep meaningful marks such as Japanese
        // dakuten. NFKD alone would conflate は, ば and ぱ, including half-width kana.
        var latin=false;
        foreach(var rune in decoded.EnumerateRunes())
        {
            if(Rune.IsLetterOrDigit(rune))
            {
                latin=rune.Value is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= 0x00c0 and <= 0x024f;
                result.Append(Rune.ToLowerInvariant(rune).ToString());
            }
            else if(!latin&&result.Length>0&&Rune.GetUnicodeCategory(rune) is
                System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark)
                result.Append(rune.ToString());
        }
        return result.ToString().Normalize(NormalizationForm.FormC);
    }

    internal static bool Same(string current,string found,IReadOnlyList<string>? aliases=null)=>
        Identity(current) is {Length:>0} key&&(key==Identity(found)||aliases?.Any(alias=>key==Identity(alias))==true);

    private static string StripBenign(string value)
    {
        var match=BenignSuffix.Match(value);
        return match.Success&&Version(match.Value)==0?value[..match.Index]:value;
    }

    internal static bool SameTitle(string current,string found,IReadOnlyList<string>? aliases=null)
    {
        if(Same(current,found,aliases))return true;
        var a=Identity(StripBenign(current));
        var b=Identity(StripBenign(found));
        return a.Length>0&&(a==b||aliases?.Any(alias=>a==Identity(StripBenign(alias)))==true);
    }

    private static string[] ArtistTokens(string value)=>
        CollabSeparator.Split(value).Select(Identity).Where(token=>token.Length>0).Distinct(StringComparer.Ordinal).ToArray();

    private static bool MatchArtistPair(string current,string found)
    {
        if(Identity(current) is {Length:>0} key&&key==Identity(found))return true;
        var left=ArtistTokens(current);
        var right=ArtistTokens(found);
        if(left.Length==0||right.Length==0)return false;
        var leftSet=new HashSet<string>(left,StringComparer.Ordinal);
        var rightSet=new HashSet<string>(right,StringComparer.Ordinal);
        if(leftSet.SetEquals(rightSet))return true;
        var leftGuests=ExplicitGuest.Match(current);
        var rightGuests=ExplicitGuest.Match(found);
        if(leftGuests.Success==rightGuests.Success)return false;
        var principal=leftGuests.Success?current[..leftGuests.Index]:found[..rightGuests.Index];
        var other=leftGuests.Success?found:current;
        return Same(principal,other);
    }

    internal static bool SameArtist(string current,string found,IReadOnlyList<string>? aliases=null)=>
        MatchArtistPair(current,found)||(aliases!=null&&aliases.Any(alias=>MatchArtistPair(current,alias)));

    internal static string? VerifiedSearchArtist(LyricLibraryEntry track,IEnumerable<LyricCandidate> results)
    {
        if(!double.IsFinite(track.Duration)||track.Duration<=0)return null;
        var credits=results.Where(candidate=>candidate.CatalogId!=null&&candidate.Duration is {} duration&&
                double.IsFinite(duration)&&duration>0&&Math.Abs(duration-track.Duration)<=3&&
                SameTitle(track.Title,candidate.Title)&&SameVersion(track,candidate)&&
                !string.IsNullOrWhiteSpace(candidate.Artist)&&!Same(track.Artist,candidate.Artist)&&
                Same(track.Artist,"",candidate.ArtistAliases))
            .Select(candidate=>candidate.Artist.Trim())
            .DistinctBy(Identity).Take(2).ToArray();
        return credits.Length==1?credits[0]:null;
    }

    internal static LyricCandidate? VerifyAliasResult(LyricLibraryEntry track,string artist,LyricCandidate candidate)
    {
        if(!double.IsFinite(track.Duration)||track.Duration<=0||
           !Same(track.Title,candidate.Title,candidate.TitleAliases)||!Same(artist,candidate.Artist)||
           !SameVersion(track,candidate)||candidate.Duration is not {} duration||!double.IsFinite(duration)||
           duration<=0||Math.Abs(duration-track.Duration)>3)return null;
        return candidate with{ArtistAliases=(candidate.ArtistAliases??[]).Append(track.Artist).DistinctBy(Identity).ToArray()};
    }

    internal static bool LinesFitDuration(IReadOnlyList<LyricLine> lines,double duration,bool requireCoverage=false)
    {
        if(!double.IsFinite(duration)||duration<=0)return false;
        var vocals=lines.Where(line=>double.IsFinite(line.Seconds)&&!string.IsNullOrWhiteSpace(line.Text)&&
            !IsHeader(line)&&!TimedLyrics.IsCredit(line.Text)).ToArray();
        if(vocals.Any(line=>line.VocalEnd>duration+3||line.Words?.Any(word=>
            word.Start<0||word.Start>duration+3||word.End>duration+3)==true))return false;
        var timed=vocals.Select(line=>line.Seconds).ToArray();
        if(timed.Length==0||timed.Zip(timed.Skip(1)).Any(pair=>pair.First>pair.Second))return false;
        var first=timed.Min();var last=timed.Max();
        if(first<0||first>=duration||last>duration+3)return false;
        if(duration<45)return true;
        var requiredSpan=requireCoverage?Math.Min(30,duration*.25):Math.Min(18,duration*.15);
        return timed.Distinct().Count()>=3&&last-first>=requiredSpan;
    }

    private static int Version(string value)
    {
        var flags=(LiveVersion.IsMatch(value)?1:0)|(InstrumentalVersion.IsMatch(value)?2:0);
        for(int i=0;i<AlternateVersions.Length;i++)
            if(AlternateVersions[i].IsMatch(value))flags|=4<<i;
        return flags;
    }

    private static readonly Regex SignatureLabel=new(@"^\s*\[?(?:歌手|专辑|專輯|所属专辑|演唱|演唱者|艺人|藝人|artist|album|ar|al)\s*[:：]",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static bool IsHeader(LyricLine line)=>!HasWordTiming(line)&&SignatureLabel.IsMatch(line.Text);

    // Only unambiguous, comparable performer AND album credits may veto an automatic match.
    internal static bool CreditConflict(LyricLibraryEntry track,LyricCandidate candidate)
    {
        string? artist=null,album=null;
        var opening=candidate.Lines.Take(10).Where(line=>(line.Seconds<=45||!double.IsFinite(line.Seconds))&&!HasWordTiming(line))
            .Select(line=>line.Text).Prepend(candidate.Lines.FirstOrDefault()?.OpeningCredits)
            .Where(value=>!string.IsNullOrWhiteSpace(value)).SelectMany(value=>value!.Split('\n',10)).Take(10);
        foreach(var raw in opening)
        {
            var text=raw.Trim().Trim('[',']');
            int colon=text.IndexOfAny([':', '：']);
            if(colon is <1 or >12)continue;
            var value=text[(colon+1)..].Trim();
            if(value.Length is 0 or >128)continue;
            switch(text[..colon].Trim().ToLowerInvariant())
            {
                case "artist":case "ar":case "歌手":case "演唱":case "演唱者":case "艺人":case "藝人":
                    if(artist!=null&&!Same(artist,value))return false;
                    artist=value;break;
                case "album":case "al":case "专辑":case "專輯":case "所属专辑":
                    if(album!=null&&!Same(album,value))return false;
                    album=value;break;
            }
        }
        if(artist==null||album==null||!Different(track.Album,album))return false;
        var names=new[]{track.Artist,candidate.Artist}.Concat(candidate.ArtistAliases??[]);
        return !string.IsNullOrWhiteSpace(track.Artist)&&
            names.Where(n=>!string.IsNullOrWhiteSpace(n)).All(n=>Different(n,artist)&&
                ArtistTokens(n).All(person=>ArtistTokens(artist).All(other=>Different(person,other))));

        static bool Different(string lhs,string rhs)
        {
            string a=Identity(lhs),b=Identity(rhs);
            static bool Unknown(string name)=>name.Length<2||name is "unknown" or "unknownartist" or "unknownalbum" or "variousartists" or "群星" or "未知" or "未知歌手" or "未知专辑";
            if(Unknown(a)||Unknown(b)||a.Contains(b,StringComparison.Ordinal)||b.Contains(a,StringComparison.Ordinal))return false;
            static bool Han(string s)=>s.Any(c=>c is >= '一' and <= '鿿');
            return Han(a)&&Han(b)||!Han(a)&&!Han(b)&&a.Any(char.IsAsciiLetter)&&b.Any(char.IsAsciiLetter);
        }
    }

    internal static bool SameVersion(LyricLibraryEntry track,LyricCandidate candidate)
    {
        var title=Version(track.Title);
        var candidateTitle=Version(candidate.Title);
        if(title!=candidateTitle)return false;
        var album=Version(track.Album);
        var candidateAlbum=Version(candidate.Album);
        // A missing album cannot erase an explicit conflicting live/remix tag.
        return (title|album)==(candidateTitle|candidateAlbum);
    }

    internal static bool HasWordTiming(LyricLine line)=>line.Words?.Any(word=>double.IsFinite(word.Start)&&
        double.IsFinite(word.End)&&word.End>word.Start&&!string.IsNullOrWhiteSpace(word.Text))==true;

    internal static bool SamePreviewMetadata(LyricLibraryEntry track,string title,string artist,string album)=>
        Same(track.Title,title)&&Same(track.Artist,artist)&&Same(track.Album,album);

    internal static LyricCandidate? PickTextPreview(LyricLibraryEntry track,IEnumerable<LyricCandidate> candidates)
    {
        var exact=candidates.Where(candidate=>!track.Excludes(candidate)&&candidate.Lines.Length>0&&candidate.Duration is >0&&
            double.IsFinite(candidate.Duration.Value)&&SamePreviewMetadata(track,candidate.Title,candidate.Artist,candidate.Album)&&
            SameVersion(track,candidate)&&!CreditConflict(track,candidate)).ToArray();
        if(exact.Length==0||exact.Max(candidate=>candidate.Duration!.Value)-exact.Min(candidate=>candidate.Duration!.Value)>3)
            return null;
        return exact.OrderByDescending(candidate=>candidate.Lines.Count(ValidTranslation))
            .ThenByDescending(candidate=>candidate.Lines.Length).First();
    }

    internal static List<LyricLine> WithoutTiming(IEnumerable<LyricLine> lines)=>
        lines.Select(line=>line with{Seconds=double.PositiveInfinity,Words=null,VocalEnd=null,ParagraphEnd=null}).ToList();

    // The catalog still needs a metadata-only percent before lyrics arrive.
    // Keep it in adoption receipts. The picker and ranking use the same
    // weighted result, without rounding each component before sorting.
    internal readonly record struct Rating(double Recording,double Sync,double Words,double Translation,string? Notice)
    {
        internal int Rank=>(int)Math.Round((Recording+Sync+Words+Translation)*10000,MidpointRounding.AwayFromZero);
        internal int Points=>(Rank+5000)/10000;
        internal string Breakdown
        {
            get
            {
                // Round cumulative boundaries so the four integers always sum to Points.
                var a=(int)Math.Round(Recording,MidpointRounding.AwayFromZero);
                var b=(int)Math.Round(Recording+Sync,MidpointRounding.AwayFromZero);
                var c=(int)Math.Round(Recording+Sync+Words,MidpointRounding.AwayFromZero);
                return $"歌曲 {a} · 逐行 {b-a} · 逐字 {c-b} · 译文 {Points-c}";
            }
        }
    }

    internal static Rating Rate(LyricLibraryEntry track,LyricCandidate candidate,bool allowWordTiming=true,
        int? recordedMatch=null)
    {
        var match=Compare(track,candidate);
        var scale=allowWordTiming?1:100d/81;
        var recording=Math.Clamp(recordedMatch??match.Percent,0,100)*.6*scale;
        var lines=candidate.Lines.Where(line=>!string.IsNullOrWhiteSpace(line.Text)&&
            !IsHeader(line)&&!TimedLyrics.IsCredit(line.Text)).ToArray();
        var timed=lines.Where(line=>double.IsFinite(line.Seconds)).ToArray();
        if(track.Excludes(candidate))return new(0,0,0,0,"已标错");
        if(!match.Automatic||timed.Length==0)
        {
            var reason=timed.Length==0?"纯文本":!SameVersion(track,candidate)?"录音版本不同":
                !LinesFitDuration(candidate.Lines,track.Duration)?"时间轴待核对":"歌曲信息待核对";
            return new(recording,0,0,0,reason);
        }

        var coverage=TimelineCoverage(timed,track.Duration);
        var sync=timed.Select(line=>line.Seconds).Distinct().Count()*20d/lines.Length;
        var words=allowWordTiming&&HasWordCoverage(timed)?timed.Sum(WordQuality)*19d/lines.Length:0;
        var translations=timed.Count(ValidTranslation);
        return new(recording,sync*coverage*scale,words*coverage,translations*coverage*scale/lines.Length,
            coverage<1?"时间轴覆盖较短":null);
    }

    internal static Rating? DisplayRating(LyricLibraryEntry actual,LyricLibraryEntry reference,LyricCandidate candidate,bool allowWordTiming=true)
    {
        if(!LyricLocalVersions.IsCurrent(actual,candidate))return Rate(reference,candidate,allowWordTiming);
        // A pinned local version cannot earn a perfect match by comparing to itself.
        return actual.Adoption is {Percent:>=0 and <=100} saved
            ?Rate(actual,candidate,allowWordTiming,recordedMatch:saved.Percent):null;
    }

    internal static int RankValue(LyricLibraryEntry track,LyricCandidate candidate,bool allowWordTiming=true)=>
        Rate(track,candidate,allowWordTiming).Rank;

    internal static LyricMatchScore Compare(LyricLibraryEntry track,LyricCandidate candidate)
    {
        var title=SameTitle(track.Title,candidate.Title,candidate.TitleAliases);
        var artist=SameArtist(track.Artist,candidate.Artist,candidate.ArtistAliases);
        var album=Same(track.Album,candidate.Album);
        var version=SameVersion(track,candidate);
        var hasTrackDuration=double.IsFinite(track.Duration)&&track.Duration>0;
        var difference=hasTrackDuration&&candidate.Duration is {} duration&&duration>0&&double.IsFinite(duration)?Math.Abs(duration-track.Duration):(double?)null;
        var synced=candidate.Lines.Any(line=>double.IsFinite(line.Seconds));
        var conflict=CreditConflict(track,candidate);
        var hasWords=HasWordCoverage(candidate.Lines);
        var wordCount=candidate.Lines.Count(IsWordVocal);
        var fitsDuration=synced&&LinesFitDuration(candidate.Lines,track.Duration,requireCoverage:difference==null);
        var durationScore=difference is <=1?20:difference is <=3?17:difference is <=8?6:difference==null&&fitsDuration?14:0;
        var albumScore=album?15:string.IsNullOrWhiteSpace(track.Album)||string.IsNullOrWhiteSpace(candidate.Album)?10:0;
        var score=(title?35:0)+(artist?30:0)+albumScore+durationScore;
        var reasons=new List<string>
        {
            title?(Same(track.Title,candidate.Title)?"歌名一致":"歌名别称一致"):"歌名不同",
            artist?(Same(track.Artist,candidate.Artist)?"歌手一致":"歌手别称一致"):"歌手不同",
            album?"专辑一致":"专辑不同或未提供",
            difference.HasValue?$"时长相差 {difference:0.#} 秒":"缺少可核对的时长",
            hasWords?"逐字时间轴":wordCount>0?$"逐行时间轴（逐字 {wordCount}/{VocalCount(candidate.Lines)} 行）":synced?"逐行时间轴":"纯文本"
        };
        if(!version)reasons.Add("录音版本不同");
        if(conflict)reasons.Add("歌词署名的歌手和专辑均与本曲不符，已跳过自动匹配");
        var translated=candidate.Lines.Where(ValidTranslation).ToArray();
        if(translated.Length>0)
        {
            var sources=translated.Select(line=>line.TranslationSource).OfType<string>().Where(source=>source.Length>0).Distinct().ToArray();
            reasons.Add(sources.Length==0?"有译文":$"译文来源 {string.Join("、",sources)}");
        }
        var durationOk=difference is <=3||(difference==null&&candidate.Source=="AMLL"&&fitsDuration);
        var automatic=!track.Excludes(candidate)&&!conflict&&version&&title&&artist&&synced&&durationOk&&fitsDuration;
        return new(version?Math.Min(100,score):Math.Min(score,49),automatic,string.Join(" · ",reasons));
    }

    private static bool IsWordVocal(LyricLine line)=>double.IsFinite(line.Seconds)&&
        !string.IsNullOrWhiteSpace(line.Text)&&!IsHeader(line)&&!TimedLyrics.IsCredit(line.Text)&&UsableWordTiming(line);

    internal static bool HasWordCoverage(IReadOnlyList<LyricLine> lines)
    {
        var timed=VocalCount(lines);
        var words=lines.Count(IsWordVocal);
        return words>=2&&words>=Math.Min(3,timed)&&words*5>=timed*3;
    }

    private static int VocalCount(IEnumerable<LyricLine> lines)=>lines.Count(line=>
        double.IsFinite(line.Seconds)&&!string.IsNullOrWhiteSpace(line.Text)&&!IsHeader(line)&&!TimedLyrics.IsCredit(line.Text));

    internal const int AutomaticMatchRevision=3;

    internal static bool NeedsAutomaticReview(LyricLibraryEntry entry)=>
        (entry.CurrentExcluded()||entry.AutomaticMatchRevision<AutomaticMatchRevision)&&LyricTranslation.Eligible(entry);

    internal static LyricCandidate? PickAutomatic(LyricLibraryEntry track,IEnumerable<LyricCandidate> candidates,bool allowWordTiming,
        LyricLine[]? previous=null)
    {
        if(track.CurrentExcluded())previous=null;
        var currentRank=int.MinValue;
        var hasCachedTimeline=previous!=null&&VocalCount(previous)>=3;
        if(previous!=null)
        {
            var source=OnlineLyricCatalog.SourceName(track.Source??"")??"LRCLIB";
            var cached=new LyricCandidate(track.Title,track.Artist,track.Album,track.Duration,source,previous,SavedKey:track.Adoption?.Key);
            currentRank=Rate(track,cached,allowWordTiming,track.Adoption?.Percent).Rank;
        }
        return candidates.Where(item=>Compare(track,item).Automatic&&
                (previous==null||PreservesTimingQuality(previous,item.Lines,allowWordTiming)))
            .Select(item=>(Item:item,Rank:RankValue(track,item,allowWordTiming)))
            .Where(item=>item.Rank>currentRank&&(!hasCachedTimeline||
                LyricTranslation.AlignsCachedTimeline(track,previous!,item.Item)))
            .OrderByDescending(item=>item.Rank)
            .Select(item=>item.Item)
            .FirstOrDefault();
    }

    // Keep catalog order for distinct recordings and compare repeats before
    // selecting one copy. A retry can return richer data for the same ID.
    internal static LyricCandidate[] BestVersions(LyricLibraryEntry track,IEnumerable<LyricCandidate> versions,bool allowWordTiming=true)=>
        versions.GroupBy(LyricDecisions.Key)
            .Select(group=>group.Count()==1?group.First():group.MaxBy(item=>RankValue(track,item,allowWordTiming))!).ToArray();

    internal static LyricCandidate? SelectBest(LyricLibraryEntry track,LyricCandidate[] candidates,bool allowWordTiming)=>
        track.HasLyrics?PickCachedUpgrade(track,candidates,allowWordTiming,review:true):
            PickAutomatic(track,candidates,allowWordTiming);

    internal static LyricCandidate? PickCachedUpgrade(LyricLibraryEntry track,LyricCandidate[] candidates,bool allowWordTiming,bool review)
    {
        if(track.CurrentExcluded())return PickAutomatic(track,candidates,allowWordTiming);
        var previous=track.Lines!;
        var wantsWords=allowWordTiming&&!HasWordCoverage(previous);
        if(wantsWords)
        {
            var hasSynced=VocalCount(previous)>=3;
            var wordUpgrade=PickAutomatic(track,candidates.Where(item=>HasWordCoverage(item.Lines)&&
                (!hasSynced||LyricTranslation.AlignsWordTiming(track,previous,item))),true,previous);
            if(wordUpgrade!=null)return wordUpgrade;
        }
        // A provider that missed the first request can still supply a more
        // complete version on retry, even after the revision review has run.
        if(!allowWordTiming&&track.HasWords)return null;
        if(!review)
        {
            if(!previous.Any(NeedsTranslation))return null;
            candidates=candidates.Where(item=>TranslationFraction(item.Lines)>TranslationFraction(previous)).ToArray();
        }
        var alternate=wantsWords?candidates.Where(item=>!item.Lines.Any(HasWordTiming)):candidates;
        return PickAutomatic(track,alternate,allowWordTiming,previous);
    }

    private static bool PreservesTimingQuality(LyricLine[] previous,LyricLine[] proposed,bool allowWordTiming)
    {
        // The same passage can be one line or several. Count sung text
        // instead of line breaks, then require time/text alignment separately.
        var before=VocalSize(previous);
        var after=VocalSize(proposed);
        if(after.Text<before.Text*.85)return false;
        var translated=TranslationFraction(previous);
        if(translated>=.75&&TranslationFraction(proposed)<translated*.9)return false;
        if(!allowWordTiming||before.Timed==0)return true;
        return after.Timed>=before.Timed*.85&&
            after.Timed/(double)Math.Max(1,after.Text)+.015>=before.Timed/(double)Math.Max(1,before.Text);
    }

}
