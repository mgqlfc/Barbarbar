using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LumiBar;

internal static partial class OnlineLyricCatalog
{
    internal const string NeteaseName="网易云音乐",QqName="QQ 音乐",KugouName="酷狗音乐",KuwoName="酷我音乐";
    private static readonly Regex MillisecondLine=new(@"^\[([0-9]{1,9}),([0-9]{1,9})\](.*)$",RegexOptions.CultureInvariant);
    private static readonly Regex NeteaseWord=new(@"\(([0-9]{1,9}),([0-9]{1,9}),[0-9]+\)",RegexOptions.CultureInvariant);
    private static readonly Regex KugouWord=new(@"<([0-9]{1,9}),([0-9]{1,9}),[0-9]+>",RegexOptions.CultureInvariant);
    private static readonly UTF8Encoding CheckedUtf8=new(false,true);

    internal static async Task<LyricCandidate[]> Netease(LyricLibraryEntry track,LyricSearchTerms terms,CancellationToken token,Action? detailFailed=null)
    {
        const string host="https://music.163.com";
        using var search=await Read(host+"/api/search/get/web?s="+Encode(terms.Combined(track))+"&type=1&limit=12",token,host+"/");
        if(search==null)return [];
        CheckNeteaseResponse(search.RootElement);
        var recordings=Array(Property(search.RootElement,"result"),"songs").Take(12)
            .Select(item=>new LyricCandidate(Text(item,"name"),Names(item,"artists"),Text(Property(item,"album"),"name"),
                Seconds(item,"duration",.001),NeteaseName,[],PositiveId(item,"id"),
                Strings(item,"alias").Concat(Strings(item,"transNames")).Distinct().ToArray(),
                ArtistAliases(item,"artists")))
            .Where(item=>item.CatalogId!=null);
        return await FetchDetails(track,terms,recordings,async (recording,ct)=>
        {
            using var detail=await Read(host+"/api/song/lyric?id="+recording.CatalogId+"&lv=-1&tv=-1&yv=-1",ct,host+"/");
            return detail==null?[]:ParseNeteaseLyrics(detail.RootElement);
        },token,detailFailed);
    }

    private static void CheckNeteaseResponse(JsonElement root)
    {
        // An HTTP 200 can still contain a service error (for example code
        // 405). Treat it as retryable, not as a successful empty search.
        if(root.ValueKind!=JsonValueKind.Object||Property(root,"code").ValueKind!=JsonValueKind.Undefined&&Number(root,"code")!=200)
            throw new HttpRequestException("网易云音乐暂时无法返回歌词。");
    }

