using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace LumiBar;

internal static partial class OnlineLyricCatalog
{
    internal const string MiguName="咪咕音乐",SodaName="汽水音乐",MegalobizName="Megalobiz";

    internal static async Task<LyricCandidate[]> Megalobiz(LyricLibraryEntry track,LyricSearchTerms terms,CancellationToken token,Action? detailFailed=null)
    {
        const string api="https://api.megalobiz.com/api/public/v1";
        var query=terms.Query.Length>0?terms.Query:terms.Song(track);
        var duration=track.Duration is >=1 and <=86400
            ? "&duration="+Math.Round(track.Duration).ToString(CultureInfo.InvariantCulture):"";
        using var json=await Read($"{api}/search?title={Encode(query)}&artist={Encode(terms.Performer(track))}&limit=10{duration}",token);
        if(json==null)return [];
        var songs=Array(json.RootElement,"results").Take(10).Select(song=>
            new LyricCandidate(Text(song,"title"),Text(song,"artist"),"",Number(song,"duration"),
                MegalobizName,[],PositiveId(song,"id")));
        return await FetchDetails(track,terms,songs,async (song,ct)=>
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,$"{api}/lrc/{song.CatalogId}?format=lrc");
            var lines=ParseLrc(await LyricText(request,ct));
            return lines.Length<=3&&lines.Any(line=>line.Text.Count(ch=>ch=='\n')>=7)?[]:lines;
        },token,detailFailed);
    }

    internal static async Task<LyricCandidate[]> Migu(LyricLibraryEntry track,LyricSearchTerms terms,CancellationToken token,Action? detailFailed=null)
    {
        const string referer="https://m.music.migu.cn/";
        const string endpoint="https://pd.musicapp.migu.cn/MIGUM2.0/v1.0/content/search_all.do";
        var url=$"{endpoint}?text={Encode(terms.Combined(track))}&pageNo=1&pageSize=10&searchSwitch=%7B%22song%22%3A1%7D&isCorrect=1";
        using var json=await Read(url,token,referer);
        if(json==null||Text(json.RootElement,"code")!="000000")return [];
        var matches=Array(Property(json.RootElement,"songResultData"),"result").Take(10)
            .Where(song=>MiguAsset(Text(song,"lyricUrl"))!=null&&Text(song,"copyrightId").Length>0)
            .DistinctBy(song=>Text(song,"copyrightId")).ToDictionary(song=>Text(song,"copyrightId"));
        var songs=matches.Select(pair=>new LyricCandidate(Text(pair.Value,"name"),Names(pair.Value,"singers"),
            Text(Array(pair.Value,"albums").FirstOrDefault(),"name"),MiguDuration(pair.Value),MiguName,[],pair.Key));
        return await FetchDetails(track,terms,songs,async (song,ct)=>
        {
            var item=matches[song.CatalogId!];
            var original=FetchMiguText(Text(item,"lyricUrl"),ct);
            var translation=Try(async ()=>ParseLrc(await FetchMiguText(Text(item,"trcUrl"),ct)),ct);
            await Task.WhenAll(original,translation);
            var lines=ParseLrc(await original);
            return PairProviderTranslation(lines,await translation??[],MiguName);
        },token,detailFailed);
    }

    private static double? MiguDuration(JsonElement song)
    {
        var formats=Array(song,"newRateFormats").Concat(Array(song,"rateFormats")).Take(20).ToArray();
        var estimates=new List<double>();
        foreach(var (code,bitrate) in new[]{("020007",128000),("020010",320000),("000019",64000)})
        {
            var format=formats.FirstOrDefault(item=>Text(item,"format")==code&&
                Text(item,"fileType").Equals("mp3",StringComparison.OrdinalIgnoreCase));
            if(Number(format,"size") is {} size&&double.IsFinite(size)&&size>0&&size*8/bitrate<=86400)
                estimates.Add(size*8/bitrate);
        }
        return estimates.Count>=2&&estimates.Max()-estimates.Min()<=1?estimates.Average():null;
    }

    private static Uri? MiguAsset(string address)=>
        Uri.TryCreate(address,UriKind.Absolute,out var url)&&url.Scheme==Uri.UriSchemeHttps&&url.IsDefaultPort&&
        url.UserInfo.Length==0&&url.IdnHost.EndsWith(".migu.cn",StringComparison.OrdinalIgnoreCase)?url:null;

    private static async Task<string> FetchMiguText(string address,CancellationToken token)
    {
        if(MiguAsset(address) is not {} url)return "";
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.Referrer=new Uri("https://m.music.migu.cn/");
        return await LyricText(request,token,allowGb18030:true);
    }

    private static async Task<string> LyricText(HttpRequestMessage request,CancellationToken token,bool allowGb18030=false)
    {
        if(await ReadPayload(request,token) is not {Length:>0 and <=1048576} bytes)return "";
        try{return CheckedUtf8.GetString(bytes).TrimStart('\ufeff');}
        catch(DecoderFallbackException)
        {
            if(!allowGb18030)return "";
            return (CodePagesEncodingProvider.Instance.GetEncoding(54936)?.GetString(bytes)??"").TrimStart('\ufeff');
        }
    }

    internal static async Task<LyricCandidate[]> Soda(LyricLibraryEntry track,LyricSearchTerms terms,CancellationToken token)
    {
        var target=terms.Reference(track);
        const string api="https://api.qishui.com/luna";
        using var suggestions=await Read($"{api}/sug?q={Encode(terms.Combined(track))}&aid=386088",token);
        if(suggestions==null)return [];
        var ids=Array(suggestions.RootElement,"sugs").Take(20)
            .Where(item=>Text(item,"content_type")=="track")
            .Select(item=>PositiveId(Property(Property(item,"entity"),"track"),"id"))
            .OfType<string>().Distinct().Take(5);
        var matches=await Task.WhenAll(ids.Select(id=>Try(()=>GetTrack(id,token),token)));
        if(matches.Length>0&&matches.All(items=>items==null))
            throw new HttpRequestException("暂时连不上汽水音乐歌词详情。");
        return matches.OfType<LyricCandidate[]>().SelectMany(items=>items).ToArray();

        async Task<LyricCandidate[]> GetTrack(string id,CancellationToken ct)
        {
            using var json=await Read($"{api}/h5/seo_track?track_id={id}&device_platform=web",ct);
            if(json==null)return [];
            var seo=Property(json.RootElement,"seo_track");
            var item=Property(seo,"track");
            if(PositiveId(item,"id")!=id)return [];
            var song=new LyricCandidate(Text(item,"name"),Names(item,"artists"),Text(Property(item,"album"),"name"),
                Number(item,"duration")*.001,SodaName,[],id);
            if(!LyricMatchScore.SameTitle(target.Title,song.Title)||!LyricMatchScore.SameVersion(target,song))return [];
            var lyric=Property(json.RootElement,"lyric");
            if(lyric.ValueKind!=JsonValueKind.Object)lyric=Property(seo,"lyric");
            var text=Text(lyric,"content");
            if(text.Length is 0 or >1048576)return [];
            var lines=ParseKugouKrc(text);
            if(lines.Length==0)lines=ParseLrc(text);
            var translated=ParseLrc(Text(Property(lyric,"translations"),"cn"));
            return lines.Length==0?[]:[song with{Lines=PairProviderTranslation(lines,translated,SodaName)}];
        }
    }
}
