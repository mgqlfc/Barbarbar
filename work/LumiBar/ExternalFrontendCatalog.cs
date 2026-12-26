using System.Diagnostics;
using System.ComponentModel;
using System.Text.Json;
namespace LumiBar;
internal sealed record ExternalFrontendInfo(string Id,string Name,string Version,string ManifestPath,string? Entry,string Mode,string? Error);
internal static class ExternalFrontendCatalog
{
    internal static string[] Roots
    {
        get
        {
            var includeWorkspace=Environment.GetEnvironmentVariable("LUMIBAR_DEV_FRONTENDS")=="1";
#if DEBUG
            includeWorkspace=true;
#endif
            return DiscoveryRoots(AppContext.BaseDirectory,Preferences.DataPath,includeWorkspace);
        }
    }
    internal static string[] DiscoveryRoots(string baseDirectory,string dataDirectory,bool includeWorkspace)
    {
        var roots=new List<string>{Path.GetFullPath(Path.Combine(baseDirectory,"frontends")),Path.GetFullPath(Path.Combine(dataDirectory,"frontends"))};
        if(includeWorkspace)roots.Add(Path.GetFullPath(Path.Combine(baseDirectory,"..","..","work","frontends")));
        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    internal static IReadOnlyList<ExternalFrontendInfo> Scan(CancellationToken ct=default)=>Scan(Roots,ct);
    internal static IReadOnlyList<ExternalFrontendInfo> Scan(IEnumerable<string> roots,CancellationToken ct=default,bool requireComplete=false)
    {
        var items=new List<ExternalFrontendInfo>();
        foreach(var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            try{
                FileAttributes attributes;
                try{attributes=File.GetAttributes(root);}
                catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException){continue;}
                if((attributes&FileAttributes.ReparsePoint)!=0)continue;
                if((attributes&FileAttributes.Directory)==0)throw new IOException("前端扩展目录路径指向了文件。");
                var options=new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=2,IgnoreInaccessible=!requireComplete,AttributesToSkip=FileAttributes.ReparsePoint};
                foreach(var file in Directory.EnumerateFiles(root,"plugin.manifest.json",options).Take(100))
                {
                    ct.ThrowIfCancellationRequested();
                    string id=Path.GetFileName(Path.GetDirectoryName(file))!,name=id,version="",mode="preview";
                    try{
                        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
                        if(stream.Length>65536)throw new InvalidDataException("清单过大");
                        using var reader=new StreamReader(stream);
                        using var doc=JsonDocument.Parse(reader.ReadToEnd());var json=doc.RootElement;
                        if(json.GetProperty("kind").GetString()!="external-frontend")continue;
                        id=json.GetProperty("id").GetString()??throw new InvalidDataException("缺少 id");name=json.GetProperty("name").GetString()??id;
                        version=json.TryGetProperty("version",out var v)?v.GetString()??"":"";mode=json.TryGetProperty("mode",out var m)?m.GetString()??"preview":"preview";
                        if(id.Length is <1 or >128||json.GetProperty("protocolVersion").GetInt32()!=1)throw new InvalidDataException("清单协议或 id 无效");
                        var folder=Path.GetFullPath(Path.GetDirectoryName(file)!);var relative=json.GetProperty("entry").GetString()??"";
                        var entry=Path.GetFullPath(Path.Combine(folder,relative));
                        if(Path.IsPathRooted(relative)||!entry.StartsWith(folder+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||!entry.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("入口必须是插件目录中的 exe");
                        if(!File.Exists(entry))throw new InvalidDataException("入口尚未编译");
                        for(var check=entry;check.Length>=folder.Length;check=Path.GetDirectoryName(check)??"")
                            if((File.GetAttributes(check)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("入口路径不支持链接或目录跳转");
                        items.Add(new(id,name,version,file,entry,mode,null));
                    }
                    catch(Exception ex) when(ex is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException or FormatException)
                    {
                        var error=ex switch
                        {
                            InvalidDataException=>ex.Message,
                            JsonException=>"插件清单的 JSON 格式有误。",
                            IOException or UnauthorizedAccessException=>"暂时无法读取插件清单。",
                            _=>"插件清单缺少有效字段。"
                        };
                        items.Add(new(id,name,version,file,null,mode,error));
                    }
                }
            }catch(Exception ex) when(!requireComplete&&ex is IOException or UnauthorizedAccessException){}
        }
        return items;
    }
    internal static object Launch(string id,string endpoint,CancellationToken ct=default,Action<int>? onStarted=null)
    {
        var matches=Scan(ct).Where(x=>x.Id==id).ToArray();
        if(matches.Length!=1)throw new FrontendApiException("frontend_ambiguous","找不到唯一的前端清单，请检查插件目录。");
        var entry=matches[0];if(entry.Error!=null||entry.Entry==null)throw new FrontendApiException("frontend_unavailable",entry.Error??"入口不可用");
        var start=new ProcessStartInfo(entry.Entry){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(entry.ManifestPath)!,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        start.Environment["LUMIBAR_ENDPOINT_FILE"]=endpoint;start.Environment["LUMIBAR_RENDERER_MODE"]="taskbar";
        ct.ThrowIfCancellationRequested();
        try
        {
            using var process=Process.Start(start)??throw new FrontendApiException("launch_failed","前端启动失败。");
            onStarted?.Invoke(process.Id);
            return new{started=true,pid=process.Id,id=entry.Id,endpointFile=endpoint,claimRequired=true};
        }
        catch(Win32Exception){throw new FrontendApiException("launch_failed","前端启动失败，请检查插件入口是否可运行。");}
    }
}
