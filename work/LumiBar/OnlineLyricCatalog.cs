using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace LumiBar;

// Online matching queries use recording metadata or search terms entered in the lyric library.
internal static partial class OnlineLyricCatalog
{
    private static readonly HttpClient Client=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.All});
    static OnlineLyricCatalog()
    {
        var version=typeof(OnlineLyricCatalog).Assembly.GetName().Version;
        Client.DefaultRequestHeaders.UserAgent.ParseAdd($"LumiBar/{version?.ToString(3)??"1.0"} (+https://github.com/mgqlfc/LumiBar-public)");
    }

    internal static string? SourceName(string source)=>
        source.Split('·',StringSplitOptions.TrimEntries).FirstOrDefault(value=>
            value is "LRCLIB" or "LRCLIB 歌词" or "AMLL" or NeteaseName or QqName or KugouName or KuwoName
                or MiguName or SodaName or MegalobizName) switch { "LRCLIB 歌词"=>"LRCLIB",var value=>value };

    internal static Task<(LyricCandidate[] Items,bool PartialFailure)> Search(LyricLibraryEntry track,string query,CancellationToken token)=>
        Search(track,new LyricSearchTerms(null,null,query),token);

    internal static async Task<(LyricCandidate[] Items,bool PartialFailure)> Search(
        LyricLibraryEntry track,LyricSearchTerms terms,CancellationToken token,bool includeLrclib=true,Action<LyricSourceBatch>? report=null)
    {
        var requested=includeLrclib?LyricSource.Catalog:LyricSource.Catalog&~LyricSource.Lrclib;
        var batch=await Query(track,terms,requested,token);
        report?.Invoke(batch);
        if(batch.Failed==requested&&batch.Items.Length==0)throw new HttpRequestException("暂时连不上在线歌词来源。");
        return(batch.Items,batch.PartialFailure);
    }

    internal static async Task<LyricSourceBatch> Query(LyricLibraryEntry track,LyricSearchTerms terms,LyricSource requested,
        CancellationToken token,Action<LyricCandidate>? preview=null,string? retryAlias=null,bool allowWordTiming=true)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(9));
        var ct=budget.Token;
        async Task<LyricSourceBatch> ReadSource(LyricSource source,LyricSearchTerms search)
        {
            if(source==LyricSource.Exact)
            {
                var exact=await FindLrclib(track,ct);
                return new(exact.Candidate==null?[]:[exact.Candidate],source,0,exact.Instrumental,exact.Mismatch);
            }
            var failed=false;
            void DetailFailed()=>failed=true;
            var items=await (source switch
            {
                LyricSource.Lrclib=>Lrclib(track,search,ct),
                LyricSource.Amll=>Amll(track,search,ct,DetailFailed),
                LyricSource.Netease=>Netease(track,search,ct,DetailFailed),
                LyricSource.Qq=>Qq(track,search,ct,DetailFailed),
                LyricSource.Kugou=>Kugou(track,search,ct,DetailFailed),
                LyricSource.Kuwo=>Kuwo(track,search,ct,DetailFailed),
                LyricSource.Migu=>Migu(track,search,ct,DetailFailed),
                LyricSource.Soda=>Soda(track,search,ct),
                LyricSource.Megalobiz=>Megalobiz(track,search,ct,DetailFailed),
                _=>throw new ArgumentOutOfRangeException(nameof(source))
            });
            return new(items,source,failed?source:LyricSource.None);
        }
        var batch=await LyricSourceSearch.Gather(track,requested,source=>ReadSource(source,terms),token,preview,allowWordTiming);
        var aliasSources=requested&(LyricSource.Netease|LyricSource.Qq|LyricSource.Lrclib);
        if(!terms.IsOriginalQuery(track)||aliasSources==0||
            (retryAlias??LyricMatchScore.VerifiedSearchArtist(track,batch.Items)) is not {} artist)return batch;
        if(ct.IsCancellationRequested)return batch with{Failed=batch.Failed|aliasSources,Alias=artist};

        var alias=new LyricSearchTerms(null,artist);
        var extra=await LyricSourceSearch.Gather(track,aliasSources,source=>ReadSource(source,alias),token);
        var verified=extra.Items.Select(item=>LyricMatchScore.VerifyAliasResult(track,artist,item)).OfType<LyricCandidate>();
        return batch with{Items=LyricMatchScore.BestVersions(track,verified.Concat(batch.Items),allowWordTiming),
            Failed=batch.Failed|extra.Failed,Alias=artist};
    }

    private static async Task<T[]?> Try<T>(Func<Task<T[]>> operation,CancellationToken userToken)
    {
        try{return await operation();}
        catch(Exception ex) when(!userToken.IsCancellationRequested&&ex is
            (HttpRequestException or JsonException or InvalidDataException or OperationCanceledException or System.Xml.XmlException))
        {return null;}
    }

    private static async Task<LyricCandidate[]> Lrclib(LyricLibraryEntry track,LyricSearchTerms terms,CancellationToken token)
    {
        var parameters=terms.Query.Length==0?$"track_name={Encode(terms.Song(track))}&artist_name={Encode(terms.Performer(track))}":"q="+Encode(terms.Query);
        using var json=await Read("https://lrclib.net/api/search?"+parameters,token);
        if(json?.RootElement.ValueKind!=JsonValueKind.Array)return [];
        return json.RootElement.EnumerateArray().Take(25).Select(ParseLrclibSong).OfType<LyricCandidate>().ToArray();
    }

    internal static async Task<(LyricCandidate? Candidate,bool Instrumental,bool Mismatch)> FindLrclib(LyricLibraryEntry track,CancellationToken token)
    {
        var parameters=$"track_name={Encode(track.Title)}&artist_name={Encode(track.Artist)}&album_name={Encode(track.Album)}";
        var duration=track.Duration.ToString("F0",CultureInfo.InvariantCulture);
        using var json=await Read("https://lrclib.net/api/get?"+parameters+"&duration="+duration,token);
        if(json==null)return default;
        var reply=json.RootElement;
        if(Number(reply,"duration") is not {} seconds||
            !MediaRules.LyricsMatch(track.Title,track.Artist,track.Duration,Text(reply,"trackName"),Text(reply,"artistName"),seconds))
            return(null,false,true);
        if(Property(reply,"instrumental").ValueKind==JsonValueKind.True)return(null,true,false);
        return(ParseLrclibSong(reply),false,false);
    }

    private static LyricCandidate? ParseLrclibSong(JsonElement item)
    {
        var title=Text(item,"trackName");
        if(title.Length==0||Property(item,"instrumental").ValueKind==JsonValueKind.True)return null;
        var lines=ParseLrc(Text(item,"syncedLyrics"));
        var plain=Text(item,"plainLyrics");
        if(lines.Length==0&&plain is {Length:>0 and <=1048576})
            lines=plain.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                .Take(2000).Select(line=>new LyricLine(double.PositiveInfinity,line)).ToArray();
        return lines.Length==0?null:new(title,Text(item,"artistName"),Text(item,"albumName"),
            Number(item,"duration"),"LRCLIB",lines,PositiveId(item,"id"));
    }

    private static async Task<LyricCandidate[]> Amll(LyricLibraryEntry track,LyricSearchTerms terms,CancellationToken token,Action? detailFailed=null)
    {
        var target=terms.Reference(track);
        var title=terms.Query.Length>0?terms.Query:terms.Song(track);
        var artist=terms.Query.Length>0?"":"&artistName="+Encode(terms.Performer(track).Split('/','、',';','；')[0]);
        using var json=await Read("https://api.amll.dev/v1/lyrics/search?pageSize=12&musicName="+Encode(title)+artist,token);
        if(json==null)return [];
        var items=Array(Property(json.RootElement,"data"),"items").Take(30);
        string Name(JsonElement item,string name,string preferred)
        {
            var names=Strings(item,name).ToArray();
            return names.FirstOrDefault(value=>LyricMatchScore.Same(value,preferred))??names.FirstOrDefault()??"";
        }
        var recordings=items.Select(item=>new LyricCandidate(Name(item,"musicNames",target.Title),Name(item,"artistNames",target.Artist),
            Name(item,"albumNames",target.Album),null,"AMLL",[],PositiveId(item,"id"),Strings(item,"musicNames").ToArray(),
            Strings(item,"artistNames").ToArray()));
        return await FetchDetails(track,terms,recordings,async (candidate,ct)=>
        {
            using var detail=await Read("https://api.amll.dev/v1/lyrics/get?id="+candidate.CatalogId,ct);
            if(detail==null)return [];
            var record=Property(detail.RootElement,"data");
            if(PositiveId(record,"id")!=candidate.CatalogId||Text(record,"lyrics") is not {Length:>0 and <=1048576} ttml)return [];
            return LyricDocument.Parse(ttml,true).Select(line=>line with{TranslationSource=line.Translation==null?null:"AMLL"}).ToArray();
        },token,detailFailed);
    }

    private static async Task<JsonDocument?> Read(string url,CancellationToken token,string? referer=null,bool allowJsonp=false)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        if(referer!=null)request.Headers.Referrer=new Uri(referer);
        var payload=await ReadPayload(request,token);
        if(payload==null)return null;
        if(!allowJsonp)return JsonDocument.Parse(payload);
        var first=System.Array.IndexOf(payload,(byte)'{');
        var last=System.Array.LastIndexOf(payload,(byte)'}');
        if(first<0||last<=first)throw new JsonException("歌词服务返回的 JSON 无效。");
        return JsonDocument.Parse(payload.AsMemory(first,last-first+1));
    }

    private static async Task<byte[]?> ReadPayload(HttpRequestMessage request,CancellationToken token)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var response=await Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        if(response.StatusCode==HttpStatusCode.NotFound)return null;
        response.EnsureSuccessStatusCode();
        await using var stream=await response.Content.ReadAsStreamAsync(timeout.Token);
        using var body=new MemoryStream();
        var buffer=new byte[8192];
        int count;
        while((count=await stream.ReadAsync(buffer,timeout.Token))>0)
        {
            if(body.Length+count>4*1024*1024)throw new InvalidDataException("歌词服务返回的数据过大。");
            body.Write(buffer,0,count);
        }
        timeout.Token.ThrowIfCancellationRequested();
        return body.ToArray();
    }

    private static string Text(JsonElement item,string name)=>item.ValueKind==JsonValueKind.Object&&item.TryGetProperty(name,out var value)&&
        value.ValueKind==JsonValueKind.String?value.GetString()??"": "";
    private static string Encode(string value)
    {
        var length=Math.Min(value.Length,320);
        if(length>0&&char.IsHighSurrogate(value[length-1]))length--;
        return Uri.EscapeDataString(value[..length]);
    }
}