    internal static LyricLine[] ParseNeteaseLyrics(JsonElement root)
    {
        CheckNeteaseResponse(root);
        string Lyric(string name)=>Text(Property(root,name),"lyric");
        var lineTranslation=ParseLrc(Lyric("tlyric"));
        var lineLyrics=PairProviderTranslation(ParseLrc(Lyric("lrc")),lineTranslation,NeteaseName);
        var wordLines=ParseMillisecondLyrics(Lyric("yrc"),NeteaseWord,false);
        var ytlrc=Lyric("ytlrc");
        var wordTranslations=ParseMillisecondLyrics(ytlrc,NeteaseWord,false);
        var alternateTranslations=ParseLrc(ytlrc);
        if(wordLines.Length==0)
        {
            PairProviderTranslation(lineLyrics,wordTranslations,NeteaseName);
            return PairProviderTranslation(lineLyrics,alternateTranslations,NeteaseName);
        }

        // These are two timelines for the same provider recording. Plain translations
        // follow LRC times, while the original line can begin later on the YRC timeline.
        var translatedByText=lineLyrics.Where(line=>line.Translation!=null)
            .ToLookup(line=>LyricMatchScore.Identity(line.Text));
        var wordsByText=wordLines.ToLookup(line=>LyricMatchScore.Identity(line.Text));
        for(var index=0;index<wordLines.Length;index++)
        {
            var wordLine=wordLines[index];
            var key=LyricMatchScore.Identity(wordLine.Text);
            if(key.Length==0)continue;
            var matches=translatedByText[key].Where(line=>Math.Abs(line.Seconds-wordLine.Seconds)<=1.2).Take(2).ToArray();
            if(matches.Length!=1||wordsByText[key].Count(line=>Math.Abs(line.Seconds-matches[0].Seconds)<=1.2)!=1)continue;
            wordLines[index]=wordLine with{Translation=matches[0].Translation,TranslationSource=NeteaseName};
        }

        if(wordLines.Length>0)
        {
            var credits=string.Join("\n",lineLyrics.Take(10).Where(row=>row.Seconds<=45&&LyricMatchScore.IsHeader(row))
                .Select(row=>row.Text).Prepend(lineLyrics.FirstOrDefault()?.OpeningCredits)).Trim();
            if(credits.Length>0)wordLines[0]=wordLines[0] with{OpeningCredits=credits};
        }
        PairProviderTranslation(wordLines,wordTranslations,NeteaseName);
        PairProviderTranslation(wordLines,alternateTranslations,NeteaseName);
        if(lineLyrics.Length==0)return PairProviderTranslation(wordLines,lineTranslation,NeteaseName);

        // An excerpt of YRC must not displace a complete LRC. Compare the
        // amount of vocal text, not the number of line breaks. Transfer only
        // unambiguous, in-bounds tokens, keeping the complete original clock.
        static int Size(LyricLine[] lines)=>lines.Where(line=>!TimedLyrics.IsCredit(line.Text)&&!LyricMatchScore.IsHeader(line))
            .Sum(line=>LyricMatchScore.Identity(line.Text).Length);
        if(wordLines.Count(LyricMatchScore.UsableWordTiming)>=2&&Size(wordLines)>=Size(lineLyrics)*.9)return wordLines;
        var rowsByText=lineLyrics.ToLookup(line=>LyricMatchScore.Identity(line.Text));
        for(var i=0;i<lineLyrics.Length;i++)
        {
            var row=lineLyrics[i];
            var key=LyricMatchScore.Identity(row.Text);
            if(key.Length==0||TimedLyrics.IsCredit(row.Text))continue;
            var matched=wordsByText[key].Where(line=>Math.Abs(row.Seconds-line.Seconds)<=1.2).Take(2).ToArray();
            if(matched.Length!=1||rowsByText[key].Count(line=>Math.Abs(line.Seconds-matched[0].Seconds)<=1.2)!=1)continue;
            var next=i+1<lineLyrics.Length?lineLyrics[i+1].Seconds:double.PositiveInfinity;
            var filled=LyricTranslation.WithWordTiming(row,matched[0],next)??row;
            lineLyrics[i]=filled.Translation==null&&matched[0].Translation!=null?
                filled with{Translation=matched[0].Translation,TranslationSource=NeteaseName}:filled;
        }
        PairProviderTranslation(lineLyrics,wordTranslations,NeteaseName);
        return PairProviderTranslation(lineLyrics,alternateTranslations,NeteaseName);
    }

    internal static async Task<LyricCandidate[]> Qq(LyricLibraryEntry track,LyricSearchTerms terms,CancellationToken token,Action? detailFailed=null)
    {
        const string host="https://c.y.qq.com";
        const string referer="https://y.qq.com/";
        var query=Encode(terms.Combined(track));
        using var search=await Read(host+"/soso/fcgi-bin/client_search_cp?format=json&w="+query+"&n=12&p=1&new_json=1",token,referer,true);
        if(search==null)return [];
        var recordings=Array(Property(Property(search.RootElement,"data"),"song"),"list").Take(12)
            .Select(item=>new LyricCandidate(FirstText(item,"name","title"),Names(item,"singer"),Text(Property(item,"album"),"name"),
                Seconds(item,"interval"),QqName,[],Text(item,"mid"),[Text(item,"subtitle")],ArtistAliases(item,"singer")))
            .Where(item=>item.CatalogId is {Length:>0} id&&id.All(char.IsAsciiLetterOrDigit));
        return await FetchDetails(track,terms,recordings,async (recording,ct)=>
        {
            using var detail=await Read(host+"/lyric/fcgi-bin/fcg_query_lyric_new.fcg?format=json&nobase64=0&songmid="+
                recording.CatalogId+"&g_tk=5381",ct,referer,true);
            if(detail==null)return [];
            var root=detail.RootElement;
            return PairProviderTranslation(ParseLrc(DecodeProviderLrc(Text(root,"lyric"))),
                ParseLrc(DecodeProviderLrc(Text(root,"trans"))),QqName);
        },token,detailFailed);
    }

