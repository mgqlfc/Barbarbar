using System.Text;
using System.Text.Json;

namespace LumiBar;

/// <summary>Additive v1 fields and validation used by the local pipe and its regression tests.</summary>
internal static class FrontendPortContract
{
    static readonly HashSet<string> Patchable=new(StringComparer.Ordinal)
    {
        "theme","accentColor","fontFamily","chineseFontFamily","westernFontFamily","coverGlow","coverSaturation","glow",
        "glassOpacity","animations","showWeather","showMusic","spectrum","hideInFullscreen","autoLyrics","strictBrowserLyrics",
        "autoWordLyrics","compactLyrics","hideCompactWhenPaused","weatherRefreshMinutes","weatherProvider","weatherProxyUrl",
        "fahrenheit","windMetersPerSecond","windBeaufort","gap","taskbarPosition","musicWidth","lyricsFontSize","lyricsOffset","lyricsOffsetTrackKey","sensitivity"
    };

    internal static void ValidateSettings(JsonElement args)
    {
        if(args.ValueKind!=JsonValueKind.Object)
            throw new FrontendApiException("invalid_params","设置必须为对象。");
        foreach(var property in args.EnumerateObject())
            if(!Patchable.Contains(property.Name))
                throw new FrontendApiException("invalid_params",$"不支持修改 {property.Name}。");
    }

    internal static void NormalizeWindPatch(JsonElement args,Preferences next)
    {
        if(!args.TryGetProperty("windBeaufort",out _))
        {
            if(args.TryGetProperty("windMetersPerSecond",out _))next.WindBeaufort=false;
        }
        else if(next.WindBeaufort)next.WindMetersPerSecond=false;
    }

    internal static bool LyricPolicyChanged(Preferences old,Preferences next)=>
        old.AutoLyrics!=next.AutoLyrics||old.StrictBrowserLyrics!=next.StrictBrowserLyrics||old.AutoWordLyrics!=next.AutoWordLyrics;

    internal static void RequireOptionalParameterObject(JsonElement args,string description)
    {
        if(args.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined))
            throw new FrontendApiException("invalid_params",$"{description}必须为对象。");
    }

    internal static FrontendApiException PlayerFailure(Exception error)=>
        error switch
        {
            TimeoutException=>new("player_timeout",error.Message),
            InvalidOperationException=>new("player_failed",error.Message),
            _=>new("player_failed","播放器暂时没有响应，请稍后再试。")
        };

    internal static (string Text,bool Ttml) Import(JsonElement args)
    {
        const int maxBytes=1024*1024;
        if(args.ValueKind!=JsonValueKind.Object||!args.TryGetProperty("text",out var body)||
            body.ValueKind!=JsonValueKind.String||body.GetString() is not {Length:>0} text||Encoding.UTF8.GetByteCount(text)>maxBytes)
            throw new FrontendApiException("invalid_params","歌词内容不能为空，且不能超过 1 MiB。");
        if(!args.TryGetProperty("format",out var format))return(text,false);
        return format.ValueKind==JsonValueKind.String?format.GetString() switch
        {
            "lrc"=>(text,false),
            "ttml"=>(text,true),
            _=>throw InvalidFormat()
        }:throw InvalidFormat();
    }

    private static FrontendApiException InvalidFormat()=>new("invalid_params","歌词格式应为 lrc 或 ttml。");

    internal static void RequireMatchingTrack(JsonElement args,string activeKey)
    {
        if(args.ValueKind!=JsonValueKind.Object||!args.TryGetProperty("trackKey",out var requested))return;
        if(requested.ValueKind!=JsonValueKind.String||requested.GetString() is not {Length:>0 and <=128} key)
            throw new FrontendApiException("invalid_params","trackKey 格式有误。");
        if(!StringComparer.Ordinal.Equals(key,activeKey))
            throw new FrontendApiException("stale_track","歌曲已经切换。");
    }

    internal static void RequireVolumeUserAction(JsonElement args)
    {
        if(args.ValueKind!=JsonValueKind.Object||!args.TryGetProperty("userConfirmed",out var flag)||flag.ValueKind!=JsonValueKind.True)
            throw new FrontendApiException("confirmation_required","请在用户明确应用音量后发送此操作。");
    }

    internal static (JsonElement Windows,RendererSizes Sizes) RendererRegistration(JsonElement args)
    {
        if(args.ValueKind!=JsonValueKind.Object||!args.TryGetProperty("capsuleHwnds",out var windows)||windows.ValueKind!=JsonValueKind.Object)
            throw new FrontendApiException("invalid_params","capsuleHwnds 必须为对象。");
        if(!args.TryGetProperty("preferredSizes",out var preferred)||preferred.ValueKind==JsonValueKind.Null)
            return(windows,new());
        if(preferred.ValueKind!=JsonValueKind.Object)
            throw new FrontendApiException("invalid_params","preferredSizes 必须为对象。");
        try{return(windows,preferred.Deserialize<RendererSizes>(FrontendPipeServer.Json)??new());}
        catch(JsonException){throw new FrontendApiException("invalid_params","preferredSizes 尺寸值有误。");}
    }

    internal static object Line(LyricLine line)=>new
    {
        seconds=Finite(line.Seconds),line.Text,vocalEnd=Finite(line.VocalEnd),line.Translation,line.TranslationSource,
        words=line.Words?.Select(word=>new{start=Finite(word.Start),end=Finite(word.End),word.Text}).ToArray()
    };

    internal static object Entry(LyricLibraryEntry entry,bool includeLines=false)=>new
    {
        entry.Key,entry.Title,entry.Artist,entry.Album,entry.Player,entry.Duration,entry.Updated,entry.Source,
        entry.Locked,entry.Instrumental,entry.HasLyrics,entry.HasWords,entry.HasTranslation,
        lines=includeLines?entry.Lines?.Select(Line).ToArray():null
    };

    private static double? Finite(double? value)=>value is {} number&&double.IsFinite(number)?number:null;
}
