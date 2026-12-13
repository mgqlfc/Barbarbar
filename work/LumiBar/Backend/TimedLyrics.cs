using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LumiBar;

internal static class TimedLyrics
{
    private static readonly Regex Clock=new(@"^(?:([0-9]{1,2}):)?([0-9]{1,2}):([0-9]{2})(\.[0-9]+)?$",RegexOptions.CultureInvariant);
    private static readonly Regex Offset=new(@"^([0-9]+(?:\.[0-9]+)?)(ms|s|m|h)$",RegexOptions.CultureInvariant);
    private static readonly Regex Credit=new(@"^\s*(?:作[词詞曲]|编曲|編曲|制作人|製作人|制作|製作|录音|錄音|混音|母带|母帶|演唱|和声|和聲|词|詞|曲|lyrics by|written by|composed by|produced by|mixed by|recorded by)\s*[:：]",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    // Some catalogs put a second-by-second staff roll after the track.
    // Match explicit fields and well-formed recording codes, never arbitrary
    // text after the song ends. A real out-of-range lyric still disqualifies it.
    private static readonly Regex ProductionCredit=new(
        @"^\s*(?:(?:[制製]作行政|[弦絃][乐樂][编編][写寫]|(?:第[一二12])?小提琴|[中大]提琴|低音提琴|吉他|[钢鋼]琴|[贝貝]斯|鼓手|和[声聲][编編][写寫]|[录錄]音(?:室|[师師](?:助理)?)|混音(?:室|[师師](?:助理)?)|母[带帶][师師]|OP|SP)\s*[:：]\s*\S|ISRC\s*[:：]?\s*[A-Z]{2}-?[A-Z0-9]{3}-?\d{2}-?\d{5}\s*$)",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static bool IsCredit(string text)=>Credit.IsMatch(text)||ProductionCredit.IsMatch(text);

    internal static List<LyricLine> ParseTtml(string text,int maxLines=LyricDocument.MaxLines)
    {
        using var input=new StringReader(text);
        using var reader=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=1024*1024});
        var document=XDocument.Load(reader,LoadOptions.PreserveWhitespace);
        if(document.Root?.Name.LocalName!="tt")return [];
        var absolute=document.Root.Attributes().Any(a=>a.IsNamespaceDeclaration&&a.Name.LocalName is "itunes" or "amll");
        var result=new List<LyricLine>();
        foreach(var paragraph in document.Descendants().Where(x=>x.Name.LocalName=="p"&&!IsAnnotation(x)&&!x.Ancestors().Any(IsAnnotation)))
        {
            if(result.Count>=maxLines)break;
            if(ReadTime(paragraph.Attribute("begin")?.Value) is not {} start)continue;
            var lineEnd=ReadTime(paragraph.Attribute("end")?.Value);
            var timings=paragraph.Elements().Where(child=>!IsAnnotation(child))
                .Select(child=>(Start:ReadTime(child.Attribute("begin")?.Value),End:ReadTime(child.Attribute("end")?.Value)))
                .Where(range=>range.Start.HasValue&&range.End.HasValue).ToArray();
            var looksAbsoluteWithoutEnd=lineEnd==null&&start>.5&&timings.Length>0&&timings[0].Start>=start-.05;
            var relative=!absolute&&!looksAbsoluteWithoutEnd&&timings.Length>0&&timings.All(range=>
                range.Start>=0&&range.End>range.Start&&(lineEnd==null||start+range.End<=lineEnd+.05));
            var wordBase=relative?start:0;
            var parts=new List<LyricWord>();
            var translation=string.Join("\n",paragraph.Descendants().Where(child=>child.Attributes().Any(a=>
                a.Name.LocalName=="role"&&a.Value is "translation" or "x-translation"))
                .Select(child=>child.Value.Trim()).Where(value=>value.Length>0));
            if(translation.Length==0)translation=null;
            var containsUntimedText=false;
            var malformedWordTime=false;
            foreach(var child in paragraph.Nodes())
            {
                if(child is XElement annotation&&IsAnnotation(annotation))continue;
                var value=ReadVocalText(child);
                if(value.Length==0)continue;
                if(child is XElement span&&ReadTime(span.Attribute("begin")?.Value) is {} wordStart&&
                    ReadTime(span.Attribute("end")?.Value) is {} wordEnd&&wordEnd>wordStart&&
                    wordBase+wordStart>=start-.05&&(lineEnd==null||wordBase+wordEnd<=lineEnd+.05))
                {
                    parts.Add(new(wordBase+wordStart,wordBase+wordEnd,value));
                }
                else
                {
                    if(child is XElement timed&&(timed.Attribute("begin")!=null||timed.Attribute("end")!=null))
                        malformedWordTime=true;
                    var explicitlyUntimed=child is XElement part&&part.Attributes().Any(a=>
                        a.Name.LocalName=="role"&&a.Value==LyricDocument.UntimedWordRole);
                    if(!explicitlyUntimed&&!string.IsNullOrWhiteSpace(value))containsUntimedText=true;
                    if(value.Contains('\n')&&child is XText)value=string.IsNullOrWhiteSpace(value)?" ":value.Trim();
                    parts.Add(new(double.NaN,double.NaN,value));
                }
            }
            var content=string.Concat(parts.Select(p=>p.Text));
            if(string.IsNullOrWhiteSpace(content))continue;
            var words=parts.Where(p=>double.IsFinite(p.Start)).ToArray();
            if(words.Length==0||containsUntimedText||words.Zip(words.Skip(1)).Any(pair=>pair.Second.Start<pair.First.Start))
                result.Add(new(start,content.Trim(),Translation:translation,ParagraphEnd:malformedWordTime?null:lineEnd));
            else result.Add(new(start,content,parts,words.Max(p=>p.End),translation,ParagraphEnd:lineEnd));
        }
        return result.OrderBy(l=>l.Seconds).ToList();
    }