    internal static async Task<LyricCandidate[]> Kugou(LyricLibraryEntry track,LyricSearchTerms terms,CancellationToken token,Action? detailFailed=null)
    {
        const string host="https://lyrics.kugou.com";
        var duration=double.IsFinite(track.Duration)?Math.Clamp(track.Duration,0,86_400):0;
        var query=Encode(terms.Query.Length>0?terms.Query:$"{terms.Performer(track)} - {terms.Song(track)}");
        using var search=await Read(host+"/search?ver=1&man=yes&client=pc&keyword="+query+"&duration="+
            Math.Round(duration*1000).ToString(CultureInfo.InvariantCulture),token);
        if(search==null)return [];
        var keys=new Dictionary<string,string>(StringComparer.Ordinal);
        var candidates=new List<LyricCandidate>();
        foreach(var item in Array(search.RootElement,"candidates").Take(12))
        {
            var id=PositiveId(item,"id");
            var key=Text(item,"accesskey");
            if(id==null||key.Length==0||!keys.TryAdd(id,key))continue;
            candidates.Add(new(Text(item,"song"),Text(item,"singer"),"",Seconds(item,"duration",.001),KugouName,[],id));
        }
        return await FetchDetails(track,terms,candidates,async (recording,ct)=>
        {
            var endpoint=host+"/download?ver=1&client=pc&charset=utf8&id="+recording.CatalogId+"&accesskey="+
                Encode(keys[recording.CatalogId!]);
            using var krc=await Read(endpoint+"&fmt=krc",ct);
            if(krc!=null&&DecodeKrc(Text(krc.RootElement,"content")) is {Length:>0} text)
            {
                var lines=ParseKugouKrc(text);
                if(lines.Length>0)return lines;
            }
            using var lrc=await Read(endpoint+"&fmt=lrc",ct);
            return lrc==null?[]:ParseLrc(DecodeProviderLrc(Text(lrc.RootElement,"content")));
        },token,detailFailed);
    }

    internal static async Task<LyricCandidate[]> Kuwo(LyricLibraryEntry track,LyricSearchTerms terms,CancellationToken token,Action? detailFailed=null)
    {
        const string host="https://www.kuwo.cn";
        using var search=await Read("https://search.kuwo.cn/r.s?all="+Encode(terms.Combined(track))+
            "&ft=music&itemset=web_2013&client=kt&pn=0&rn=12&rformat=json&encoding=utf8&pcjson=1&vipver=1",token,host+"/");
        if(search==null)return [];
        var recordings=Array(search.RootElement,"abslist").Take(12)
            .Select(item=>new LyricCandidate(FirstText(item,"SONGNAME","NAME"),Text(item,"ARTIST"),Text(item,"ALBUM"),
                Seconds(item,"DURATION"),KuwoName,[],NumericId(Text(item,"MUSICRID").Split('_').LastOrDefault()),
                null,[Text(item,"AARTIST")]))
            .Where(item=>item.CatalogId!=null);
        return await FetchDetails(track,terms,recordings,async (recording,ct)=>
        {
            using var detail=await Read(host+"/openapi/v1/www/lyric/getlyric?musicId="+recording.CatalogId,ct,host+"/");
            return detail==null?[]:ParseKuwoLyrics(Property(detail.RootElement,"data"));
        },token,detailFailed);
    }

    internal static LyricLine[] ParseKuwoLyrics(JsonElement data)
    {
        var lines=Array(data,"lrclist").Take(2000).Select(item=>(Time:Seconds(item,"time"),Text:Text(item,"lineLyric").Trim()))
            .Where(item=>item.Time is >=0 and <=86400&&item.Text.Length>0).OrderBy(item=>item.Time)
            .GroupBy(item=>Math.Round(item.Time!.Value,3)).Select(group=>new{Time=group.Key,Lines=group.Select(item=>item.Text).ToArray()}).ToArray();
        bool Credit(string value)=>value.Contains("歌词翻译由",StringComparison.Ordinal)&&value.EndsWith("提供",StringComparison.Ordinal);
        bool Han(string value)=>value.Any(ch=>ch is >= '\u3400' and <= '\u9fff');
        var first=System.Array.FindIndex(lines,group=>group.Lines.Length==2&&Credit(group.Lines[0])&&!Han(group.Lines[1]));
        if(first>=0)
        {
            var pairs=lines[first..];
            if(pairs.Length>=4&&pairs[^1].Lines.Length==1&&Han(pairs[^1].Lines[0])&&
                pairs[..^1].All(group=>group.Lines.Length==2&&Han(group.Lines[0])&&!Han(group.Lines[1])))
                return pairs[..^1].Select((group,index)=>new LyricLine(group.Time,group.Lines[1],
                    Translation:pairs[index+1].Lines[0],TranslationSource:KuwoName)).ToArray();
        }
        return lines.Select(group=>(group.Time,Text:string.Join("\n",group.Lines.Where(line=>!Credit(line)).Distinct())))
            .Where(group=>group.Text.Length>0).Select(group=>new LyricLine(group.Time,group.Text)).ToArray();
    }