    private static bool IsAnnotation(XElement element)=>element.Attributes().Any(a=>
        a.Name.LocalName=="role"&&a.Value is "translation" or "romanization" or "x-translation" or "x-roman" or "x-bg");

    private static string ReadVocalText(XNode node)
    {
        if(node is XElement element)
        {
            if(IsAnnotation(element))return "";
            if(element.Name.LocalName=="br")return "\n";
            return string.Concat(element.Nodes().Select(ReadVocalText));
        }
        if(node is not XText text)return "";
        // XML pretty-print indentation is not a lyric separator. Explicit
        // single spaces and trailing spaces inside timed spans stay intact.
        return string.IsNullOrWhiteSpace(text.Value)&&text.Value.IndexOfAny(['\r','\n'])>=0?"":text.Value;
    }

    private static double? ReadTime(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;
        var time=Clock.Match(value.Trim());
        if(time.Success)
        {
            var g=time.Groups;
            var hour=g[1].Success?int.Parse(g[1].Value,CultureInfo.InvariantCulture):0;
            var minutes=int.Parse(g[2].Value,CultureInfo.InvariantCulture);
            var seconds=double.Parse(g[3].Value+g[4].Value,CultureInfo.InvariantCulture);
            if(seconds>=60||g[1].Success&&minutes>=60)return null;
            return hour*3600+minutes*60+seconds;
        }
        var offset=Offset.Match(value.Trim());
        if(!offset.Success||!double.TryParse(offset.Groups[1].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount))return null;
        var total=amount*(offset.Groups[2].Value switch{"ms"=>.001,"m"=>60,"h"=>3600,_=>1});
        return double.IsFinite(total)&&total<=24*3600?total:null;
    }

    internal static IEnumerable<LyricCue> Cues(IReadOnlyList<LyricLine> lines)
    {
        LyricLine? previous=null;
        for(var i=0;i<lines.Count;i++)
        {
            var line=lines[i];
            if(!double.IsFinite(line.Seconds)||IsCredit(line.Text))continue;
            var firstWord=line.Words?.FirstOrDefault(w=>double.IsFinite(w.Start));
            var start=firstWord?.Start??line.Seconds;
            if(previous==null)yield return new(i,null,start);
            else if((previous.VocalEnd??(line.ParagraphEnd.HasValue?previous.ParagraphEnd:null)) is {} end&&start-end>=4)
                yield return new(i,end,start);
            previous=line;
        }
    }
}

internal readonly record struct LyricCue(int NextIndex,double? VocalEnd,double NextStart)
{
    internal double? Progress(double position,double offset,double duration)
    {
        var start=Math.Max(VocalEnd??offset,offset);
        var shifted=position+offset;
        if(NextStart-start<(VocalEnd==null?2:4)||shifted<start||shifted>=NextStart||
            (duration>0&&NextStart-offset>=duration))return null;
        return (shifted-start)/(NextStart-start);
    }
}