    private static async Task<LyricCandidate[]> FetchDetails(LyricLibraryEntry track,LyricSearchTerms terms,IEnumerable<LyricCandidate> recordings,
        Func<LyricCandidate,CancellationToken,Task<LyricLine[]>> fetch,CancellationToken token,Action? detailFailed=null)
    {
        var target=terms.Reference(track);
        var best=recordings.Where(item=>item.Title.Length>0&&item.CatalogId!=null)
            .DistinctBy(item=>item.CatalogId).OrderByDescending(item=>LyricMatchScore.Compare(target,item).Percent)
            .Where(item=>terms.Query.Length>0||LyricMatchScore.SameTitle(target.Title,item.Title,item.TitleAliases))
            .Take(3).ToArray();
        var results=await Task.WhenAll(best.Select(async item=>
        {
            try{return (Item:item with{Lines=await fetch(item,token)},Failed:false);}
            catch(Exception ex) when((detailFailed!=null||!token.IsCancellationRequested)&&ex is
                (HttpRequestException or JsonException or IOException or InvalidDataException or OperationCanceledException or System.Xml.XmlException))
            {return(Item:item,Failed:true);}
        }));
        // The catalog budget may expire after one detail already arrived.
        // Gather checks the user's cancellation separately before publishing.
        if(detailFailed==null)token.ThrowIfCancellationRequested();
        if(results.Any(result=>result.Failed))detailFailed?.Invoke();
        if(results.Length>0&&results.All(result=>result.Failed))throw new HttpRequestException("暂时连不上歌词详情。");
        return results.Select(result=>result.Item).Where(item=>item.Lines.Length>0).ToArray();
    }

    private static LyricLine[] ParseLrc(string source)=>source is {Length:>0 and <=1048576}?Lrc.Parse(source).Take(2000).ToArray():[];

    private static string DecodeProviderLrc(string source)
    {
        if(source.Contains('['))return source;
        if(source.Length is 0 or >1400000)return "";
        try{return CheckedUtf8.GetString(Convert.FromBase64String(source));}
        catch(Exception ex) when(ex is FormatException or DecoderFallbackException){return "";}
    }

    private static LyricLine[] PairProviderTranslation(LyricLine[] primary,LyricLine[] translation,string source)
    {
        var next=0;
        for(var index=0;index<primary.Length&&next<translation.Length;index++)
        {
            var line=primary[index];
            while(next<translation.Length&&translation[next].Seconds<line.Seconds-.25)next++;
            var best=-1;
            var distance=.251;
            for(var i=next;i<translation.Length&&translation[i].Seconds<=line.Seconds+.25;i++)
            {
                var difference=Math.Abs(translation[i].Seconds-line.Seconds);
                if(difference<distance){best=i;distance=difference;}
            }
            if(best<0)continue;
            var text=translation[best].Text;
            next=best+1;
            if(string.IsNullOrWhiteSpace(line.Translation)&&!TimedLyrics.IsCredit(line.Text)&&!TimedLyrics.IsCredit(text)&&
                LyricMatchScore.Identity(text) is {Length:>0} key&&key!=LyricMatchScore.Identity(line.Text))
                primary[index]=line with{Translation=text,TranslationSource=source};
        }
        return primary;
    }

    private static LyricLine[] ParseMillisecondLyrics(string text,Regex wordTag,bool relative)=>
        ParseMillisecondRows(text,wordTag,relative,out _).Select(row=>row.Line).ToArray();

    private static (LyricLine Line,int Index)[] ParseMillisecondRows(string text,Regex wordTag,bool relative,out int rawCount)
    {
        rawCount=0;
        if(text is not {Length:>0 and <=1048576})return [];
        var lines=new List<(LyricLine Line,int Index)>();
        foreach(var row in text.Split('\n'))
        {
            if(lines.Count==2000)break;
            var header=MillisecondLine.Match(row.TrimEnd('\r'));
            if(!header.Success)continue;
            var rowIndex=rawCount++;
            var start=long.Parse(header.Groups[1].Value,CultureInfo.InvariantCulture)/1000d;
            var end=start+long.Parse(header.Groups[2].Value,CultureInfo.InvariantCulture)/1000d;
            if(end<=start||start>86400)continue;
            var body=header.Groups[3].Value;
            var words=new List<LyricWord>();
            var valid=true;
            var lastTimedStart=double.NegativeInfinity;
            var vocalEnd=double.NegativeInfinity;
            var matches=wordTag.Matches(body);
            if(matches.Count==0||!string.IsNullOrWhiteSpace(body[..matches[0].Index]))
            {
                var literal=wordTag.Replace(body,"").Trim();
                if(literal.Length>0)lines.Add((new(start,literal,ParagraphEnd:end),rowIndex));
                continue;
            }
            for(var index=0;index<matches.Count;index++)
            {
                var match=matches[index];
                var wordStart=(relative?start:0)+long.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture)/1000d;
                var wordEnd=wordStart+long.Parse(match.Groups[2].Value,CultureInfo.InvariantCulture)/1000d;
                var after=match.Index+match.Length;
                var until=index+1<matches.Count?matches[index+1].Index:body.Length;
                var fragment=body[after..until];
                if(fragment.Length==0)continue;
                if(wordEnd==wordStart&&fragment.All(character=>char.IsWhiteSpace(character)||char.IsPunctuation(character)))
                {
                    words.Add(new(double.NaN,double.NaN,fragment));
                    continue;
                }
                valid&=wordStart>=start-.05&&wordEnd<=end+.1&&wordEnd>wordStart&&
                    wordStart>=lastTimedStart;
                lastTimedStart=wordStart;
                vocalEnd=Math.Max(vocalEnd,wordEnd);
                words.Add(new(wordStart,wordEnd,fragment));
            }
            var original=string.Concat(words.Select(word=>word.Text));
            if(!string.IsNullOrWhiteSpace(original))
                lines.Add((valid&&double.IsFinite(vocalEnd)?new(start,original,words,vocalEnd,ParagraphEnd:end):
                    new(start,original.Trim(),ParagraphEnd:end),rowIndex));
        }
        return lines.OrderBy(row=>row.Line.Seconds).ToArray();
    }

    private static string? DecodeKrc(string value)
    {
        if(value.Length is 0 or >1400000)return null;
        try
        {
            var bytes=Convert.FromBase64String(value);
            if(bytes.Length<=4||!bytes.AsSpan(0,4).SequenceEqual("krc1"u8))return null;
            ReadOnlySpan<byte> mask=[0x40,0x47,0x61,0x77,0x5e,0x32,0x74,0x47,0x51,0x36,0x31,0x2d,0xce,0xd2,0x6e,0x69];
            for(var index=4;index<bytes.Length;index++)bytes[index]^=mask[(index-4)%mask.Length];
            using var input=new MemoryStream(bytes,4,bytes.Length-4);
            using var inflater=new ZLibStream(input,CompressionMode.Decompress);
            using var output=new MemoryStream();
            var buffer=new byte[4096];
            for(var count=inflater.Read(buffer);count>0;count=inflater.Read(buffer))
            {
                if(output.Length+count>1048576)return null;
                output.Write(buffer,0,count);
            }
            return CheckedUtf8.GetString(output.ToArray());
        }
        catch(Exception ex) when(ex is FormatException or InvalidDataException or DecoderFallbackException){return null;}
    }

    internal static LyricLine[] ParseKugouKrc(string original)
    {
        original=original.TrimStart('\ufeff');
        var parsed=ParseMillisecondRows(original,KugouWord,true,out var rawCount);
        var lines=parsed.Select(row=>row.Line).ToArray();
        if(lines.Length==0)return lines;
        var offsetTag=Regex.Match(original,@"(?m)^\[offset:([+-]?[0-9]{1,9})\]",RegexOptions.CultureInvariant);
        if(offsetTag.Success&&double.TryParse(offsetTag.Groups[1].Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out var offsetMs)&&Math.Abs(offsetMs)<=86400000)
        {
            var offset=offsetMs/1000;
            lines=lines.Select(line=>line with
            {
                Seconds=Math.Max(0,line.Seconds-offset),
                Words=line.Words?.Select(word=>word with{Start=double.IsFinite(word.Start)?Math.Max(0,word.Start-offset):word.Start,
                    End=double.IsFinite(word.End)?Math.Max(0,word.End-offset):word.End}).ToArray(),
                VocalEnd=line.VocalEnd is {} end?Math.Max(0,end-offset):null,
                ParagraphEnd=line.ParagraphEnd is {} paragraphEnd?Math.Max(0,paragraphEnd-offset):null
            }).ToArray();
        }
        var entry=original.Split('\n').FirstOrDefault(line=>line.StartsWith("[language:",StringComparison.Ordinal));
        if(entry==null)return lines;
        var decoded=DecodeProviderLrc(entry.TrimEnd().TrimEnd(']')[10..]);
        if(decoded.Length==0)return lines;
        try
        {
            using var json=JsonDocument.Parse(decoded);
            var translation=Array(json.RootElement,"content").FirstOrDefault(candidate=>Number(candidate,"type")==1);
            var rows=Array(translation,"lyricContent").ToArray();
            if(rows.Length!=rawCount||rows.Any(row=>row.ValueKind!=JsonValueKind.Array))return lines;
            for(var index=0;index<lines.Length;index++)
            {
                var text=string.Concat(rows[parsed[index].Index].EnumerateArray().Where(word=>word.ValueKind==JsonValueKind.String)
                    .Select(word=>word.GetString())).Trim();
                if(!string.IsNullOrWhiteSpace(text)&&!TimedLyrics.IsCredit(lines[index].Text)&&
                    LyricMatchScore.Identity(text)!=LyricMatchScore.Identity(lines[index].Text))
                    lines[index]=lines[index] with{Translation=text,TranslationSource=KugouName};
            }
        }
        catch(JsonException){}
        return lines;
    }

    private static JsonElement Property(JsonElement item,string name)=>
        item.ValueKind==JsonValueKind.Object&&item.TryGetProperty(name,out var property)?property:default;
    private static IEnumerable<JsonElement> Array(JsonElement item,string name)=>
        Property(item,name) is {ValueKind:JsonValueKind.Array} array?array.EnumerateArray():[];
    private static IEnumerable<string> Strings(JsonElement item,string name)=>Array(item,name)
        .Where(value=>value.ValueKind==JsonValueKind.String).Select(value=>value.GetString()!).Where(value=>value.Length>0);
    private static string FirstText(JsonElement item,string first,string second)=>Text(item,first) is {Length:>0} name?name:Text(item,second);
    private static string Names(JsonElement item,string property)=>string.Join(" ",Array(item,property)
        .Select(person=>Text(person,"name")).Where(name=>name.Length>0));
    private static IReadOnlyList<string> ArtistAliases(JsonElement item,string property)=>
        Array(item,property).Take(2).ToArray() is {Length:1} singer?Strings(singer[0],"alias").ToArray():[];
    private static string? NumericId(string? id)=>long.TryParse(id,NumberStyles.None,CultureInfo.InvariantCulture,out var value)&&value>0?
        value.ToString(CultureInfo.InvariantCulture):null;
    private static string? PositiveId(JsonElement item,string name)
    {
        var id=Property(item,name);
        return NumericId(id.ValueKind==JsonValueKind.String?id.GetString():id.ValueKind==JsonValueKind.Number?id.GetRawText():null);
    }
    private static double? Number(JsonElement item,string name)
    {
        var value=Property(item,name);
        if(value.ValueKind==JsonValueKind.Number&&value.TryGetDouble(out var numeric)&&double.IsFinite(numeric))return numeric;
        if(value.ValueKind==JsonValueKind.String&&double.TryParse(value.GetString(),NumberStyles.Float,CultureInfo.InvariantCulture,out numeric)&&double.IsFinite(numeric))return numeric;
        return null;
    }
    private static double? Seconds(JsonElement item,string name,double multiplier=1)=>Number(item,name)*multiplier;
}
